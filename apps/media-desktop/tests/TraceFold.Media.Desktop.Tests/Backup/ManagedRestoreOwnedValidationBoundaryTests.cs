using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Backup;

public sealed class ManagedRestoreOwnedValidationBoundaryTests
{
    private readonly ITestOutputHelper _output;

    public ManagedRestoreOwnedValidationBoundaryTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Managed_restore_rejects_backup_outside_live_owned_validation_sandbox_and_accepts_same_sandbox_backup()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string workspace = FindWorkspace();
        string nonce = Guid.NewGuid().ToString("N");
        string sandboxRoot = Path.Combine(
            workspace, ".cache", "tmp", "tracefold-owned-legacy-betacore-" + nonce);
        string outsideRoot = Path.Combine(
            workspace, ".cache", "tmp", "tf-user-restore-outside-" + nonce);
        string spaces = Path.Combine(sandboxRoot, "spaces");
        string namespaceRoot = Path.Combine(sandboxRoot, "ownedlegacy" + nonce[..24]);
        Directory.CreateDirectory(spaces);
        Directory.CreateDirectory(outsideRoot);
        Exception? failure = null;
        try
        {
            var resolver = new Win32RootIdentityResolver();
            IRootIdentityHandle sandboxHandle = resolver.Resolve(sandboxRoot);
            using var guard = new OwnedValidationRootGuard(resolver, sandboxHandle);
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string sid = identity.User?.Value
                ?? throw new InvalidOperationException("The test Windows identity has no user SID.");
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(namespaceRoot, sid),
                guard,
                Guid.NewGuid());
            var creation = new ManagedSpaceCreationService(coordinator, guard);
            ManagedSpaceCreationResult created = await creation.CreateAsync(
                new ManagedSpaceCreationRequest(
                    "S1 launch history pair",
                    spaces,
                    "space-a",
                    ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                token);
            Assert.True(created.Ready);
            Assert.True(created.Context.DataRoot.AncestryVerified);
            SpaceContext liveContext = await coordinator.ResolveRegisteredReadyAsync(
                created.SpaceId,
                token);
            string targetParent = Path.Combine(sandboxRoot, "beta-restore-target");
            string targetFinal = Path.Combine(targetParent, "Beta-Restored");
            Directory.CreateDirectory(targetParent);
            string stagingHint = Path.Combine(
                Path.GetDirectoryName(liveContext.DataRoot.CanonicalPath)!,
                Path.GetFileName(liveContext.DataRoot.CanonicalPath) + ".RestoreStaging");
            var sourceContext = UserDataProtectionSourceContext.ForManagedSpace(
                liveContext,
                "tracefold-restore-boundary-test",
                stagingHint);
            string sourceDatabaseSha = HashFile(created.Paths.DatabasePath);
            string outsideBackupDirectory = CreateBackupFixture(
                outsideRoot,
                liveContext,
                created.Paths.DatabasePath,
                out string outsideManifestPath);
            string outsideManifestSha = HashFile(outsideManifestPath);
            string sameSandboxBackupDirectory = CreateBackupFixture(
                Path.Combine(sandboxRoot, "restore-fixture"),
                liveContext,
                created.Paths.DatabasePath,
                out string sameSandboxManifestPath);
            string sameSandboxManifestSha = HashFile(sameSandboxManifestPath);

            await using IRootClaimLease lease = await coordinator.AcquireAsync(
                new RootClaimRequest(
                    liveContext,
                    RootClaimOperation.OpenExistingSpace,
                    RootWriterBoundary.CooperatingManagedWritersOnly,
                    []),
                token);
            IManagedSpaceOperations operations =
                Assert.IsAssignableFrom<IManagedSpaceOperations>(lease);
            var backupService = new SqliteUserDataBackupService(rootIdentityProbe: guard);
            using var service = new UserDataProtectionService(
                backupService,
                new EmptyOriginalCandidateStore(),
                new UserDataRestoreStager(backupService, rootIdentityProbe: guard),
                new UserDataRestoreNewSpacePreparer(coordinator, rootIdentityProbe: guard),
                new FixedContext(sourceContext),
                new ManagedUserDataProtectionRestoreOperationFactory(operations),
                new ManagedUserDataProtectionBackupOperationFactory(operations, guard));
            UserDataProtectionRestoreException outsideFailure =
                await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                    service.PrepareRestoreToNewSpaceAsync(
                        new UserDataProtectionRestorePreviewRequest(
                            outsideManifestPath,
                            targetParent,
                            "Beta-Restored",
                            "Beta Restore Review",
                            UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace),
                        token));
            Assert.Equal("restore.physical_identity_unknown", outsideFailure.Failure.Code);
            Assert.Equal("stage", outsideFailure.Failure.Phase);
            Assert.Null(outsideFailure.Failure.RegistrationState);
            Assert.Null(outsideFailure.Failure.SpaceId);
            Assert.Empty(outsideFailure.Failure.KnownOwnedPaths);
            Assert.Contains(
                "space.owned_validation_outside_sandbox",
                string.Join(" | ", ExceptionMessages(outsideFailure)));
            Assert.False(Directory.Exists(targetFinal));
            Assert.Single(ReadRegistry(namespaceRoot).Ownerships);
            Assert.Single(ReadRegistry(namespaceRoot).WriterSessions);
            Assert.Equal(outsideManifestSha, HashFile(outsideManifestPath));
            _output.WriteLine(
                $"outside: code={outsideFailure.Failure.Code}; phase={outsideFailure.Failure.Phase}; "
                + $"registration={outsideFailure.Failure.RegistrationState ?? "null"}; "
                + $"spaceId={outsideFailure.Failure.SpaceId?.ToString() ?? "null"}; "
                + $"knownOwnedPaths={outsideFailure.Failure.KnownOwnedPaths.Count}");

