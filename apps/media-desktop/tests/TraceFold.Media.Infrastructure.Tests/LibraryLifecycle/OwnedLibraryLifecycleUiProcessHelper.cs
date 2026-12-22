using System.Security.Cryptography;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

/// <summary>
/// Explicit-only helper in the existing Infrastructure.Tests xUnit apphost.
/// The parent assigns this process to its owned Job and keeps the 32-byte token
/// in memory before sending "begin"; the helper performs no constructor or
/// discovery I/O. Preparation uses only a fresh sandbox below .cache/tmp.
/// Separate read-only checkpoints bind the exact Archive/Restore/Remove/Restore
/// history and metadata associations before the final active-state proof.
/// </summary>
[Trait("Effects", "OwnedSidWin32JsonSqliteNoHostNoGui_Explicit")]
public sealed class OwnedLibraryLifecycleUiProcessHelper
{
    public const string ManagedPreparationMode = "prepare-managed-ready";
    public const string LegacyPreparationMode = "prepare-legacy-ready";
    public const string ArchivedCheckpointMode = "checkpoint-archived";
    public const string RemovedCheckpointMode = "checkpoint-removed";
    public const string ReadOnlyProofMode = "readonly-lifecycle-proof";
    public const string SampleFileName = "owned-lifecycle-ui-sample.png";
    public const string ProductMarkerFileName = "product-marker.txt";
    public const string ReadyReceiptFileName = "owned-lifecycle-ui-ready.json";
    public const string ArchivedCheckpointFileName = "lifecycle-checkpoint-archived.json";
    public const string RemovedCheckpointFileName = "lifecycle-checkpoint-removed.json";
    public const string ReadOnlyProofFileName = "owned-lifecycle-readonly-proof.json";
    public const string MarkerVariable = RecoveryOwnedFixture.MarkerVariable;
    public const string StageVariable = RecoveryOwnedFixture.StageVariable;
    public const string ModeVariable = RecoveryOwnedFixture.ModeVariable;
    public const string TagIdVariable = "TRACEFOLD_LIFECYCLE_UI_TAG_ID";
    public const string TagNameVariable = "TRACEFOLD_LIFECYCLE_UI_TAG_NAME";
    public const int FixtureVersion = 1;

    // Existing valid one-pixel RGBA PNG literal from EfLibraryLifecycleStoreTests.
    // It is 68 bytes, not the rejected signature-only/truncated thumbnail fixture.
    private const string OnePixelPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    internal const string OnePixelPngSha256 =
        "431CED6916A2A21A156E38701AFE55BBD7F88969FBBFC56D7FE099D47F265460";

    [Fact(Explicit = true)]
    public async Task Run_exact_owned_stage()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Equal("begin", await Console.In.ReadLineAsync(token));
        Assert.Equal("false", Environment.GetEnvironmentVariable("DOTNET_GENERATE_ASPNET_CERTIFICATE"));
        Assert.Equal("false", Environment.GetEnvironmentVariable("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"));

        string encoded = Required(MarkerVariable);
        string secret = Required(OwnedValidationMarkerCodec.TokenEnvironmentVariable);
        string mode = Required(ModeVariable);
        string stage = Required(StageVariable);
        if (mode is ArchivedCheckpointMode or RemovedCheckpointMode or ReadOnlyProofMode)
        {
            await RunReadOnlyCheckpointAsync(encoded, secret, stage, mode, token);
            return;
        }

