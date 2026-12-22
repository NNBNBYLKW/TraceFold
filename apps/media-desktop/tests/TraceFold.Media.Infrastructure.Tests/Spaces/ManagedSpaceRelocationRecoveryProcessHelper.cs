using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Explicit-only helper in the existing xUnit v3 executable, not a new runner.
/// Only this fact body reads private env/stdio and invokes native/SQLite code.
/// No ctor/static/discovery work; no Host/GUI, generic fake Host or production factory.
/// </summary>
public sealed class ManagedSpaceRelocationRecoveryProcessHelper
{
    public const string PreparationMode = "prepare-owned-recovery-startup";
    public const string RecoveryMarkerFileName = "managed-recovery-marker.txt";
    public const string PreparationReceiptFileName = "owned-recovery-preparation.json";
    public const string ReadOnlyProofMode = "readonly-owned-recovery-proof";
    public const string ReadOnlyProofFileName = "owned-recovery-readonly-proof.json";

    [Fact(Explicit = true)]
    public async Task Run_exact_owned_stage()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Equal("begin", await Console.In.ReadLineAsync(token));
        Assert.Equal("false", Environment.GetEnvironmentVariable("DOTNET_GENERATE_ASPNET_CERTIFICATE"));
        Assert.Equal("false", Environment.GetEnvironmentVariable("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"));
        string encoded = Required(RecoveryOwnedFixture.MarkerVariable);
        string secret = Required(OwnedValidationMarkerCodec.TokenEnvironmentVariable);
        OwnedValidationMarker marker = OwnedValidationMarkerCodec.DecodeAndVerify(encoded, secret);
        string mode = Required(RecoveryOwnedFixture.ModeVariable);
        using OwnedValidationLaunchEnvironment scope = mode == ReadOnlyProofMode
            ? await OwnedValidationSpaceServicesFactory.CreateExplicitForRecoveryAsync(encoded, secret, token)
            : await OwnedValidationSpaceServicesFactory.CreateExplicitAsync(encoded, secret, token);
        string root = scope.VerifiedSandboxRoot;
        string stage = Required(RecoveryOwnedFixture.StageVariable);
        using (RootIdentityProbeResult probe = scope.IdentityProbe.Probe(stage))
        {
            Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, probe.State);
            Assert.NotNull(probe.Handle);
            Assert.Contains(marker.SandboxRootIdentity, probe.Handle!.Snapshot.AncestorIdentities);
        }
        if (mode == ReadOnlyProofMode)
        {
            await ReadOnlyProof(scope, marker, stage, token);
            return; // No coordinator writer, Host or service mutation is created in this mode.
        }
        var services = new ServiceCollection();
        TraceFold.Media.Infrastructure.DependencyInjection.AddMediaManagedSpaceRelocationInfrastructure(services, scope.Coordinator);
        await using ServiceProvider provider = services.BuildServiceProvider();
        if (mode == PreparationMode)
        {
            Assert.Equal(OwnedValidationLaunchMode.Legacy, marker.Mode); // Scope transport only; no legacy writer is admitted.
            foreach (string leaf in new[] { marker.NamespaceName, "source", "target" })
            {
                using RootIdentityProbeResult fresh = scope.IdentityProbe.Probe(Path.Combine(root, leaf));
                Assert.Equal(RootIdentityProbeState.NotFound, fresh.State);
            }
            await Forward(scope, provider, root, stage, token, (marker, secret));
        }
        else if (mode == "forward") await Forward(scope, provider, root, stage, token);
        else await Recover(scope, provider, root, stage, mode,
            Environment.GetEnvironmentVariable(RecoveryOwnedFixture.ScenarioVariable) ?? "", token);
    }

    private static async Task Forward(OwnedValidationLaunchEnvironment scope, ServiceProvider provider,
        string root, string stage, CancellationToken token,
        (OwnedValidationMarker Marker, string Token)? preparation = null)
    {
        var creation = new ManagedSpaceCreationService(scope.Coordinator, scope.IdentityProbe);
        ManagedSpaceCreationResult created = await creation.CreateAsync(new("Recovery protocol", root, "source",
            ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        Assert.True(created.Ready);
        SpaceContext context = await scope.Coordinator.ResolveRegisteredReadyAsync(created.SpaceId, token);
        IRootClaimLease source = await scope.Coordinator.AcquireAsync(new(context, RootClaimOperation.OpenExistingSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        if (preparation is not null) await AssertStandardCreationSettings(context, token);
        string payload = Path.Combine(context.DataRoot.CanonicalPath, SpaceDescriptorContract.LibraryDirectory, "owned-payload.txt");
        RecoveryOwnedFixture.WriteNew(payload, System.Text.Encoding.UTF8.GetBytes("owned recovery protocol payload"));
        IManagedSpaceRelocationMaintenance maintenance = provider.GetRequiredService<IManagedSpaceRelocationMaintenanceFactory>()
            .Create(source, new(root, "target"));
        await maintenance.BeginAsync(token);
        await maintenance.HandoffDrainedSourceAsync(token);
        // This fixture never starts an old Host. Creation closed all SQLite
        // writers, and no native media worker was created; this is not App drain proof.
        await maintenance.ConfirmSourceHostClosedAsync(source, token);
        IManagedSpaceRelocationTarget target = await maintenance.CreateTargetAsync(token);
        ManagedSpaceRelocationDatabaseFacts final;
        await using (IManagedSpaceMaintenanceUse use = target.RetainUse())
        {
            IUserDataRelocationDatabaseSnapshotter snapshots = provider.GetRequiredService<IUserDataRelocationDatabaseSnapshotter>();
            ManagedSpaceRelocationDatabaseFacts snapshot = await snapshots.CaptureAsync(use, target, token);
            ManagedSpaceRelocationCopyResult copied = await maintenance.CopyAndVerifyFilesAsync(token);
            var request = new UserDataRelocationDatabaseRebindRequest(copied.AvailableOriginalIdentities);
            await provider.GetRequiredService<IUserDataRelocationDatabaseRebinder>().ValidateAsync(use, target, request, token);
            await provider.GetRequiredService<IUserDataRelocationDatabaseRebinder>().RebindAsync(use, target, request, token);
            await provider.GetRequiredService<IAudioRelocationTargetBinder>().RebindIfPresentAsync(use, target, token);
            final = await snapshots.ObserveFinalAsync(use, target, snapshot, token);
        }
        await target.DisposeAsync();
        ManagedSpaceOwnershipTransferFacts review = await maintenance.CreateReviewAsync(final, token);
        ManagedSpaceOwnershipTransferReceipt published = await maintenance.PublishOwnershipAsync(review, token);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, published.Ownership);
        SpaceRegistryV3Document document = ReadRegistry(root);
        ManagedRelocationJournal journal = document.ActiveRelocation!;
        Assert.Equal(ManagedSpaceRelocationCheckpoint.OwnershipTransferred, journal.Checkpoint);
        Assert.Null(journal.CurrentOwnerWriterReference);
        var receipt = Receipt(root, journal) with { DatabaseValidated = true };
        RecoveryOwnedFixture.WriteNew(Path.Combine(root, "forward.json"), JsonSerializer.SerializeToUtf8Bytes(receipt));
        if (preparation is { } output)
        {
            string[] savedViewIdsBefore = await PreparedSavedViewIds(journal.Target!, token);
            // This mode never calls ordinary CreateManagedChildMarkerAsync:
            // the target deliberately has no ready context until real recovery.
            var recoveryMarker = output.Marker with { Mode = OwnedValidationLaunchMode.Managed,
                ManagedSpaceId = context.SpaceId, SandboxRootLocator = scope.VerifiedSandboxRoot };
            string encodedRecovery = OwnedValidationMarkerCodec.EncodeForOwnedFixture(recoveryMarker, output.Token);
            OwnedValidationMarker decoded = OwnedValidationMarkerCodec.DecodeAndVerify(encodedRecovery, output.Token);
            Assert.Equal(scope.ScopeId, decoded.ScopeId);
            Assert.Equal(scope.NamespaceName, decoded.NamespaceName);
            Assert.Equal(context.SpaceId, decoded.ManagedSpaceId);
            Assert.Equal(output.Marker.SandboxRootIdentity, decoded.SandboxRootIdentity);
            RecoveryOwnedFixture.WriteNew(Path.Combine(stage, RecoveryMarkerFileName), System.Text.Encoding.UTF8.GetBytes(encodedRecovery));
            RecoveryOwnedFixture.WriteNew(Path.Combine(stage, PreparationReceiptFileName), JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = "tracefold-owned-new-recovery-preparation", schemaVersion = 1,
                scopeId = scope.ScopeId, namespaceName = scope.NamespaceName,
                sandboxRoot = scope.VerifiedSandboxRoot, sandboxIdentity = decoded.SandboxRootIdentity,
                spaceId = context.SpaceId.ToString(), migrationId = journal.MigrationId,
                maintenanceEpoch = journal.MaintenanceEpoch, checkpoint = journal.Checkpoint.ToString(),
                source = journal.Source.CanonicalPath, target = journal.Target!.CanonicalPath,
                sourceIdentity = journal.Source.Identity, targetIdentity = journal.Target.Identity,
                registryRawSha256 = receipt.RegistryRawSha256, markerFile = RecoveryMarkerFileName,
                sourceDatabaseSha256 = receipt.SourceDatabaseSha256, sourceDatabaseLength = journal.Evidence.SourceMainLength,
                savedViewIdsBefore,
                markerSha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(encodedRecovery))),
                settingsWriter = "ManagedSpaceCreationService.ConfigureSettings", standardRolesVerified = true,
                autoScanEnabled = false, pageRefreshEnabled = false,
                currentOwnerWriterIssued = false, hostActivated = false, completeCalled = false, fenceReleased = false,
                requiredNextObservation = "exact-preparation-helper-natural-exit0"
            }));
            PublishReady(stage, receipt);
            GC.KeepAlive(source); GC.KeepAlive(maintenance); GC.KeepAlive(target);
            return; // Parent retains the SAME fresh token in memory, observes this exact process exit, then launches the product.
        }
        PublishReady(stage, receipt);
        string? command = await Console.In.ReadLineAsync(token);
        Assert.Contains(command, new[] { "exit-without-finalizing", "exit" });
        // Deliberately no Dispose/Complete/activated callback. Return from this
        // exact helper and observe its normal process exit; OS closes its files.
        GC.KeepAlive(source); GC.KeepAlive(maintenance); GC.KeepAlive(target);
    }

    private static async Task AssertStandardCreationSettings(SpaceContext context, CancellationToken token)
    {
        // All writes were made by the real managed-creation business service;
        // this is a read-only EF verification, not hand-written fixture SQL seed.
        string database = Path.Combine(context.DataRoot.CanonicalPath, SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options;
        await using var db = new MediaDesktopDbContext(options);
        AppSettingsRow settings = await db.AppSettings.AsNoTracking().SingleAsync(row => row.Id == 1, token);
        Assert.Equal(Path.Combine(context.DataRoot.CanonicalPath, SpaceDescriptorContract.InboxDirectory), settings.InboxDirectory);
        Assert.Equal(Path.Combine(context.DataRoot.CanonicalPath, SpaceDescriptorContract.LibraryDirectory), settings.LibraryDirectory);
        Assert.Equal(Path.Combine(context.DataRoot.CanonicalPath, SpaceDescriptorContract.WorkDirectory), settings.WorkDirectory);
        Assert.False(settings.AutoScanEnabled);
        Assert.False(settings.PageRefreshEnabled);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(token));
    }

    private static async Task<string[]> PreparedSavedViewIds(SpaceRootRegistration target, CancellationToken token)
    {
        string database = Path.Combine(target.CanonicalPath, SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options;
        await using var db = new MediaDesktopDbContext(options);
        Guid[] ids = await db.SavedViews.AsNoTracking().OrderBy(row => row.Id).Select(row => row.Id).ToArrayAsync(token);
        return ids.Select(id => id.ToString("D")).ToArray();
    }

    private static async Task ReadOnlyProof(OwnedValidationLaunchEnvironment scope, OwnedValidationMarker marker,
        string stage, CancellationToken token)
    {
        Assert.True(scope.IsRecoveryBootstrap);
        Assert.Equal(OwnedValidationLaunchMode.Managed, marker.Mode);
        SpaceId selectedSpaceId = marker.ManagedSpaceId ?? throw new InvalidDataException("test.readonly_proof_space_required");
        string scopeText = Required("TRACEFOLD_D2_SCOPE_ID");
        string spaceText = Required("TRACEFOLD_D2_SPACE_ID");
        string migrationText = Required("TRACEFOLD_D2_MIGRATION_ID");
        Assert.Equal(marker.ScopeId, ParseGuid(scopeText));
        Assert.Equal(selectedSpaceId, SpaceId.Parse(spaceText));
        Assert.Equal(marker.NamespaceName, Required("TRACEFOLD_D2_NAMESPACE"));
        using RootIdentityProbeResult sandbox = ProofDirectory(scope, Required("TRACEFOLD_D2_SANDBOX_ROOT"));
        Assert.Equal(marker.SandboxRootIdentity, sandbox.Handle!.Snapshot.Identity);
        using RootIdentityProbeResult stageProof = ProofDirectory(scope, stage);
        string stageRoot = stageProof.Handle!.Snapshot.CanonicalPath;
        using RootIdentityProbeResult stageParent = ProofDirectory(scope, Path.GetDirectoryName(stageRoot)!);
        Assert.Equal(marker.SandboxRootIdentity, stageParent.Handle!.Snapshot.Identity);
        string stageLeaf = Path.GetFileName(stageRoot);
        Assert.DoesNotContain(stageLeaf, new[] { marker.NamespaceName, "source", "target" });
        string outputRequested = Required("TRACEFOLD_D2_PROOF_RECEIPT");
        Assert.Equal(ReadOnlyProofFileName, Path.GetFileName(outputRequested));
        using RootIdentityProbeResult outputParent = ProofDirectory(scope, Path.GetDirectoryName(outputRequested)!);
        Assert.Equal(stageProof.Handle.Snapshot.Identity, outputParent.Handle!.Snapshot.Identity);

        string namespacePath = Path.Combine(scope.VerifiedSandboxRoot, marker.NamespaceName);
        using RootIdentityProbeResult ns = ProofDirectory(scope, namespacePath);
        using RootIdentityProbeResult namespaceParent = ProofDirectory(scope, Path.GetDirectoryName(ns.Handle!.Snapshot.CanonicalPath)!);
        Assert.Equal(marker.SandboxRootIdentity, namespaceParent.Handle!.Snapshot.Identity);
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(namespacePath, ns.Handle.Snapshot.CanonicalPath));
        string registryPath = Path.Combine(namespacePath, SpaceRegistryFile.RegistryFileName);
        await using FileStream registryPin = ProofFile(registryPath);
        byte[] registryBytes = SpaceRegistryFile.ReadStream(registryPin, SpaceRegistryV3Codec.MaximumByteLength);
        SpaceRegistryV3Document registry = SpaceRegistryV3Codec.Deserialize(registryBytes);
        Assert.Equal(marker.Sid, registry.Registry.UserScope);
        Assert.Empty(registry.Registry.WriterSessions);
        ManagedRelocationJournal journal = Assert.Single(registry.Relocations, item => item.MigrationId == ParseGuid(migrationText));
        Assert.Equal(journal.NamespaceIdentity, ns.Handle.Snapshot.Identity);
        Assert.Equal(selectedSpaceId, journal.Source.SpaceId);
        SpaceRootRegistration targetRegistration = journal.Target ?? throw new InvalidDataException("test.readonly_proof_target_required");
        Assert.Equal(ManagedSpaceRelocationCheckpoint.Finalized, journal.Checkpoint);
        Assert.True(journal.FenceReleased);
        Assert.True(journal.SourceHostClosed);
        Assert.False(journal.PublicationUnknown);
        ManagedRelocationRecoveryReference recovery = journal.Recovery ?? throw new InvalidDataException("test.readonly_proof_recovery_required");
        Assert.True(recovery.Released);
        Assert.False(recovery.IoActive);
        WriterSessionReference currentOwner = journal.CurrentOwnerWriterReference ?? throw new InvalidDataException("test.readonly_proof_owner_required");
        SpaceRootRegistration owner = Assert.Single(registry.Registry.Ownerships, item => item.SpaceId == selectedSpaceId);
        Assert.Equal(targetRegistration, owner);
        using RootIdentityProbeResult source = ProofDirectory(scope, journal.Source.CanonicalPath);
        using RootIdentityProbeResult target = ProofDirectory(scope, owner.CanonicalPath);
        Assert.Equal(journal.Source.Identity, source.Handle!.Snapshot.Identity);
        Assert.Equal(owner.Identity, target.Handle!.Snapshot.Identity);
        Assert.NotEqual(source.Handle.Snapshot.Identity, target.Handle.Snapshot.Identity);
        SpaceContext actualContext = await scope.Coordinator.ResolveRegisteredReadyAsync(owner.SpaceId, token);
        Assert.Equal(owner.Identity, actualContext.DataRoot.Identity);
        Assert.Equal(owner.DescriptorSha256, actualContext.DescriptorSha256);
        using RootIdentityProbeResult sourceDatabaseParent = ProofDatabaseParent(scope, source.Handle.Snapshot);
        using RootIdentityProbeResult targetDatabaseParent = ProofDatabaseParent(scope, target.Handle.Snapshot);
        string sourceDatabase = Path.Combine(sourceDatabaseParent.Handle!.Snapshot.CanonicalPath, "space.db");
        string targetDatabase = Path.Combine(targetDatabaseParent.Handle!.Snapshot.CanonicalPath, "space.db");
        RequireNoProofSidecars(sourceDatabase); RequireNoProofSidecars(targetDatabase);
        await using FileStream sourcePin = ProofFile(sourceDatabase);
        await using FileStream targetPin = ProofFile(targetDatabase);
        string sourceSha = await ProofHash(sourcePin, token);
        string targetSha = await ProofHash(targetPin, token);
        Assert.Equal(journal.Evidence.SourceMainLength, sourcePin.Length);
        Assert.Equal(journal.Evidence.SourceMainSha256, sourceSha);
        string seedSourceSha = Required("TRACEFOLD_D2_SEED_SOURCE_DATABASE_SHA256");
        Assert.True(seedSourceSha.Length == 64 && seedSourceSha.All(Uri.IsHexDigit));
        seedSourceSha = seedSourceSha.ToUpperInvariant();
        Assert.Equal(seedSourceSha, sourceSha);
        await using FileStream sourceDescriptor = ProofFile(Path.Combine(source.Handle.Snapshot.CanonicalPath, SpaceDescriptorContract.RelativeFileName));
        Assert.Equal(journal.Source.DescriptorSha256, await ProofHash(sourceDescriptor, token));

        Assert.True(int.TryParse(Required("TRACEFOLD_D2_SAVEDVIEW_BASELINE_COUNT"), NumberStyles.None,
            CultureInfo.InvariantCulture, out int baselineCount) && baselineCount is >= 0 and <= 4096);
        string baselineText = Environment.GetEnvironmentVariable("TRACEFOLD_D2_SAVEDVIEW_BASELINE_IDS") ?? "";
        string[] baselineValues = baselineText.Length == 0 ? [] : baselineText.Split(',');
        Assert.Equal(baselineCount, baselineValues.Length);
        var baselineIds = new HashSet<Guid>();
        foreach (string value in baselineValues) Assert.True(baselineIds.Add(ParseGuid(value)));
        Guid ownerProcessEpoch = currentOwner.ProcessEpoch;
        string prefix = "owned-" + ownerProcessEpoch.ToString("N") + "-";
        (Guid id, string savedName, long version) saved;
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = targetDatabase, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var header = connection.CreateCommand();
            header.CommandText = "SELECT id, name, version, definition_version, length(CAST(definition_json AS BLOB)) FROM saved_views ORDER BY id";
            int definitionVersion = 0;
            long payloadLength = 0;
            var seenIds = new HashSet<Guid>();
            var newRows = new List<(Guid id, string savedName, long version)>();
            await using (SqliteDataReader reader = await header.ExecuteReaderAsync(token))
            {
                while (await reader.ReadAsync(token))
                {
                    Guid rowId = reader.GetGuid(0);
                    Assert.True(seenIds.Add(rowId));
                    Assert.InRange(seenIds.Count, 1, 4097);
                    if (baselineIds.Contains(rowId)) continue;
                    newRows.Add((rowId, reader.GetString(1), reader.GetInt64(2)));
                    definitionVersion = reader.GetInt32(3); payloadLength = reader.GetInt64(4);
                }
            }
            Assert.True(baselineIds.IsSubsetOf(seenIds));
            saved = Assert.Single(newRows);
            Assert.InRange(payloadLength, 1, SavedViewLimits.MaximumDefinitionBytes);
            Assert.Equal(1, saved.version);
            Assert.StartsWith(prefix, saved.savedName, StringComparison.Ordinal);
            Assert.Equal(prefix.Length + 32, saved.savedName.Length);
            string suffix = saved.savedName[prefix.Length..];
            Assert.True(Guid.TryParseExact(suffix, "N", out Guid nameNonce) && nameNonce != Guid.Empty
                && suffix == nameNonce.ToString("N"));
            await using var payload = connection.CreateCommand();
            payload.CommandText = "SELECT CAST(definition_json AS BLOB) FROM saved_views WHERE id = $id";
            payload.Parameters.AddWithValue("$id", saved.id);
            byte[] rawDefinition = Assert.IsType<byte[]>(await payload.ExecuteScalarAsync(token));
            Assert.Equal(payloadLength, rawDefinition.LongLength);
            string definition = new System.Text.UTF8Encoding(false, true).GetString(rawDefinition);
            Assert.Equal(SavedViewDefinitionState.Supported, SavedViewDefinitionCodec.Decode(definitionVersion, definition).State);
            Assert.Equal(SavedViewDefinitionCodec.Encode(LibraryQuery.Default), definition);
        }
        RequireNoProofSidecars(sourceDatabase); RequireNoProofSidecars(targetDatabase);
        Assert.Equal(sourceSha, await ProofHash(sourcePin, token));
        Assert.Equal(targetSha, await ProofHash(targetPin, token));
        string registrySha = SpaceDescriptorCodec.ComputeRawSha256(registryBytes);
        Assert.Equal(registrySha, await ProofHash(registryPin, token));
        // These booleans are consequences of the durable private producer
        // checkpoint/fence plus observed DB; no input DTO can assert them true.
        var receipt = new
        {
            schema = "tracefold.d2.owned-readonly-proof", schemaVersion = 1, scopeId = scopeText, spaceId = spaceText,
            migrationId = migrationText, registryWriterSessionCount = registry.Registry.WriterSessions.Count,
            sourceRootExists = true, targetRootExists = true, sourceRetained = true, databaseOpenReadOnly = true,
            hostActivated = journal.Checkpoint == ManagedSpaceRelocationCheckpoint.Finalized,
            completeCalled = journal.FenceReleased && recovery.Released,
            recoveryEpoch = recovery.Epoch.ToString("D"), ownerProcessEpoch = ownerProcessEpoch.ToString("D"),
            savedViewId = saved.id.ToString("D"), savedViewName = saved.savedName, savedViewVersion = saved.version,
            savedViewSpaceId = actualContext.SpaceId.ToString(), registryRawSha256 = registrySha,
            sourceDatabaseSha256 = sourceSha, targetDatabaseSha256 = targetSha
        };
        RecoveryOwnedFixture.WriteNew(Path.Combine(stageRoot, ReadOnlyProofFileName), JsonSerializer.SerializeToUtf8Bytes(receipt));
    }

    private static Guid ParseGuid(string value)
    {
        if ((!Guid.TryParseExact(value, "D", out Guid id) && !Guid.TryParseExact(value, "N", out id)) || id == Guid.Empty)
            throw new InvalidDataException("test.readonly_proof_identity_required");
        return id;
    }
    private static RootIdentityProbeResult ProofDirectory(OwnedValidationLaunchEnvironment scope, string path)
    {
        RootIdentityProbeResult result = scope.IdentityProbe.Probe(path);
        try
        {
            Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, result.State);
            Assert.NotNull(result.Handle); Assert.True(result.Handle!.Snapshot.AncestryVerified);
            return result;
        }
        catch (Exception primary)
        {
            try { result.Dispose(); }
            catch (Exception cleanup) { throw new SpacesFailureAggregateException(new(primary, [cleanup],
                SpacesFailurePhase.Unknown, "test.readonly_probe_cleanup_failed")); }
            throw;
        }
    }
    private static RootIdentityProbeResult ProofDatabaseParent(OwnedValidationLaunchEnvironment scope, RootIdentitySnapshot root)
    {
        string path = Path.Combine(root.CanonicalPath, SpaceDescriptorContract.DatabaseDirectory);
        RootIdentityProbeResult parent = ProofDirectory(scope, path);
        try
        {
            Assert.Contains(root.Identity, parent.Handle!.Snapshot.AncestorIdentities);
            Assert.True(StringComparer.OrdinalIgnoreCase.Equals(path, parent.Handle.Snapshot.CanonicalPath));
            return parent;
        }
        catch (Exception primary)
        {
            try { parent.Dispose(); }
            catch (Exception cleanup) { throw new SpacesFailureAggregateException(new(primary, [cleanup],
                SpacesFailurePhase.Unknown, "test.readonly_parent_cleanup_failed")); }
            throw;
        }
    }
    private static FileStream ProofFile(string path)
    {
        Assert.Equal(0, (int)(File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)));
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous);
        try { Win32RootIdentityResolver.RequireExactRegularFile(file, path); return file; }
        catch (Exception primary)
        {
            try { file.Dispose(); }
            catch (Exception cleanup) { throw new SpacesFailureAggregateException(new(primary, [cleanup],
                SpacesFailurePhase.Unknown, "test.readonly_file_cleanup_failed")); }
            throw;
        }
    }
    private static async Task<string> ProofHash(FileStream file, CancellationToken token)
    {
        long position = file.Position;
        try { file.Position = 0; return Convert.ToHexString(await SHA256.HashDataAsync(file, token)); }
        finally { file.Position = position; }
    }
    private static void RequireNoProofSidecars(string database)
    {
        foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
        {
            try { _ = File.GetAttributes(database + suffix); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            throw new InvalidDataException("test.readonly_proof_sidecar_present");
        }
    }

    private static async Task Recover(OwnedValidationLaunchEnvironment scope, ServiceProvider provider,
        string root, string stage, string mode, string scenario, CancellationToken token)
    {
        RecoveryProtocolReceipt baseline = JsonSerializer.Deserialize<RecoveryProtocolReceipt>(File.ReadAllBytes(Path.Combine(root, "forward.json")))!;
        IManagedSpaceRelocationRecovery? receiver = null;
        IRootClaimLease? writer = null;
        RecoveryProtocolReceipt? ready = null;
        Exception? failure = null;
        try
        {
            IReadOnlyList<ManagedSpaceRelocationRecoverySummary> summaries = await provider.GetRequiredService<IManagedSpaceRelocationRecoveryCatalog>().ListAsync(token);
            ManagedSpaceRelocationRecoverySummary selected = Assert.Single(summaries, item => item.MigrationId == baseline.MigrationId);
            var selector = new ManagedSpaceRecoverySelector(selected.MigrationId, selected.SelectedMaintenanceEpoch,
                scenario == "stale_selector" ? baseline.RegistryRawSha256 : selected.RegistryRawSha256);
            receiver = provider.GetRequiredService<IManagedSpaceRelocationRecoveryFactory>().Create(selector);
            ManagedSpaceRelocationRecoveryFacts facts = await receiver.BeginAsync(token);
            facts = await receiver.RevalidateAsync(token);
            await using (IManagedSpaceRelocationRecoveryData data = await receiver.CreateDatabaseVerificationAccessAsync(facts, token))
            await using (IManagedSpaceRecoveryUse use = data.RetainUse())
            {
                UserDataRelocationRecoveryDatabaseEvidence actual = await provider.GetRequiredService<IUserDataRelocationRecoveryDatabaseVerifier>()
                    .VerifyAsync(use, data, facts, token);
                Assert.Equal(facts.SourceDatabaseSha256, actual.SourceSnapshotSha256);
                Assert.Equal(facts.TargetDatabaseSha256, actual.TargetDatabaseSha256);
                use.EnsureActive();
            }
            if (mode == "deny") throw new InvalidOperationException("test.denied_checkpoint_unexpectedly_admitted");
            if (mode == "recover-writer")
            {
                await receiver.ResumeNewAsync(facts, token);
                facts = await receiver.RevalidateAsync(token);
                writer = await receiver.CreateCurrentOwnerWriterLeaseAsync(facts, token);
                Assert.Equal(facts.TargetContext!.DataRoot.Identity, writer.Reference.RootIdentity);
                Assert.Equal(facts.SpaceId, writer.Context.SpaceId);
            }
            else if (mode != "recover-admission") throw new ArgumentException("test.unknown_helper_mode");
            ManagedRelocationJournal journal = ReadRegistry(root).ActiveRelocation!;
            ready = Receipt(root, journal) with { DatabaseValidated = true, RecoveryEpoch = facts.RecoveryEpoch,
                WriterIssued = writer is not null, WriterLeaseId = writer?.Reference.ClaimId,
                WriterRootFileId = writer?.Reference.RootIdentity.FileId };
        }
        catch (Exception error) { failure = error; }

        if (failure is not null)
        {
            if (receiver is not null)
                try { await receiver.DisposeAsync(); }
                catch (Exception cleanup) { throw new SpacesFailureAggregateException(new(failure, [cleanup],
                    SpacesFailurePhase.Unknown, "test.helper_failure_cleanup_failed")); }
            if (mode != "deny") System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            Exception actual = OriginalExplicitFailure(failure);
            Assert.IsNotType<InvalidOperationException>(actual);
            ready = baseline with { DatabaseValidated = false, WriterIssued = false,
                FailureType = actual.GetType().FullName, FailureCode = actual switch
                { ManagedSpaceRelocationRecoveryException typed => typed.Code, SpaceClaimException claim => claim.Code, _ => null } };
        }
        PublishReady(stage, ready ?? throw new InvalidDataException("test.recovery_receipt_required"));
        string? command = await Console.In.ReadLineAsync(token);
        if (command == "exit-without-release")
        {
            Assert.Equal("recover-admission", mode);
            GC.KeepAlive(receiver); return; // Preserve IoActive; do not pretend normal release.
        }
        if (writer is not null)
        {
            Assert.Contains(command, new[] { "close-never-started-host-and-release", "exit" });
            writer.Dispose(); // No Host/business worker was ever started in this protocol helper.
            await receiver!.ConfirmUnactivatedHostClosedAsync(writer, token);
        }
        if (receiver is not null) await receiver.DisposeAsync();
        Assert.False(ready.HostActivated); Assert.False(ready.CompleteCalled);
    }

    private static RecoveryProtocolReceipt Receipt(string root, ManagedRelocationJournal journal) => new()
    {
        MigrationId = journal.MigrationId, MaintenanceEpoch = journal.MaintenanceEpoch,
        SpaceId = journal.Source.SpaceId.ToString(), TargetFileId = journal.Target!.Identity.FileId,
        SourceDatabaseSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(journal.Source.CanonicalPath,
            SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar))))),
        RegistryRawSha256 = SpaceDescriptorCodec.ComputeRawSha256(File.ReadAllBytes(Path.Combine(root, "spaces", SpaceRegistryFile.RegistryFileName)))
    };
    private static SpaceRegistryV3Document ReadRegistry(string root)
        => SpaceRegistryV3Codec.Deserialize(File.ReadAllBytes(Path.Combine(root, "spaces", SpaceRegistryFile.RegistryFileName)));
    private static string Required(string variable) => Environment.GetEnvironmentVariable(variable)
        ?? throw new InvalidOperationException("test.explicit_owned_helper_environment_required");
    private static void PublishReady(string stage, RecoveryProtocolReceipt receipt)
    {
        string pending = Path.Combine(stage, "ready-" + Guid.NewGuid().ToString("N") + ".pending");
        RecoveryOwnedFixture.WriteNew(pending, JsonSerializer.SerializeToUtf8Bytes(receipt));
        File.Move(pending, Path.Combine(stage, "ready.json"), overwrite: false);
    }
    private static Exception OriginalExplicitFailure(Exception failure)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        while (seen.Add(failure) && SpacesFailureFacts.TryRead(failure, out SpacesFailureFacts? facts)
            && facts.PrimaryAttributionKnown && facts.PrimaryFailure is not null && !ReferenceEquals(failure, facts.PrimaryFailure))
            failure = facts.PrimaryFailure;
        return failure;
    }
}