            UserDataProtectionRestoreReview review =
                await service.PrepareRestoreToNewSpaceAsync(
                    new UserDataProtectionRestorePreviewRequest(
                        sameSandboxManifestPath,
                        targetParent,
                        "Beta-Restored",
                        "Beta Restore Review",
                        UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace),
                    token);
            Assert.Equal(22, review.Preview.Manifest.Originals.Length);
            Assert.Equal(0, review.OriginalIssueCount);
            Assert.Equal(UserDataBackupCompleteness.CompleteWithOriginals, review.OriginalCompleteness);
            Assert.Equal(UserDataRestoreStageState.PreviewReady, review.Preview.State);
            Assert.True(Directory.Exists(review.Stage.StagingDirectory));
            Assert.EndsWith(
                Path.DirectorySeparatorChar + "contents",
                review.Stage.StagingDirectory,
                StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(targetFinal));
            SpaceRegistryDocument duringReview = ReadRegistry(namespaceRoot);
            WriterSessionRegistration activeWriter = Assert.Single(duringReview.WriterSessions);
            Assert.Equal(lease.Reference.ClaimId, activeWriter.Reference.LeaseId);
            Assert.Single(duringReview.Ownerships);
            Assert.Contains(
                activeWriter.Roots,
                root => root.Purpose == WriterRootPurpose.ManagedRestoreStaging
                    && StringComparer.OrdinalIgnoreCase.Equals(
                        root.AnchorPath,
                        Path.GetDirectoryName(review.Stage.StagingDirectory)));
            _output.WriteLine(
                $"inside: originals={review.Preview.Manifest.Originals.Length}; "
                + $"issues={review.OriginalIssueCount}; completeness={review.OriginalCompleteness}; "
                + $"stageState={review.Preview.State}; lease={activeWriter.Reference.LeaseId:D}; "
                + $"writerSessions={duringReview.WriterSessions.Count}; ownerships={duringReview.Ownerships.Count}");