        Assert.Contains(mode, new[] { ManagedPreparationMode, LegacyPreparationMode });
        OwnedValidationMarker marker = OwnedValidationMarkerCodec.DecodeAndVerify(encoded, secret);
        Assert.Equal(OwnedValidationLaunchMode.Legacy, marker.Mode);
        using OwnedValidationLaunchEnvironment scope =
            await OwnedValidationSpaceServicesFactory.CreateExplicitAsync(encoded, secret, token);
        VerifyStage(scope.IdentityProbe, marker, stage);
        (string productMarker, string dataRoot, AppDataPaths paths, LibraryFolders folders) =
            mode == ManagedPreparationMode
                ? await PrepareManagedAsync(scope, secret, token)
                : await PrepareLegacyAsync(scope, encoded, token);
        await WritePreparationReceiptAsync(scope, marker, stage, mode, productMarker,
            dataRoot, paths, folders, token);
    }

    private static async Task<(string ProductMarker, string DataRoot, AppDataPaths Paths, LibraryFolders Folders)>
        PrepareManagedAsync(OwnedValidationLaunchEnvironment scope, string secret, CancellationToken token)
    {
        string parent = Path.Combine(scope.VerifiedSandboxRoot, "managed");
        using (RootIdentityProbeResult absent = scope.IdentityProbe.Probe(parent))
            Assert.Equal(RootIdentityProbeState.NotFound, absent.State);

        var creation = new ManagedSpaceCreationService(scope.Coordinator, scope.IdentityProbe);
        ManagedSpaceCreationResult created = await creation.CreateAsync(
            new("Owned lifecycle UI", scope.VerifiedSandboxRoot, "managed",
                ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        Assert.True(created.Ready);
        SpaceContext context = await scope.Coordinator.ResolveRegisteredReadyAsync(created.SpaceId, token);
        AppDataPaths paths = created.Paths;
        var folders = new LibraryFolders(
            Path.Combine(paths.RootDirectory, SpaceDescriptorContract.InboxDirectory),
            Path.Combine(paths.RootDirectory, SpaceDescriptorContract.LibraryDirectory),
            paths.DefaultWorkDirectory);
        await AssertStandardSettingsAsync(paths.DatabasePath, folders, token);
        string productMarker = await scope.CreateManagedChildMarkerAsync(context.SpaceId, secret, token);
        return (productMarker, context.DataRoot.CanonicalPath, paths, folders);
    }

    private static async Task<(string ProductMarker, string DataRoot, AppDataPaths Paths, LibraryFolders Folders)>
        PrepareLegacyAsync(OwnedValidationLaunchEnvironment scope, string encodedMarker,
            CancellationToken token)
    {
        string dataRoot = scope.LegacyDataRoot
            ?? throw new InvalidDataException("test.legacy_scope_required");
        await using ILegacyStartupSession session =
            await scope.Coordinator.BeginLegacyStartupAsync(dataRoot, token);
        AppDataPaths paths = session.StartupPaths;
        string inbox = Path.Combine(paths.RootDirectory, "inbox");
        string library = Path.Combine(paths.RootDirectory, "library");
        await EnsureLegacyRoleAsync(scope, session, paths.RootDirectory, inbox, token);
        await EnsureLegacyRoleAsync(scope, session, paths.RootDirectory, library, token);
        var folders = new LibraryFolders(inbox, library, paths.DefaultWorkDirectory);
        var contexts = new FixedContexts(paths.DatabasePath, create: true);
        await using (MediaDesktopDbContext db = await contexts.CreateDbContextAsync(token))
            await db.Database.MigrateAsync(token);
        await new EfDirectorySettingsStore(contexts).SaveAsync(folders, token);
        await ((ICurrentLibraryRootRoleBinder)session).BindCurrentLibraryRootAsync(library, token);
        await AssertStandardSettingsAsync(paths.DatabasePath, folders, token);
        await session.CompleteDrainAsync(token);
        return (encodedMarker, paths.RootDirectory, paths, folders);
    }

    private static async Task EnsureLegacyRoleAsync(OwnedValidationLaunchEnvironment scope,
        ILegacyStartupSession session, string parent, string path, CancellationToken token)
    {
        using RootIdentityProbeResult probe = scope.IdentityProbe.Probe(path);
        if (probe.State == RootIdentityProbeState.NotFound)
        {
            using ILegacyCreatedRootUse created =
                await session.CreateContainedRootAsync(parent, Path.GetFileName(path), token);
            Assert.True(created.Root.AncestryVerified);
            return;
        }
        Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, probe.State);
        Assert.NotNull(probe.Handle);
        Assert.True(probe.Handle!.Snapshot.AncestryVerified);
    }

    private static async Task AssertStandardSettingsAsync(string database, LibraryFolders expected,
        CancellationToken token)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(
            new SqliteConnectionStringBuilder
            {
                DataSource = database,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString()).Options;
        await using var db = new MediaDesktopDbContext(options);
        AppSettingsRow settings = await db.AppSettings.AsNoTracking()
            .SingleAsync(row => row.Id == 1, token);
        Assert.Equal(expected.InboxDirectory, settings.InboxDirectory);
        Assert.Equal(expected.LibraryDirectory, settings.LibraryDirectory);
        Assert.Equal(expected.WorkDirectory, settings.WorkDirectory);
        Assert.False(settings.AutoScanEnabled);
        Assert.False(settings.PageRefreshEnabled);
        Assert.Empty(await db.MediaAssets.AsNoTracking().ToArrayAsync(token));
    }

    private static async Task WritePreparationReceiptAsync(OwnedValidationLaunchEnvironment scope,
        OwnedValidationMarker marker, string stage, string mode, string productMarker,
        string dataRoot, AppDataPaths paths, LibraryFolders folders, CancellationToken token)
    {
        Assert.True(Path.IsPathFullyQualified(dataRoot));
        RoleObservation[] roles = ObserveRoles(scope.IdentityProbe, dataRoot, mode, paths, folders);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folders.InboxDirectory));

        byte[] png = Convert.FromBase64String(OnePixelPngBase64);
        string pngSha = Convert.ToHexString(SHA256.HashData(png));
        Assert.Equal(OnePixelPngSha256, pngSha);
        Assert.Equal(68L, png.LongLength);
        var limits = new CbzReadLimits();
        using (var sample = new MemoryStream(png, writable: false))
        {
            (int width, int height) = await CbzImageValidation.HeaderAsync(sample,
                ComicImageFormat.Png, limits, new CbzHeaderBudget(limits), token);
            Assert.Equal(1, width);
            Assert.Equal(1, height);
        }
        string inboxSample = Path.Combine(folders.InboxDirectory, SampleFileName);
        WriteNew(inboxSample, png);
        (long sampleLength, string persistedSampleSha) = await HashExactFileAsync(inboxSample, token);
        Assert.Equal(png.LongLength, sampleLength);
        Assert.Equal(pngSha, persistedSampleSha);

        string databaseHash = (await HashExactFileAsync(paths.DatabasePath, token)).Sha256;
        string markerPath = Path.Combine(stage, ProductMarkerFileName);
        WriteNew(markerPath, System.Text.Encoding.UTF8.GetBytes(productMarker));
        string markerSha = (await HashExactFileAsync(markerPath, token)).Sha256;
        string fixtureId = Guid.NewGuid().ToString("D");
        byte[] readyReceipt = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "tracefold.d3.owned-library-lifecycle-ui-ready",
            schemaVersion = FixtureVersion,
            helperAbiVersion = 1,
            fixtureId,
            mode,
            stage,
            scopeId = scope.ScopeId.ToString("D"),
            namespaceName = scope.NamespaceName,
            markerMode = marker.Mode.ToString(),
            sandboxRoot = scope.VerifiedSandboxRoot,
            sandboxIdentity = Identity(marker.SandboxRootIdentity),
            dataRoot,
            dataRootIdentity = Identity(ObserveDirectory(scope.IdentityProbe, dataRoot, dataRoot)),
            database = new { path = paths.DatabasePath, sha256 = databaseHash },
            settings = new
            {
                inbox = folders.InboxDirectory,
                library = folders.LibraryDirectory,
                work = folders.WorkDirectory,
                autoScanEnabled = false,
                pageRefreshEnabled = false
            },
            roles,
            sample = new
            {
                fileName = SampleFileName,
                inboxPath = inboxSample,
                inboxRootIdentity = Identity(ObserveDirectory(scope.IdentityProbe, folders.InboxDirectory, dataRoot)),
                length = sampleLength,
                sha256 = persistedSampleSha,
                source = "apps/media-desktop/tests/TraceFold.Media.Infrastructure.Tests/LibraryLifecycle/EfLibraryLifecycleStoreTests.cs:553:OnePixelPng",
                headerWidth = 1,
                headerHeight = 1
            },
            expectedLifecycleFlow = new[]
            {
                new { action = "Archive", from = "Active", to = "Archived", version = 2 },
                new { action = "Restore", from = "Archived", to = "Active", version = 3 },
                new { action = "Remove", from = "Active", to = "Removed", version = 4 },
                new { action = "Restore", from = "Removed", to = "Active", version = 5 }
            },
            checkpointFiles = new
            {
                archived = ArchivedCheckpointFileName,
                removed = RemovedCheckpointFileName,
                finalReadOnlyProof = ReadOnlyProofFileName
            },
            requiredCheckpointEnvironment = new
            {
                tagNameVariable = TagNameVariable,
                tagNameRequired = true,
                tagIdVariable = TagIdVariable,
                tagIdRequired = false,
                tagIdUse = "optional-cross-check-only"
            },
            productMarkerFile = markerPath,
            productMarkerSha256 = markerSha,
            tokenPersisted = false,
            parentJobBeforeBeginRequired = true,
            parentTokenInMemoryOnly = true,
            assetPreseeded = false,
            scanRequested = false,
            hostStarted = false,
            contentCopiedOutsideOwnedTree = false,
            cleanupRequested = false,
            productLaunchRequiresSeparateAuthorization = true
        });
        await WriteNewAsync(Path.Combine(stage, ReadyReceiptFileName), readyReceipt, token);
    }

    private static async Task WritePersistentCheckpointAsync(ReadOnlyOwnedScope scope,
        OwnedValidationMarker marker, string stage, string mode, CancellationToken token)
    {
        Assert.True(Enum.IsDefined(marker.Mode));
        string tagName = Required(TagNameVariable);
        Assert.False(string.IsNullOrWhiteSpace(tagName));
        string? tagIdText = Environment.GetEnvironmentVariable(TagIdVariable);
        Guid? expectedTagId = null;
        if (!string.IsNullOrWhiteSpace(tagIdText))
        {
            Assert.True(Guid.TryParseExact(tagIdText, "D", out Guid parsedTagId)
                && parsedTagId != Guid.Empty);
            expectedTagId = parsedTagId;
        }
        string dataRoot = scope.DataRoot;
        LibraryFolders expectedFolders = marker.Mode == OwnedValidationLaunchMode.Managed
            ? new(
                Path.Combine(dataRoot, SpaceDescriptorContract.InboxDirectory),
                Path.Combine(dataRoot, SpaceDescriptorContract.LibraryDirectory),
                Path.Combine(dataRoot, SpaceDescriptorContract.WorkDirectory))
            : new(
                Path.Combine(dataRoot, "inbox"),
                Path.Combine(dataRoot, "library"),
                Path.Combine(dataRoot, "work"));
        string database = scope.DatabasePath;
        string readyPath = Path.Combine(stage, ReadyReceiptFileName);
        string readySha = (await HashExactFileAsync(readyPath, token)).Sha256;
        ReadyEvidence ready = ReadReady(readyPath);
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(stage),
            Path.TrimEndingDirectorySeparator(ready.Stage)));
        Assert.Equal(scope.ScopeId.ToString("D"), ready.ScopeId);
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(dataRoot, ready.DataRoot));
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(database, ready.DatabasePath));
        Assert.Equal(SampleFileName, ready.SampleFileName);
        Assert.Equal(68L, ready.SampleLength);
        Assert.Equal(OnePixelPngSha256, ready.SampleSha256);
        string readySampleSha = ready.SampleSha256.ToUpperInvariant();
        scope.RequireStable();
        LifecycleStep[] expected = mode switch
        {
            ArchivedCheckpointMode =>
            [
                new(LibraryLifecycleState.Active, LibraryLifecycleAction.Archive,
                    LibraryLifecycleState.Archived, 2)
            ],
            RemovedCheckpointMode =>
            [
                new(LibraryLifecycleState.Active, LibraryLifecycleAction.Archive,
                    LibraryLifecycleState.Archived, 2),
                new(LibraryLifecycleState.Archived, LibraryLifecycleAction.Restore,
                    LibraryLifecycleState.Active, 3),
                new(LibraryLifecycleState.Active, LibraryLifecycleAction.Remove,
                    LibraryLifecycleState.Removed, 4)
            ],
            ReadOnlyProofMode =>
            [
                new(LibraryLifecycleState.Active, LibraryLifecycleAction.Archive,
                    LibraryLifecycleState.Archived, 2),
                new(LibraryLifecycleState.Archived, LibraryLifecycleAction.Restore,
                    LibraryLifecycleState.Active, 3),
                new(LibraryLifecycleState.Active, LibraryLifecycleAction.Remove,
                    LibraryLifecycleState.Removed, 4),
                new(LibraryLifecycleState.Removed, LibraryLifecycleAction.Restore,
                    LibraryLifecycleState.Active, 5)
            ],
            _ => throw new ArgumentException("test.unknown_checkpoint_mode")
        };
        string outputName = mode switch
        {
            ArchivedCheckpointMode => ArchivedCheckpointFileName,
            RemovedCheckpointMode => RemovedCheckpointFileName,
            ReadOnlyProofMode => ReadOnlyProofFileName,
            _ => throw new ArgumentException("test.unknown_checkpoint_mode")
        };

        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(
            new SqliteConnectionStringBuilder
            {
                DataSource = database,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            }.ToString()).Options;

        string[] sidecarsBefore = Sidecars(database);
        string databaseHashBefore = (await HashExactFileAsync(database, token)).Sha256;
        MediaAssetRow asset;
        AppSettingsRow settings;
        LibraryLifecycleOperationRow[] operationRows;
        LibraryLifecycleRecordedOperation[] acknowledgements;
        await using (var db = new MediaDesktopDbContext(options))
        {
            settings = await db.AppSettings.AsNoTracking().SingleAsync(row => row.Id == 1, token);
            Assert.Equal(expectedFolders.InboxDirectory, settings.InboxDirectory);
            Assert.Equal(expectedFolders.LibraryDirectory, settings.LibraryDirectory);
            Assert.Equal(expectedFolders.WorkDirectory, settings.WorkDirectory);
            asset = Assert.Single(await db.MediaAssets.AsNoTracking()
                .Include(row => row.Authors)
                .Include(row => row.Tags)
                .ThenInclude(link => link.Tag)
                .Where(row => row.StorageRoot == LibraryStorageRoot.Library
                    && row.ActualFilename == ready.SampleFileName
                    && row.Size == ready.SampleLength
                    && row.Sha256 == readySampleSha)
                .ToArrayAsync(token));
            Assert.Equal(readySampleSha, asset.Sha256.ToUpperInvariant());
            Assert.Equal(ready.SampleLength, asset.Size);
            Assert.Equal(expected[^1].To, asset.LifecycleState);
            Assert.Equal(expected[^1].Version, asset.LifecycleVersion);
            Assert.True(asset.MetadataVersion > 0);
            operationRows = await db.LibraryLifecycleOperations.AsNoTracking()
                .Where(row => row.AssetId == asset.Id)
                .OrderBy(row => row.RecordedAtUtc)
                .ThenBy(row => row.OperationId)
                .ToArrayAsync(token);
        }

        Guid tagId;
        string priorArchiveName = "";
        string priorArchiveSha = "";
        PriorCheckpoint? priorArchiveCheckpoint = null;
        if (mode == ArchivedCheckpointMode)
        {
            tagId = ResolveTagId(asset, tagName, expectedTagId);
        }
        else
        {
            string priorArchive = Path.Combine(stage, ArchivedCheckpointFileName);
            priorArchiveSha = (await HashExactFileAsync(priorArchive, token)).Sha256;
            priorArchiveCheckpoint = ReadCheckpoint(priorArchive, scope.ScopeId.ToString("D"),
                readySha, ArchivedCheckpointMode, scope.Marker.Mode.ToString());
            Assert.Equal(tagName, priorArchiveCheckpoint.TagName);
            if (expectedTagId is Guid assertedTagId)
                Assert.Equal(assertedTagId, priorArchiveCheckpoint.TagId);
            tagId = priorArchiveCheckpoint.TagId;
            Assert.Equal(tagId, ResolveTagId(asset, tagName, expectedTagId));
            priorArchiveName = ArchivedCheckpointFileName;
        }

        Assert.Equal(expected.Length, operationRows.Length);
        Assert.Equal(operationRows.Length,
            operationRows.Select(row => row.OperationId).Distinct().Count());
        (LibraryLifecycleOperationRow Row, LibraryLifecycleRecordedOperation Acknowledgement)[] decoded =
            operationRows.Select(row => (Row: row, Acknowledgement: LibraryLifecycleOperationCodec.Decode(row)))
                .OrderBy(item => item.Acknowledgement.ResultBinding.LifecycleVersion)
                .ToArray();
        operationRows = decoded.Select(item => item.Row).ToArray();
        acknowledgements = decoded.Select(item => item.Acknowledgement).ToArray();
        for (int index = 0; index < expected.Length; index++)
        {
            LifecycleStep step = expected[index];
            LibraryLifecycleOperationRow row = operationRows[index];
            LibraryLifecycleRecordedOperation acknowledgement = acknowledgements[index];
            Assert.Equal(asset.Id, row.AssetId);
            Assert.Equal(row.OperationId, acknowledgement.Intent.Request.OperationId);
            Assert.Equal(asset.Id, acknowledgement.Intent.Request.AssetId);
            Assert.Equal(step.Action, acknowledgement.Intent.Request.Action);
            Assert.Equal(step.From, acknowledgement.Intent.FromState);
            Assert.Equal(step.To, acknowledgement.Intent.TargetState);
            Assert.Equal(asset.MetadataVersion,
                acknowledgement.Intent.Request.ExpectedMetadataVersion);
            Assert.Equal(asset.Id, acknowledgement.Intent.Binding.AssetId);
            Assert.Equal(asset.NormalizedRelativePath,
                acknowledgement.Intent.Binding.NormalizedRelativePath);
            Assert.Equal(asset.MetadataVersion,
                acknowledgement.Intent.Binding.MetadataVersion);
            Assert.NotNull(acknowledgement.Intent.Binding.Content);
            Assert.Equal(OnePixelPngSha256,
                acknowledgement.Intent.Binding.Content!.Sha256.ToUpperInvariant());
            Assert.Equal(asset.Size, acknowledgement.Intent.Binding.Content!.Length);
            Assert.Equal(asset.Id, acknowledgement.ResultBinding.AssetId);
            Assert.Equal(asset.NormalizedRelativePath,
                acknowledgement.ResultBinding.NormalizedRelativePath);
            Assert.Equal(asset.MetadataVersion,
                acknowledgement.ResultBinding.MetadataVersion);
            Assert.NotNull(acknowledgement.ResultBinding.Content);
            Assert.Equal(OnePixelPngSha256,
                acknowledgement.ResultBinding.Content!.Sha256.ToUpperInvariant());
            Assert.Equal(asset.Size, acknowledgement.ResultBinding.Content!.Length);
            Assert.Equal(step.Version - 1, acknowledgement.Intent.Binding.LifecycleVersion);
            Assert.Equal(step.Version, acknowledgement.ResultBinding.LifecycleVersion);
            Assert.True(acknowledgement.ResultBinding.LifecycleVersion
                > acknowledgement.Intent.Binding.LifecycleVersion);
            if (index != 0)
                Assert.True(operationRows[index].RecordedAtUtc
                    >= operationRows[index - 1].RecordedAtUtc);
        }

        RootIdentity libraryIdentity = ObserveDirectory(scope.IdentityProbe,
            settings.LibraryDirectory, dataRoot);
        string assetPath = ExactUnder(settings.LibraryDirectory, asset.RelativePath);
        (long assetLength, string assetSha) = await HashExactFileAsync(assetPath, token);
        Assert.Equal(asset.Size, assetLength);
        Assert.Equal(asset.Sha256.ToUpperInvariant(), assetSha);
        Assert.Equal(OnePixelPngSha256, assetSha);
        string[] metadataEvidence = MetadataEvidence(asset);
        Assert.NotEmpty(metadataEvidence);
        string expectedTagEvidence = $"tag:{tagId:D}:{tagName}";
        Assert.Contains(expectedTagEvidence, metadataEvidence);
        LibraryMetadataOnlyDetailsDto? metadataOnly = null;
        string[] metadataOnlyEvidence = [];
        if (mode != ReadOnlyProofMode)
        {
            metadataOnly = await new EfLibraryQueryStore(new FixedReadOnlyContexts(database))
                .GetMetadataOnlyDetailsAsync(new(asset.Id, expected[^1].To, expected[^1].Version), token);
            LibraryMetadataOnlyDetailsDto actual = Assert.IsType<LibraryMetadataOnlyDetailsDto>(metadataOnly);
            metadataOnly = actual;
            Assert.Equal(asset.Id, actual.AssetId);
            Assert.Equal(asset.ActualFilename, actual.ActualFilename);
            Assert.Equal(asset.MetadataVersion, actual.MetadataVersion);
            Assert.Equal(actual.MetadataVersion, actual.Metadata.Version);
            Assert.Equal(expected[^1].To, actual.LifecycleState);
            Assert.Equal(expected[^1].Version, actual.LifecycleVersion);
            Assert.Equal(asset.Size, actual.Size);
            Assert.Equal(asset.Sha256.ToUpperInvariant(), actual.Sha256.ToUpperInvariant());
            metadataOnlyEvidence = MetadataEvidence(actual.Metadata);
            Assert.NotEmpty(metadataOnlyEvidence);
            Assert.Contains(expectedTagEvidence, metadataOnlyEvidence);
        }

        if (mode is RemovedCheckpointMode or ReadOnlyProofMode)
        {
            PriorCheckpoint archive = Assert.IsType<PriorCheckpoint>(priorArchiveCheckpoint);
            AssertSameCheckpoint(archive, asset, assetPath, assetSha,
                tagId, tagName);
            Assert.True(archive.MetadataOnlyVerified);
            Assert.Contains(expectedTagEvidence, archive.MetadataEvidence);
        }
        string priorRemovedName = "";
        string priorRemovedSha = "";
        PriorCheckpoint? priorRemovedCheckpoint = null;
        if (mode == ReadOnlyProofMode)
        {
            string priorRemoved = Path.Combine(stage, RemovedCheckpointFileName);
            priorRemovedSha = (await HashExactFileAsync(priorRemoved, token)).Sha256;
            priorRemovedCheckpoint = ReadCheckpoint(priorRemoved, scope.ScopeId.ToString("D"),
                readySha, RemovedCheckpointMode, scope.Marker.Mode.ToString(), priorArchiveSha);
            AssertSameCheckpoint(priorRemovedCheckpoint, asset, assetPath, assetSha,
                tagId, tagName);
            Assert.True(priorRemovedCheckpoint.MetadataOnlyVerified);
            Assert.Contains(expectedTagEvidence, priorRemovedCheckpoint.MetadataEvidence);
            priorRemovedName = RemovedCheckpointFileName;
        }

        string databaseHashAfter = (await HashExactFileAsync(database, token)).Sha256;
        Assert.Equal(databaseHashBefore, databaseHashAfter);
        string[] sidecarsAfter = Sidecars(database);
        byte[] receipt = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = mode == ReadOnlyProofMode
                ? "tracefold.d3.owned-library-lifecycle-readonly-proof"
                : "tracefold.d3.owned-library-lifecycle-checkpoint",
            schemaVersion = FixtureVersion,
            helperAbiVersion = 1,
            checkpoint = mode,
            sourceOfTruth = "product-normal-close-then-readonly-helper",
            parentProductNormalExitRequired = true,
            stageReuseRequired = true,
            checkpointFilesCreateNew = true,
            readyReceiptFile = ReadyReceiptFileName,
            readyReceiptSha256 = readySha,
            readOnlyScopeApi = "OwnedValidationSpaceServicesFactory.VerifyKnownReadOnlyScope",
            readOnlyScopeVerified = true,
            currentSidMatchedMarker = true,
            physicalAncestryVerified = true,
            registryWriterSessionCount = 0,
            registrySnapshotStable = true,
            registryLockOpened = false,
            coordinatorCreated = false,
            initializationPerformed = false,
            acquireCalled = false,
            registryRawSha256 = scope.RegistryRawSha256,
            registryFileIdentity = Identity(scope.RegistryFileIdentity),
            descriptorRawSha256 = scope.DescriptorRawSha256,
            descriptorFileIdentity = scope.DescriptorFileIdentity is { } descriptorIdentity
                ? Identity(descriptorIdentity) : null,
            readyArtifactRawSha256 = scope.ReadyArtifactRawSha256,
            readyArtifactFileIdentity = scope.ReadyArtifactFileIdentity is { } readyArtifactIdentity
                ? Identity(readyArtifactIdentity) : null,
            scopeId = scope.ScopeId.ToString("D"),
            namespaceName = scope.NamespaceName,
            markerMode = marker.Mode.ToString(),
            dataRoot,
            dataRootIdentity = Identity(ObserveDirectory(scope.IdentityProbe, dataRoot, dataRoot)),
            database = new
            {
                path = database,
                openedReadOnly = true,
                mainSha256Before = databaseHashBefore,
                mainSha256After = databaseHashAfter,
                mainUnchanged = databaseHashBefore == databaseHashAfter,
                sidecarsBefore,
                sidecarsAfter
            },
            settings = new
            {
                inbox = settings.InboxDirectory,
                library = settings.LibraryDirectory,
                work = settings.WorkDirectory,
                autoScanEnabled = settings.AutoScanEnabled,
                pageRefreshEnabled = settings.PageRefreshEnabled
            },
            asset = new
            {
                id = asset.Id.ToString("D"),
                actualFilename = asset.ActualFilename,
                relativePath = asset.RelativePath,
                normalizedRelativePath = asset.NormalizedRelativePath,
                path = assetPath,
                libraryRootIdentity = Identity(libraryIdentity),
                metadataVersion = asset.MetadataVersion,
                boundTagId = tagId.ToString("D"),
                boundTagName = tagName,
                metadataEvidence,
                lifecycleState = asset.LifecycleState.ToString(),
                lifecycleVersion = asset.LifecycleVersion,
                length = assetLength,
                sha256 = assetSha,
                contentUnchanged = assetSha == OnePixelPngSha256
            },
            metadataOnly = metadataOnly is null ? null : new
            {
                assetId = metadataOnly!.AssetId.ToString("D"),
                actualFilename = metadataOnly!.ActualFilename,
                metadataVersion = metadataOnly!.MetadataVersion,
                lifecycleState = metadataOnly!.LifecycleState.ToString(),
                lifecycleVersion = metadataOnly!.LifecycleVersion,
                metadataEvidence = metadataOnlyEvidence,
                size = metadataOnly!.Size,
                sha256 = metadataOnly!.Sha256.ToUpperInvariant(),
                returnedPath = false,
                returnedPreview = false,
                returnedSourceLease = false,
                returnedAutoplay = false
            },
            lifecycleHistory = acknowledgements.Select((acknowledgement, index) => new
            {
                operationId = operationRows[index].OperationId.ToString("D"),
                assetId = operationRows[index].AssetId.ToString("D"),
                payloadVersion = operationRows[index].PayloadVersion,
                recordedAtUtc = operationRows[index].RecordedAtUtc,
                action = acknowledgement.Intent.Request.Action.ToString(),
                fromState = acknowledgement.Intent.FromState.ToString(),
                targetState = acknowledgement.Intent.TargetState.ToString(),
                beforeLifecycleVersion = acknowledgement.Intent.Binding.LifecycleVersion,
                resultLifecycleVersion = acknowledgement.ResultBinding.LifecycleVersion,
                intentSha256 = HashUtf8(operationRows[index].IntentJson),
                resultSha256 = HashUtf8(operationRows[index].ResultJson)
            }).ToArray(),
            operationCount = operationRows.Length,
            uniqueOperationCount = operationRows.Select(row => row.OperationId).Distinct().Count(),
            metadataOnlyVerified = metadataOnly is not null,
            uiTagBindingRequired = true,
            priorCheckpoint = new
            {
                archiveFile = priorArchiveName,
                archiveSha256 = priorArchiveSha,
                removedFile = priorRemovedName,
                removedSha256 = priorRemovedSha
            },
            nextProductStep = mode switch
            {
                ArchivedCheckpointMode => "reopen and use Archived metadata-only, then Restore",
                RemovedCheckpointMode => "reopen and use Removed metadata-only, then Restore",
                _ => null
            },
            requiredMetadataOnlyState = mode switch
            {
                ArchivedCheckpointMode => LibraryLifecycleState.Archived.ToString(),
                RemovedCheckpointMode => LibraryLifecycleState.Removed.ToString(),
                _ => null
            },
            nextLifecycleAction = mode is ArchivedCheckpointMode or RemovedCheckpointMode
                ? LibraryLifecycleAction.Restore.ToString()
                : null,
            writerOpened = false,
            previewOrAudioAdmissionOpened = false,
            repairOrFlushRequested = false,
            cleanupRequested = false,
            physicalFileDeleted = false
        });
        scope.RequireStable();
        await WriteNewAsync(Path.Combine(stage, outputName), receipt, token);
    }

    private static async Task RunReadOnlyCheckpointAsync(string encodedMarker, string tokenSecret,
        string stage, string mode, CancellationToken token)
    {
        ReadOnlyOwnedScope scope = ReadOnlyOwnedScope.Create(
            encodedMarker, tokenSecret, stage, token);
        Exception? bodyFailure = null;
        try { await WritePersistentCheckpointAsync(scope, scope.Marker, stage, mode, token); }
        catch (Exception failure) { bodyFailure = failure; }

        var closeFailures = new List<Exception>();
        try { scope.Dispose(); }
        catch (Exception failure) { closeFailures.Add(failure); }
        if (bodyFailure is not null && closeFailures.Count != 0)
            throw new AggregateException("test.readonly_scope_body_and_close_failed",
                [bodyFailure, .. closeFailures]);
        if (bodyFailure is not null) ExceptionDispatchInfo.Capture(bodyFailure).Throw();
        if (closeFailures.Count != 0)
            throw new AggregateException("test.readonly_scope_close_failed", closeFailures);
    }

    private static string[] MetadataEvidence(MediaAssetRow asset)
    {
        var evidence = new List<string>();
        if (!string.IsNullOrWhiteSpace(asset.DisplayName))
            evidence.Add("display-name:" + asset.DisplayName);
        if (asset.SeriesId is Guid series)
            evidence.Add("series:" + series.ToString("D"));
        evidence.AddRange(asset.Authors.OrderBy(item => item.Ordinal)
            .Select(item => "author:" + item.AuthorId.ToString("D")));
        evidence.AddRange(asset.Tags
            .Where(item => StringComparer.Ordinal.Equals(item.Tag.Kind, "tag"))
            .OrderBy(item => item.Ordinal)
            .Select(item => $"tag:{item.TagId:D}:{item.Tag.DisplayName}"));
        return evidence.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static Guid ResolveTagId(MediaAssetRow asset, string tagName, Guid? expectedTagId)
    {
        Guid[] matches = asset.Tags
            .Where(link => StringComparer.Ordinal.Equals(link.Tag.Kind, "tag")
                && StringComparer.Ordinal.Equals(link.Tag.DisplayName, tagName))
            .Select(link => link.TagId)
            .Distinct()
            .ToArray();
        Guid tagId = Assert.Single(matches);
        Assert.NotEqual(Guid.Empty, tagId);
        if (expectedTagId is Guid expected) Assert.Equal(expected, tagId);
        return tagId;
    }

    private static string[] MetadataEvidence(MetadataDocument metadata)
    {
        var evidence = new List<string>();
        if (!string.IsNullOrWhiteSpace(metadata.DisplayName))
            evidence.Add("display-name:" + metadata.DisplayName);
        if (metadata.Series is { } series)
            evidence.Add("series:" + series.Id.ToString("D"));
        evidence.AddRange(metadata.Authors.Select(item => "author:" + item.Id.ToString("D")));
        evidence.AddRange(metadata.Tags
            .Where(item => item.Kind == TaxonomyKind.Tag)
            .Select(item => $"tag:{item.Id:D}:{item.DisplayName}"));
        return evidence.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static PriorCheckpoint ReadCheckpoint(string path, string expectedScopeId,
        string expectedReadySha256, string expectedCheckpoint, string expectedMarkerMode,
        string? expectedArchiveSha256 = null)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        JsonElement asset = root.GetProperty("asset");
        Assert.Equal("tracefold.d3.owned-library-lifecycle-checkpoint",
            root.GetProperty("schema").GetString());
        Assert.Equal(FixtureVersion, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(1, root.GetProperty("helperAbiVersion").GetInt32());
        Assert.Equal(expectedCheckpoint, root.GetProperty("checkpoint").GetString());
        Assert.Equal(expectedScopeId, root.GetProperty("scopeId").GetString());
        Assert.Equal(expectedMarkerMode, root.GetProperty("markerMode").GetString());
        Assert.Equal("product-normal-close-then-readonly-helper",
            root.GetProperty("sourceOfTruth").GetString());
        Assert.Equal(ReadyReceiptFileName, root.GetProperty("readyReceiptFile").GetString());
        Assert.Equal(expectedReadySha256, root.GetProperty("readyReceiptSha256").GetString());
        Assert.True(root.GetProperty("stageReuseRequired").GetBoolean());
        Assert.True(root.GetProperty("checkpointFilesCreateNew").GetBoolean());
        Assert.True(root.GetProperty("metadataOnlyVerified").GetBoolean());
        Assert.Equal(expectedCheckpoint == ArchivedCheckpointMode ? "Archived" : "Removed",
            asset.GetProperty("lifecycleState").GetString());
        Assert.Equal(expectedCheckpoint == ArchivedCheckpointMode ? 2L : 4L,
            asset.GetProperty("lifecycleVersion").GetInt64());
        JsonElement prior = root.GetProperty("priorCheckpoint");
        if (expectedCheckpoint == ArchivedCheckpointMode)
        {
            Assert.Equal("", prior.GetProperty("archiveFile").GetString());
            Assert.Equal("", prior.GetProperty("archiveSha256").GetString());
        }
        else
        {
            Assert.Equal(ArchivedCheckpointFileName, prior.GetProperty("archiveFile").GetString());
            Assert.Equal(expectedArchiveSha256, prior.GetProperty("archiveSha256").GetString());
            Assert.Equal("", prior.GetProperty("removedFile").GetString());
            Assert.Equal("", prior.GetProperty("removedSha256").GetString());
        }
        Guid id = Guid.ParseExact(asset.GetProperty("id").GetString()!, "D");
        string[] metadata = asset.GetProperty("metadataEvidence")
            .EnumerateArray().Select(item => item.GetString()!).ToArray();
        return new(id,
            asset.GetProperty("relativePath").GetString()!,
            asset.GetProperty("normalizedRelativePath").GetString()!,
            asset.GetProperty("path").GetString()!,
            asset.GetProperty("sha256").GetString()!,
            asset.GetProperty("metadataVersion").GetInt64(),
            Guid.ParseExact(asset.GetProperty("boundTagId").GetString()!, "D"),
            asset.GetProperty("boundTagName").GetString()!,
            metadata,
            root.GetProperty("metadataOnlyVerified").GetBoolean());
    }

    private static ReadyEvidence ReadReady(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        JsonElement identity = root.GetProperty("dataRootIdentity");
        return new(root.GetProperty("stage").GetString()!,
            root.GetProperty("scopeId").GetString()!,
            root.GetProperty("dataRoot").GetString()!,
            root.GetProperty("database").GetProperty("path").GetString()!,
            root.GetProperty("sample").GetProperty("fileName").GetString()!,
            root.GetProperty("sample").GetProperty("length").GetInt64(),
            root.GetProperty("sample").GetProperty("sha256").GetString()!,
            identity.GetProperty("volumeSerialNumber").GetUInt64(),
            identity.GetProperty("fileId").GetString()!);
    }

    private static void AssertSameCheckpoint(PriorCheckpoint prior, MediaAssetRow asset,
        string path, string sha256, Guid tagId, string tagName)
    {
        Assert.Equal(prior.AssetId, asset.Id);
        Assert.Equal(prior.RelativePath, asset.RelativePath);
        Assert.Equal(prior.NormalizedRelativePath, asset.NormalizedRelativePath);
        Assert.Equal(prior.AssetPath, path);
        Assert.Equal(prior.ContentSha256, sha256);
        Assert.Equal(prior.MetadataVersion, asset.MetadataVersion);
        Assert.Equal(prior.TagId, tagId);
        Assert.Equal(prior.TagName, tagName);
    }

    private static RoleObservation[] ObserveRoles(IRootIdentityProbe probe,
        string dataRoot, string mode, AppDataPaths paths, LibraryFolders folders)
    {
        string[] managedRoles =
        [
            SpaceDescriptorContract.DatabaseDirectory,
            SpaceDescriptorContract.InboxDirectory,
            SpaceDescriptorContract.LibraryDirectory,
            SpaceDescriptorContract.WorkDirectory,
            SpaceDescriptorContract.LogsDirectory,
            SpaceDescriptorContract.SoftwareDirectory,
            SpaceDescriptorContract.CacheDirectory
        ];
        var roles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["inbox"] = folders.InboxDirectory,
            ["library"] = folders.LibraryDirectory,
            ["work"] = folders.WorkDirectory,
            ["logs"] = paths.LogsDirectory
        };
        if (mode == ManagedPreparationMode)
            foreach (string role in managedRoles) roles[role] = Path.Combine(dataRoot, role);
        return roles.Select(item => ObserveDirectory(probe, item.Key, item.Value, dataRoot)).ToArray();
    }

    private static RootIdentity ObserveDirectory(IRootIdentityProbe probe,
        string path, string dataRoot)
    {
        using RootIdentityProbeResult observed = probe.Probe(path);
        Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, observed.State);
        Assert.NotNull(observed.Handle);
        IRootIdentityHandle handle = observed.Handle!;
        Assert.True(handle.Snapshot.AncestryVerified);
        using RootIdentityProbeResult root = probe.Probe(dataRoot);
        Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, root.State);
        Assert.NotNull(root.Handle);
        IRootIdentityHandle rootHandle = root.Handle!;
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(path),
            Path.TrimEndingDirectorySeparator(handle.Snapshot.CanonicalPath)));
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(dataRoot),
            Path.TrimEndingDirectorySeparator(rootHandle.Snapshot.CanonicalPath)));
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(path),
                Path.TrimEndingDirectorySeparator(dataRoot)))
            Assert.Contains(rootHandle.Snapshot.Identity, handle.Snapshot.AncestorIdentities);
        return handle.Snapshot.Identity;
    }

    private static RoleObservation ObserveDirectory(IRootIdentityProbe probe,
        string role, string path, string dataRoot)
    => new(role, path, Identity(ObserveDirectory(probe, path, dataRoot)));

    private static void VerifyStage(IRootIdentityProbe probe,
        OwnedValidationMarker marker, string stage)
    {
        Assert.True(Path.IsPathFullyQualified(stage));
        using RootIdentityProbeResult observed = probe.Probe(stage);
        Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, observed.State);
        Assert.NotNull(observed.Handle);
        Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(stage)),
            Path.TrimEndingDirectorySeparator(observed.Handle!.Snapshot.CanonicalPath)));
        Assert.Contains(marker.SandboxRootIdentity, observed.Handle!.Snapshot.AncestorIdentities);
        string parent = Path.GetDirectoryName(observed.Handle.Snapshot.CanonicalPath)
            ?? throw new InvalidDataException("test.stage_parent_required");
        using RootIdentityProbeResult parentProbe = probe.Probe(parent);
        Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, parentProbe.State);
        Assert.NotNull(parentProbe.Handle);
        Assert.Equal(marker.SandboxRootIdentity, parentProbe.Handle!.Snapshot.Identity);
    }

    private static FileStream OpenPinned(string path, out RootIdentity identity)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            identity = Win32RootIdentityResolver.ReadExactRegularFileIdentity(stream, path);
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static byte[] ReadPinned(FileStream stream, int limit)
    {
        stream.Position = 0;
        return SpaceRegistryFile.ReadStream(stream, limit);
    }

    private static void RequirePinnedPathUnchanged(string path, RootIdentity expectedIdentity,
        byte[] expectedBytes, int limit)
    {
        using FileStream current = OpenPinned(path, out RootIdentity actualIdentity);
        Assert.Equal(expectedIdentity, actualIdentity);
        Assert.Equal(expectedBytes, ReadPinned(current, limit));
    }

    private static SpaceRegistryDocument DeserializeRegistry(byte[] bytes)
    {
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 8
        });
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("schemaVersion", out JsonElement schema)
            || !schema.TryGetInt32(out int version))
            throw new InvalidDataException("space.registry_missing");
        return version switch
        {
            SpaceRegistryDocument.SchemaVersion => SpaceRegistryCodec.Deserialize(bytes),
            SpaceRegistryV3Document.SchemaVersion => SpaceRegistryV3Codec.Deserialize(bytes).Registry,
            _ => throw new InvalidDataException("space.registry_schema_unknown")
        };
    }

    private static async Task<(long Length, string Sha256)> HashExactFileAsync(
        string path, CancellationToken token)
    {
        var attributes = File.GetAttributes(path);
        Assert.Equal(0, (int)(attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)));
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            131072, FileOptions.Asynchronous);
        Win32RootIdentityResolver.RequireExactRegularFile(stream, path);
        string sha = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        return (stream.Length, sha);
    }

    private static string ExactUnder(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("test.relative_asset_path_required");
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.GetFullPath(Path.Combine(fullRoot,
            relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("test.asset_path_outside_data_root");
        return full;
    }

    private static RootIdentityObservation Identity(RootIdentity identity)
    => new(identity.VolumeSerialNumber, identity.FileId);

    private static string HashUtf8(string value)
    => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    private static string[] Sidecars(string database)
    {
        string[] suffixes = ["-wal", "-shm", "-journal"];
        return suffixes.Where(suffix => File.Exists(database + suffix)).ToArray();
    }

    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 81920, FileOptions.Asynchronous);
        await output.WriteAsync(bytes, token);
        await output.FlushAsync(token);
        output.Flush(flushToDisk: true);
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }

    private static string Required(string variable)
        => Environment.GetEnvironmentVariable(variable)
            ?? throw new InvalidOperationException("test.explicit_owned_helper_environment_required");

    private static void DisposeAll(IEnumerable<IDisposable?> resources,
        ICollection<Exception> failures)
    {
        foreach (IDisposable? resource in resources)
        {
            if (resource is null) continue;
            try { resource.Dispose(); }
            catch (Exception failure) { failures.Add(failure); }
        }
    }

    /// <summary>
    /// Read-only verification of the signed owned scope. It never constructs a
    /// coordinator/session and never opens spaces-registry.lock.
    /// </summary>
    private sealed class ReadOnlyOwnedScope : IDisposable
    {
        private readonly OwnedValidationReadOnlyScope _nativeScope;
        private readonly IRootIdentityHandle _dataRoot;
        private readonly RootIdentity _dataRootIdentity;
        private readonly FileStream _registryPin;
        private readonly RootIdentity _registryIdentity;
        private readonly byte[] _registryBytes;
        private readonly FileStream? _descriptorPin;
        private readonly RootIdentity? _descriptorIdentity;
        private readonly byte[]? _descriptorBytes;
        private readonly FileStream? _readyArtifactPin;
        private readonly RootIdentity? _readyArtifactIdentity;
        private readonly byte[]? _readyArtifactBytes;

        private ReadOnlyOwnedScope(OwnedValidationReadOnlyScope nativeScope, string dataRoot,
            string databasePath, string registryRawSha256, IRootIdentityHandle dataRootHandle,
            RootIdentity dataRootIdentity,
            FileStream registryPin, RootIdentity registryIdentity, byte[] registryBytes,
            FileStream? descriptorPin, RootIdentity? descriptorIdentity, byte[]? descriptorBytes,
            FileStream? readyArtifactPin, RootIdentity? readyArtifactIdentity, byte[]? readyArtifactBytes)
        {
            _nativeScope = nativeScope;
            DataRoot = dataRoot;
            DatabasePath = databasePath;
            RegistryRawSha256 = registryRawSha256;
            _dataRoot = dataRootHandle;
            _dataRootIdentity = dataRootIdentity;
            _registryPin = registryPin;
            _registryIdentity = registryIdentity;
            _registryBytes = registryBytes;
            _descriptorPin = descriptorPin;
            _descriptorIdentity = descriptorIdentity;
            _descriptorBytes = descriptorBytes;
            _readyArtifactPin = readyArtifactPin;
            _readyArtifactIdentity = readyArtifactIdentity;
            _readyArtifactBytes = readyArtifactBytes;
        }

        public OwnedValidationMarker Marker => _nativeScope.Marker;
        public Guid ScopeId => _nativeScope.ScopeId;
        public string NamespaceName => _nativeScope.Marker.NamespaceName;
        public string VerifiedSandboxRoot => _nativeScope.SandboxRoot.CanonicalPath;
        public string DataRoot { get; }
        public string DatabasePath { get; }
        public string RegistryPath => _nativeScope.RegistryPath;
        public string RegistryRawSha256 { get; }
        public RootIdentity RegistryFileIdentity => _registryIdentity;
        public string? DescriptorRawSha256 => _descriptorBytes is null
            ? null : SpaceDescriptorCodec.ComputeRawSha256(_descriptorBytes);
        public RootIdentity? DescriptorFileIdentity => _descriptorIdentity;
        public string? ReadyArtifactRawSha256 => _readyArtifactBytes is null
            ? null : Convert.ToHexString(SHA256.HashData(_readyArtifactBytes));
        public RootIdentity? ReadyArtifactFileIdentity => _readyArtifactIdentity;
        public IRootIdentityProbe IdentityProbe => _nativeScope.IdentityProbe;

        public static ReadOnlyOwnedScope Create(string encodedMarker, string tokenSecret,
            string stage, CancellationToken token)
        {
            OwnedValidationReadOnlyScope? nativeScope = null;
            IRootIdentityHandle? dataRootHandle = null;
            FileStream? registryPin = null, descriptorPin = null, readyArtifactPin = null;
            ReadOnlyOwnedScope? result = null;
            try
            {
                nativeScope = OwnedValidationSpaceServicesFactory.VerifyKnownReadOnlyScope(
                    encodedMarker, tokenSecret, token);
                OwnedValidationMarker marker = nativeScope.Marker;
                VerifyStage(nativeScope.IdentityProbe, marker, stage);

                ReadyEvidence ready = ReadReady(Path.Combine(stage, ReadyReceiptFileName));
                Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(stage),
                    Path.TrimEndingDirectorySeparator(ready.Stage)));
                Assert.Equal(marker.ScopeId.ToString("D"), ready.ScopeId);
                dataRootHandle = nativeScope.IdentityResolver.Resolve(ready.DataRoot);
                Assert.True(dataRootHandle!.Snapshot.AncestryVerified);
                Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(ready.DataRoot),
                    Path.TrimEndingDirectorySeparator(dataRootHandle!.Snapshot.CanonicalPath)));
                Assert.Equal(ready.DataRootVolumeSerialNumber,
                    dataRootHandle!.Snapshot.Identity.VolumeSerialNumber);
                Assert.Equal(ready.DataRootFileId, dataRootHandle!.Snapshot.Identity.FileId);

                registryPin = OpenPinned(nativeScope.RegistryPath, out RootIdentity registryIdentity);
                byte[] registryBytes = ReadPinned(registryPin, SpaceRegistryCodec.MaximumByteLength);
                SpaceRegistryDocument registry = DeserializeRegistry(registryBytes);
                Assert.Equal(marker.Sid, registry.UserScope);
                Assert.Empty(registry.WriterSessions);

                RootIdentity? descriptorIdentity = null;
                byte[]? descriptorBytes = null;
                RootIdentity? readyArtifactIdentity = null;
                byte[]? readyArtifactBytes = null;
                if (marker.Mode == OwnedValidationLaunchMode.Managed)
                {
                    SpaceId spaceId = marker.ManagedSpaceId!.Value;
                    SpaceRootRegistration owner = Assert.Single(
                        registry.Ownerships, item => item.SpaceId == spaceId);
                    Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                        ready.DataRoot, owner.CanonicalPath));
                    Assert.Equal(dataRootHandle!.Snapshot.Identity, owner.Identity);
                    string descriptorPath = Path.Combine(ready.DataRoot,
                        SpaceDescriptorContract.RelativeFileName);
                    descriptorPin = OpenPinned(descriptorPath, out RootIdentity descriptorId);
                    descriptorIdentity = descriptorId;
                    descriptorBytes = ReadPinned(descriptorPin!,
                        SpaceDescriptorContract.MaximumByteLength);
                    string descriptorSha = SpaceDescriptorCodec.ComputeRawSha256(descriptorBytes);
                    Assert.Equal(owner.DescriptorSha256, descriptorSha);
                    SpaceDescriptor descriptor = SpaceDescriptorCodec.Deserialize(descriptorBytes);
                    Assert.Equal(spaceId, descriptor.SpaceId);
                    var readyContext = new SpaceContext(descriptor, dataRootHandle.Snapshot, descriptorSha);
                    SpaceCreationIntent.RequireReady(readyContext);
                    string readyArtifactPath = Path.Combine(ready.DataRoot,
                        SpaceCreationIntent.FileName);
                    readyArtifactPin = OpenPinned(readyArtifactPath,
                        out RootIdentity readyArtifactId);
                    readyArtifactIdentity = readyArtifactId;
                    readyArtifactBytes = ReadPinned(readyArtifactPin!, 4096);
                }
                else
                {
                    string expectedLegacyRoot = Path.Combine(
                        nativeScope.SandboxRoot.CanonicalPath, "legacy");
                    Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                        Path.TrimEndingDirectorySeparator(expectedLegacyRoot),
                        Path.TrimEndingDirectorySeparator(ready.DataRoot)));
                }
                string expectedDatabase = marker.Mode == OwnedValidationLaunchMode.Managed
                    ? Path.Combine(ready.DataRoot, SpaceDescriptorContract.DatabaseRelativePath
                        .Replace('/', Path.DirectorySeparatorChar))
                    : Path.Combine(ready.DataRoot, "media-desktop.db");
                Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                    expectedDatabase, ready.DatabasePath));
                string databaseParent = Path.GetDirectoryName(ready.DatabasePath)
                    ?? throw new InvalidDataException("test.database_parent_required");
                using (RootIdentityProbeResult dbParent = nativeScope.IdentityProbe.Probe(databaseParent))
                {
                    Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, dbParent.State);
                    Assert.NotNull(dbParent.Handle);
                    if (StringComparer.OrdinalIgnoreCase.Equals(
                            Path.TrimEndingDirectorySeparator(databaseParent),
                            Path.TrimEndingDirectorySeparator(ready.DataRoot)))
                        Assert.Equal(dataRootHandle.Snapshot.Identity,
                            dbParent.Handle!.Snapshot.Identity);
                    else
                        Assert.Contains(dataRootHandle.Snapshot.Identity,
                            dbParent.Handle!.Snapshot.AncestorIdentities);
                }

                string registryRawSha256 = SpaceDescriptorCodec.ComputeRawSha256(registryBytes);
                result = new ReadOnlyOwnedScope(nativeScope, ready.DataRoot, ready.DatabasePath,
                    registryRawSha256, dataRootHandle!, dataRootHandle!.Snapshot.Identity, registryPin!,
                    registryIdentity, registryBytes, descriptorPin, descriptorIdentity,
                    descriptorBytes, readyArtifactPin, readyArtifactIdentity, readyArtifactBytes);
                nativeScope = null;
                dataRootHandle = null;
                registryPin = null;
                descriptorPin = null;
                readyArtifactPin = null;
                return result;
            }
            catch (Exception primary)
            {
                var cleanup = new List<Exception>();
                if (result is not null)
                    DisposeAll([result], cleanup);
                else
                    DisposeAll([readyArtifactPin, descriptorPin, registryPin, dataRootHandle, nativeScope],
                        cleanup);
                if (cleanup.Count != 0)
                    throw new AggregateException("test.readonly_scope_creation_failed",
                        [primary, .. cleanup]);
                throw;
            }
        }

        public void RequireStable()
        {
            Assert.Equal(_registryIdentity,
                Win32RootIdentityResolver.ReadExactRegularFileIdentity(_registryPin, RegistryPath));
            Assert.Equal(_registryBytes, ReadPinned(_registryPin, SpaceRegistryCodec.MaximumByteLength));
            RequirePinnedPathUnchanged(RegistryPath, _registryIdentity, _registryBytes,
                SpaceRegistryCodec.MaximumByteLength);
            using RootIdentityProbeResult currentRoot = _nativeScope.IdentityProbe.Probe(DataRoot);
            Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, currentRoot.State);
            Assert.NotNull(currentRoot.Handle);
            Assert.Equal(_dataRootIdentity, currentRoot.Handle!.Snapshot.Identity);
            Assert.Equal(_dataRootIdentity, _dataRoot.Snapshot.Identity);
            if (_descriptorPin is not null)
            {
                string descriptorPath = Path.Combine(DataRoot, SpaceDescriptorContract.RelativeFileName);
                Assert.Equal(_descriptorIdentity,
                    Win32RootIdentityResolver.ReadExactRegularFileIdentity(
                        _descriptorPin, descriptorPath));
                Assert.Equal(_descriptorBytes, ReadPinned(_descriptorPin,
                    SpaceDescriptorContract.MaximumByteLength));
                RequirePinnedPathUnchanged(descriptorPath, _descriptorIdentity!,
                    _descriptorBytes!, SpaceDescriptorContract.MaximumByteLength);
            }
            if (_readyArtifactPin is not null)
            {
                string readyArtifactPath = Path.Combine(DataRoot, SpaceCreationIntent.FileName);
                Assert.Equal(_readyArtifactIdentity,
                    Win32RootIdentityResolver.ReadExactRegularFileIdentity(
                        _readyArtifactPin, readyArtifactPath));
                Assert.Equal(_readyArtifactBytes, ReadPinned(_readyArtifactPin, 4096));
                RequirePinnedPathUnchanged(readyArtifactPath, _readyArtifactIdentity!,
                    _readyArtifactBytes!, 4096);
            }
        }

        public void Dispose()
        {
            var failures = new List<Exception>();
            DisposeAll([_readyArtifactPin, _descriptorPin, _registryPin, _dataRoot, _nativeScope],
                failures);
            if (failures.Count != 0)
                throw new AggregateException("test.readonly_scope_cleanup_failed", failures);
        }
    }

    private sealed class FixedContexts : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext> _options;
        public FixedContexts(string database, bool create = false)
            => _options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(
                new SqliteConnectionStringBuilder
                {
                    DataSource = database,
                    Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
                    Pooling = false
                }.ToString()).Options;
        public MediaDesktopDbContext CreateDbContext() => new(_options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class FixedReadOnlyContexts : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext> _options;
        public FixedReadOnlyContexts(string database)
            => _options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(
                new SqliteConnectionStringBuilder
                {
                    DataSource = database,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Private,
                    Pooling = false
                }.ToString()).Options;
        public MediaDesktopDbContext CreateDbContext() => new(_options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed record RoleObservation(string Role, string Path, RootIdentityObservation Identity);
    private sealed record RootIdentityObservation(
        [property: JsonPropertyName("volumeSerialNumber")] ulong VolumeSerialNumber,
        [property: JsonPropertyName("fileId")] string FileId);
    private sealed record LifecycleStep(LibraryLifecycleState From, LibraryLifecycleAction Action,
        LibraryLifecycleState To, long Version);
    private sealed record PriorCheckpoint(Guid AssetId, string RelativePath,
        string NormalizedRelativePath, string AssetPath, string ContentSha256,
        long MetadataVersion, Guid TagId, string TagName,
        string[] MetadataEvidence, bool MetadataOnlyVerified);
    private sealed record ReadyEvidence(string Stage, string ScopeId, string DataRoot,
        string DatabasePath, string SampleFileName, long SampleLength, string SampleSha256,
        ulong DataRootVolumeSerialNumber, string DataRootFileId);
}