            UserDataProtectionRestoreCleanupFailure? cleanup =
                await service.CancelRestoreToNewSpaceAsync(review, token);
            Assert.Null(cleanup);
            Assert.False(Directory.Exists(review.Stage.StagingDirectory));
            Assert.True(Directory.Exists(Path.GetDirectoryName(review.Stage.StagingDirectory)!));
            Assert.False(Directory.Exists(targetFinal));
            Assert.Equal(sourceDatabaseSha, HashFile(created.Paths.DatabasePath));
            Assert.Equal(sameSandboxManifestSha, HashFile(sameSandboxManifestPath));
            Assert.True(Directory.Exists(sameSandboxBackupDirectory));
            Assert.True(Directory.Exists(outsideBackupDirectory));
            Assert.Single(ReadRegistry(namespaceRoot).Ownerships);
            Assert.Single(ReadRegistry(namespaceRoot).WriterSessions);
            _output.WriteLine(
                $"cancel: cleanupFailure={(cleanup is null ? "null" : cleanup.Code)}; "
                + "stagingRemoved=true; targetAbsent=true; sourceShaUnchanged=true; "
                + "backupShaUnchanged=true");
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            if (failure is null)
            {
                TryDeleteDirectory(outsideRoot);
                TryDeleteDirectory(sandboxRoot);
            }
        }
    }
    private static string CreateBackupFixture(
        string parentDirectory,
        SpaceContext liveContext,
        string liveDatabasePath,
        out string manifestPath)
    {
        string backupDirectory = Path.Combine(parentDirectory, "RESTORE-BACKUP-A");
        string databaseDirectory = Path.Combine(backupDirectory, "database");
        string originalsDirectory = Path.Combine(backupDirectory, "originals", "library");
        Directory.CreateDirectory(databaseDirectory);
        Directory.CreateDirectory(originalsDirectory);
        string backupDatabase = Path.Combine(databaseDirectory, "media-desktop.db");
        File.Copy(liveDatabasePath, backupDatabase, overwrite: false);
        (string[] tableNames, string[] migrations) = ReadCatalog(backupDatabase);
        byte[] originalBytes =
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x54, 0x46, 0x52, 0x53, 0x54, 0x0D, 0x0A, 0x1A];
        string originalSha = Convert.ToHexString(SHA256.HashData(originalBytes));
        var originals = new List<UserDataBackupOriginalMember>();
        for (int index = 1; index <= 22; index++)
        {
            string filename = $"Beta-Restore-{index:D2}.png";
            File.WriteAllBytes(Path.Combine(originalsDirectory, filename), originalBytes);
            originals.Add(new UserDataBackupOriginalMember(
                UserDataBackupOriginalRootKey.Library,
                filename,
                "beta-v1",
                originalBytes.LongLength,
                originalSha));
        }

        string liveRoot = liveContext.DataRoot.CanonicalPath;
        string backupDatabaseSha = HashFile(backupDatabase);
        var manifest = new UserDataBackupManifest(
            UserDataBackupSchema.Name,
            UserDataBackupSchema.Version,
            Guid.NewGuid(),
            UserDataBackupCompleteness.CompleteWithOriginals,
            OriginalsIncluded: true,
            DateTimeOffset.UtcNow,
            "beta-core-restore-boundary-test",
            "tracefold-restore-boundary-test",
            "legacy-unassigned",
            SourceSpaceId: null,
            new UserDataBackupDatabaseManifest(
                "database/media-desktop.db",
                new FileInfo(backupDatabase).Length,
                backupDatabaseSha,
                tableNames,
                migrations),
            [
                new UserDataBackupRootMapping("data", liveRoot, UserDataBackupRootState.Available, false),
                new UserDataBackupRootMapping(
                    "inbox",
                    Path.Combine(liveRoot, "inbox"),
                    UserDataBackupRootState.Available,
                    false),
                new UserDataBackupRootMapping(
                    "library",
                    Path.Combine(liveRoot, "library"),
                    UserDataBackupRootState.Available,
                    true),
                new UserDataBackupRootMapping(
                    "work",
                    Path.Combine(liveRoot, "work"),
                    UserDataBackupRootState.Available,
                    false)
            ],
            originals.ToArray(),
            ["logs", "rebuildable-caches", "temporary-processing-files", "ui-automation-evidence", "credentials-and-secrets"],
            [new UserDataBackupTaskStateSummary("cleanup", "recorded", 0)],
            new UserDataBackupCheckResult("integrity_check", true, "ok"),
            new UserDataBackupCheckResult("foreign_key_check", true, "ok"),
            UiPreferences: new UserDataBackupUiPreferencesManifest(
                UserDataBackupUiPreferencesStoredPath.RelativePath,
                UserDataBackupUiPreferencesState.Missing,
                UserDataBackupUiPreferencesValidity.Defaults,
                ByteLength: null,
                Sha256: null,
                ErrorCode: "ui_preferences.missing"),
            OriginalIssues: [],
            DurableMembers: []);
        manifestPath = Path.Combine(backupDirectory, "manifest.json");
        File.WriteAllBytes(manifestPath, UserDataBackupManifestJson.Serialize(manifest));
        File.WriteAllText(
            Path.Combine(backupDirectory, "manifest.sha256"),
            HashFile(manifestPath) + "\n");
        return backupDirectory;
    }
    private static (string[] TableNames, string[] Migrations) ReadCatalog(string databasePath)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        connection.Open();
        var tables = new List<string>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT name
                FROM sqlite_master
                WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
                ORDER BY name COLLATE NOCASE
                """;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read()) tables.Add(reader.GetString(0));
        }
        var migrations = new List<string>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT MigrationId
                FROM "__EFMigrationsHistory"
                ORDER BY MigrationId COLLATE NOCASE
                """;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read()) migrations.Add(reader.GetString(0));
        }
        return (tables.ToArray(), migrations.ToArray());
    }

    private static SpaceRegistryDocument ReadRegistry(string namespaceRoot) =>
        SpaceRegistryCodec.Deserialize(
            File.ReadAllBytes(Path.Combine(namespaceRoot, "spaces-registry.json")));

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static IEnumerable<string> ExceptionMessages(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            yield return current.GetType().FullName + ": " + current.Message;
    }

    private static string FindWorkspace()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
                || File.Exists(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;
        }
        throw new InvalidOperationException("tracefold.restore_test_workspace_required");
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class FixedContext(UserDataProtectionSourceContext source) : IUserDataProtectionContextAccessor
    {
        public UserDataProtectionSourceContext GetRequiredContext() => source;
    }

    private sealed class EmptyOriginalCandidateStore : IUserDataBackupOriginalCandidateStore
    {
        public Task<UserDataBackupOriginalCandidatePage> SearchAsync(
            UserDataBackupOriginalCandidateRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new UserDataBackupOriginalCandidatePage([], 0, null));

        public Task<UserDataBackupOriginalSelectionResolution> ResolveAsync(
            IReadOnlyList<Guid> assetIds,
            CancellationToken cancellationToken) =>
            Task.FromResult(new UserDataBackupOriginalSelectionResolution([], []));
    }
}
