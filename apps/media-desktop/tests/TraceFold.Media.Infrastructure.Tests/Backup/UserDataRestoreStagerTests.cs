using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class UserDataRestoreStagerTests
{
    [Fact]
    public async Task Stage_migrates_and_verifies_an_isolated_database_copy()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var backupService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await backupService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "restore-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var stager = new UserDataRestoreStager(backupService);

        UserDataRestorePreview preview = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "staged-restore"),
            TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreStageState.PreviewReady, preview.State);
        Assert.False(preview.RequiresSanitization);
        Assert.True(preview.ApplyBlocked);
        Assert.False(preview.RequiresReconfirmation);
        Assert.Equal(
            UserDataRestoreSanitizationState.Sanitized,
            preview.SanitizationState);
        Assert.Equal(
            Path.Combine(preview.StagingDirectory, "restore"),
            preview.ManagedSpaceRoot);
        Assert.True(Directory.Exists(preview.StagingDirectory));
        Assert.True(File.Exists(preview.StagedManifestPath));
        Assert.True(File.Exists(preview.StagedManifestChecksumPath));
        Assert.True(File.Exists(preview.StagedDatabasePath));
        Assert.NotEqual(
            backup.Manifest.Database.Sha256,
            preview.StagedDatabaseSha256);
        Assert.True(await TableExistsAsync(
            preview.StagedDatabasePath,
            "__EFMigrationsHistory",
            TestContext.Current.CancellationToken));
        Assert.Contains(
            preview.Checks,
            check => check.Name == "restore_database_copy"
                && check.Passed);
        Assert.False(File.Exists($"{preview.StagedDatabasePath}-wal"));
        Assert.False(File.Exists($"{preview.StagedDatabasePath}-shm"));
        Assert.False(File.Exists($"{preview.StagedDatabasePath}-journal"));
        Assert.True(File.Exists(sourceDatabase));
        Assert.False(UserDataBackupOwnedPathPolicy.IsWithin(
            sourceRoot,
            preview.StagingDirectory));

        UserDataBackupException secondAttempt =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "STAGED-RESTORE"),
                    TestContext.Current.CancellationToken));
        Assert.Equal("restore.staging_exists", secondAttempt.Code);
        Assert.False(File.Exists(Path.Combine(
            preview.StagingDirectory,
            "failure.json")));
    }

    [Fact]
    public async Task Stage_allows_an_explicitly_not_configured_root()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "not-configured-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var service = new RewriteInspectionService(
            realService,
            inspection => inspection with
            {
                Manifest = inspection.Manifest with
                {
                    RootMappings =
                    [
                        new UserDataBackupRootMapping(
                            "optional",
                            NormalizedPath: null,
                            State: UserDataBackupRootState.NotConfigured,
                            OriginalsIncluded: false)
                    ]
                }
            });
        var stager = new UserDataRestoreStager(service);

        UserDataRestorePreview preview = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "not-configured-stage"),
            TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreStageState.PreviewReady, preview.State);
        Assert.True(Directory.Exists(preview.StagingDirectory));
    }

    [Fact]
    public async Task Stage_restores_space_descriptor_to_its_explicit_relative_path()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string databaseDirectory = Path.Combine(
            sourceRoot,
            SpaceDescriptorContract.DatabaseDirectory);
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(databaseDirectory);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(
            databaseDirectory,
            "space.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);
        SpaceId spaceId = new(Guid.NewGuid());
        byte[] descriptorBytes = SpaceDescriptorCodec.Serialize(
            new SpaceDescriptor(spaceId, "Restore test"));
        await File.WriteAllBytesAsync(
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.RelativeFileName),
            descriptorBytes,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "assigned-restore-source",
                UserDataBackupSourceSpaceState.Assigned,
                SourceSpaceId: spaceId.ToString(),
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var stager = new UserDataRestoreStager(service);

        UserDataRestorePreview preview = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "assigned-restore-stage"),
            TestContext.Current.CancellationToken);

        UserDataRestoreDurableMember member = Assert.Single(
            preview.DurableMembers,
            durable => durable.Role
                == UserDataBackupDurableRole.SpaceDescriptor);
        Assert.Equal(
            SpaceDescriptorContract.RelativeFileName,
            member.RestoreRelativePath);
        Assert.Equal(
            Path.Combine(
                preview.StagingDirectory,
                "restore",
                SpaceDescriptorContract.RelativeFileName),
            member.StagedPath);
        Assert.Equal(
            descriptorBytes,
            await File.ReadAllBytesAsync(
                member.StagedPath,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Stage_rejects_a_legacy_null_unknown_root_without_creating_staging()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "legacy-null-unknown-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var service = new RewriteInspectionService(
            realService,
            inspection => inspection with
            {
                Manifest = inspection.Manifest with
                {
                    RootMappings =
                    [
                        new UserDataBackupRootMapping(
                            "legacy-unknown",
                            NormalizedPath: null,
                            State: UserDataBackupRootState.Unknown,
                            OriginalsIncluded: false)
                    ]
                }
            });
        var stager = new UserDataRestoreStager(service);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "legacy-null-unknown-stage"),
                    TestContext.Current.CancellationToken));

        Assert.Equal("restore.physical_identity_unknown", exception.Code);
        string stagingDirectory = Path.Combine(
            restoreParent,
            "legacy-null-unknown-stage");
        Assert.False(Directory.Exists(stagingDirectory));
        Assert.False(File.Exists(Path.Combine(
            stagingDirectory,
            "failure.json")));
    }

    [Fact]
    public async Task Stage_accepts_v2_known_empty_roots_with_database_evidence()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateMigratedSourceDatabaseAsync(
            sourceDatabase,
            inbox: string.Empty,
            library: string.Empty,
            work: string.Empty);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "legacy-known-empty-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        await RewriteAsLegacyVersion2Async(
            backup,
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            backup.ManifestPath,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            UserDataBackupSchema.LegacyVersion,
            inspected.Manifest.SchemaVersion);
        var stager = new UserDataRestoreStager(service);

        UserDataRestorePreview preview = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "legacy-known-empty-stage"),
            TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreStageState.PreviewReady, preview.State);
        Assert.True(Directory.Exists(preview.StagingDirectory));
    }

    [Fact]
    public async Task Stage_rejects_v2_null_roots_without_empty_database_evidence()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateMigratedSourceDatabaseAsync(
            sourceDatabase,
            inbox: Path.Combine(root.Path, "configured-inbox"),
            library: Path.Combine(root.Path, "configured-library"),
            work: Path.Combine(root.Path, "configured-work"));

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "legacy-unproven-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        await RewriteAsLegacyVersion2Async(
            backup,
            TestContext.Current.CancellationToken);
        _ = await service.InspectAsync(
            backup.ManifestPath,
            TestContext.Current.CancellationToken);
        var stager = new UserDataRestoreStager(service);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "legacy-unproven-stage"),
                    TestContext.Current.CancellationToken));

        Assert.Equal("restore.physical_identity_unknown", exception.Code);
        string stagingDirectory = Path.Combine(
            restoreParent,
            "legacy-unproven-stage");
        Assert.False(Directory.Exists(stagingDirectory));
        Assert.False(File.Exists(Path.Combine(
            stagingDirectory,
            "failure.json")));
    }

    [Fact]
    public async Task Stage_uses_the_nearest_existing_ancestor_for_a_missing_source_root()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "missing-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        Directory.Delete(sourceRoot, recursive: true);
        _ = await service.InspectAsync(
            backup.ManifestPath,
            TestContext.Current.CancellationToken);
        var stager = new UserDataRestoreStager(service);

        UserDataRestorePreview preview = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "missing-source-stage"),
            TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreStageState.PreviewReady, preview.State);
        Assert.False(Directory.Exists(sourceRoot));
        Assert.True(Directory.Exists(preview.StagingDirectory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stage_rejects_a_missing_root_overlapping_the_staging_leaf(
        bool nestedRoot)
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                nestedRoot ? "nested-root-source" : "equal-root-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        const string stagingName = "reserved-stage";
        string missingRoot = Path.Combine(restoreParent, stagingName);
        if (nestedRoot)
        {
            missingRoot = Path.Combine(missingRoot, "live-root");
        }

        var service = new RewriteInspectionService(
            realService,
            inspection => inspection with
            {
                Manifest = inspection.Manifest with
                {
                    RootMappings =
                    [
                        new UserDataBackupRootMapping(
                            "data",
                            missingRoot,
                            UserDataBackupRootState.Missing,
                            OriginalsIncluded: false)
                    ]
                }
            });
        var stager = new UserDataRestoreStager(service);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        stagingName),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "restore.staging_physically_inside_live_or_backup",
            exception.Code);
        string stagingDirectory = Path.Combine(restoreParent, stagingName);
        Assert.False(Directory.Exists(stagingDirectory));
        Assert.False(File.Exists(Path.Combine(
            stagingDirectory,
            "failure.json")));
    }

    [Fact]
    public async Task Stage_rejects_an_unknown_root_without_creating_staging()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "unknown-root-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        string unknownRoot = @"C:\restricted-root";
        var service = new RewriteInspectionService(
            realService,
            inspection => inspection with
            {
                Manifest = inspection.Manifest with
                {
                    RootMappings =
                    [
                        new UserDataBackupRootMapping(
                            "data",
                            unknownRoot,
                            UserDataBackupRootState.Unknown,
                            OriginalsIncluded: false)
                    ]
                }
            });
        var probe = new StubPathIdentityProbe(
            new Dictionary<string, RootIdentitySnapshot>(
                StringComparer.OrdinalIgnoreCase)
            {
                [restoreParent] = Snapshot(
                    Identity('A'),
                    @"\\?\Volume{11111111-1111-4111-8111-111111111111}\restore-parent",
                    Identity('B')),
                [backup.BackupDirectory] = Snapshot(
                    Identity('C'),
                    @"\\?\Volume{11111111-1111-4111-8111-111111111111}\backups",
                    Identity('D'))
            },
            unknownPath: unknownRoot);
        var stager = new UserDataRestoreStager(
            service,
            rootIdentityProbe: probe);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "unknown-root-stage"),
                    TestContext.Current.CancellationToken));

        Assert.Equal("restore.physical_identity_unknown", exception.Code);
        string stagingDirectory = Path.Combine(
            restoreParent,
            "unknown-root-stage");
        Assert.False(Directory.Exists(stagingDirectory));
        Assert.False(File.Exists(Path.Combine(
            stagingDirectory,
            "failure.json")));
    }

    [Fact]
    public async Task Stage_preserves_root_not_found_when_no_ancestor_is_verified()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "root-not-found-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        const string missingVolumeRoot = @"Z:\missing-root";
        var service = new RewriteInspectionService(
            realService,
            inspection => inspection with
            {
                Manifest = inspection.Manifest with
                {
                    RootMappings =
                    [
                        new UserDataBackupRootMapping(
                            "data",
                            missingVolumeRoot,
                            UserDataBackupRootState.Missing,
                            OriginalsIncluded: false)
                    ]
                }
            });
        var probe = new StubPathIdentityProbe(
            new Dictionary<string, RootIdentitySnapshot>(
                StringComparer.OrdinalIgnoreCase)
            {
                [restoreParent] = Snapshot(
                    Identity('A'),
                    @"\\?\Volume{11111111-1111-4111-8111-111111111111}\restore-parent",
                    Identity('B')),
                [backup.BackupDirectory] = Snapshot(
                    Identity('C'),
                    @"\\?\Volume{11111111-1111-4111-8111-111111111111}\backups",
                    Identity('D'))
            },
            defaultState: RootIdentityProbeState.NotFound);
        var stager = new UserDataRestoreStager(
            service,
            rootIdentityProbe: probe);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "root-not-found-stage"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "restore.physical_identity_root_not_found",
            exception.Code);
        Assert.IsType<SpaceClaimException>(exception.InnerException);
        Assert.False(Directory.Exists(Path.Combine(
            restoreParent,
            "root-not-found-stage")));
    }

    [Fact]
    public async Task Concurrent_stage_requests_grant_one_leaf_owner()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var backupService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await backupService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "concurrent-restore-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var stager = new UserDataRestoreStager(backupService);

        (UserDataRestorePreview? Preview, UserDataBackupException? Error)[] results =
            await Task.WhenAll(
                CaptureStageAsync(() => stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "concurrent-restore"),
                    TestContext.Current.CancellationToken)),
                CaptureStageAsync(() => stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "CONCURRENT-RESTORE"),
                    TestContext.Current.CancellationToken)));

        (UserDataRestorePreview? Preview, UserDataBackupException? Error) success =
            Assert.Single(results, result => result.Preview is not null);
        (UserDataRestorePreview? Preview, UserDataBackupException? Error) failure =
            Assert.Single(results, result => result.Error is not null);
        Assert.Equal(
            "restore.staging_exists",
            failure.Error?.Code);
        Assert.True(Directory.Exists(success.Preview!.StagingDirectory));
        Assert.False(File.Exists(Path.Combine(
            success.Preview.StagingDirectory,
            "failure.json")));
        Assert.Single(Directory.GetDirectories(restoreParent));
    }

    [Fact]
    public async Task Stage_failure_preserves_owned_receipt_and_does_not_touch_source_root()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "restore-failure-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var failingService = new DeleteStagedDatabaseAfterInspectService(
            realService);
        var stager = new UserDataRestoreStager(failingService);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "staged-restore-failure"),
                    TestContext.Current.CancellationToken));

        Assert.Equal("restore.source_missing", exception.Code);
        Assert.True(File.Exists(sourceDatabase));
        string stagingDirectory = Path.Combine(
            restoreParent,
            "staged-restore-failure");
        Assert.True(Directory.Exists(stagingDirectory));
        string receiptPath = Path.Combine(
            stagingDirectory,
            "failure.json");
        Assert.True(File.Exists(receiptPath));
        using JsonDocument receipt = JsonDocument.Parse(
            await File.ReadAllBytesAsync(
                receiptPath,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            "failed-before-switch",
            receipt.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "restore.source_missing",
            receipt.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Stage_rejects_a_checksum_changed_after_inspection()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "restore-checksum-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        var tamperingService = new TamperChecksumAfterInspectService(
            realService);
        var stager = new UserDataRestoreStager(tamperingService);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "staged-restore-checksum"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "restore.manifest_checksum_identity",
            exception.Code);
        string stagingDirectory = Path.Combine(
            restoreParent,
            "staged-restore-checksum");
        Assert.True(File.Exists(Path.Combine(
            stagingDirectory,
            "backup",
            "manifest.json")));
        using JsonDocument receipt = JsonDocument.Parse(
            await File.ReadAllBytesAsync(
                Path.Combine(stagingDirectory, "failure.json"),
                TestContext.Current.CancellationToken));
        Assert.Equal(
            "manifest-checksum",
            receipt.RootElement.GetProperty("phase").GetString());
        Assert.Equal(
            "restore.manifest_checksum_identity",
            receipt.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Stage_rejects_a_physically_overlapping_path_alias()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string restoreParent = Path.Combine(root.Path, "short-alias");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);

        var realService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup = await realService.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "restore-alias-source",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        RootIdentity liveIdentity = Identity('A');
        RootIdentity stagingParentIdentity = Identity('B');
        RootIdentity backupIdentity = Identity('C');
        string liveCanonical =
            @"\\?\Volume{11111111-1111-4111-8111-111111111111}\long-live-root";
        string stagingParentCanonical = Path.Combine(
            liveCanonical,
            "LONGLI~1");
        var resolver = new StubPathIdentityResolver(
            new Dictionary<string, RootIdentitySnapshot>(
                StringComparer.OrdinalIgnoreCase)
            {
                [restoreParent] = Snapshot(
                    stagingParentIdentity,
                    stagingParentCanonical,
                    liveIdentity),
                [backup.BackupDirectory] = Snapshot(
                    backupIdentity,
                    @"\\?\Volume{11111111-1111-4111-8111-111111111111}\backups",
                    Identity('D')),
                [@"C:\long-live-root"] = Snapshot(
                    liveIdentity,
                    liveCanonical,
                    Identity('E'))
            });
        var aliasService = new RewriteInspectionService(
            realService,
            inspection => inspection with
            {
                Manifest = inspection.Manifest with
                {
                    RootMappings =
                    [
                        new UserDataBackupRootMapping(
                            "data",
                            @"C:\long-live-root",
                            UserDataBackupRootState.Available,
                            OriginalsIncluded: false)
                    ]
                }
            });
        var stager = new UserDataRestoreStager(
            aliasService,
            rootIdentityProbe: resolver);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                stager.StageAsync(
                    new UserDataRestoreStageRequest(
                        backup.ManifestPath,
                        restoreParent,
                        "alias-stage"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "restore.staging_physically_inside_live_or_backup",
            exception.Code);
        Assert.False(Directory.Exists(Path.Combine(
            restoreParent,
            "alias-stage")));
    }

    private static RootIdentity Identity(char value) =>
        new(1, new string(value, 32));

    private static RootIdentitySnapshot Snapshot(
        RootIdentity identity,
        string canonicalPath,
        params RootIdentity[] ancestors) =>
        new(
            identity,
            canonicalPath,
            ancestors,
            ancestryVerified: true);

    private static async Task CreateEmptyDatabaseAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
    }

    private static async Task CreateMigratedSourceDatabaseAsync(
        string databasePath,
        string inbox,
        string library,
        string work)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);
        await context.Database.MigrateAsync(
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory, UpdatedAtUtc)
            VALUES
                (1, {inbox}, {library}, {work}, {DateTimeOffset.UtcNow})
            """);
    }

    private static async Task RewriteAsLegacyVersion2Async(
        UserDataBackupCreationResult backup,
        CancellationToken cancellationToken)
    {
        UserDataBackupManifest manifest = backup.Manifest with
        {
            SchemaVersion = UserDataBackupSchema.LegacyVersion,
            UiPreferences = null,
            RootMappings = backup.Manifest.RootMappings
                .Select(mapping =>
                    mapping.RootKey is "inbox" or "library" or "work"
                        ? mapping with
                        {
                            NormalizedPath = null,
                            State = UserDataBackupRootState.Unknown
                        }
                        : mapping)
                .ToArray()
        };
        byte[] manifestBytes =
            UserDataBackupManifestJson.Serialize(manifest);
        await File.WriteAllBytesAsync(
            backup.ManifestPath,
            manifestBytes,
            cancellationToken);
        await File.WriteAllTextAsync(
            backup.ManifestChecksumPath,
            $"{Convert.ToHexString(SHA256.HashData(manifestBytes))}\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);
    }

    private static async Task<bool> TableExistsAsync(
        string databasePath,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM sqlite_master
            WHERE type = 'table' AND name = $name
            """;
        command.Parameters.AddWithValue("$name", tableName);
        long count = Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
        return count == 1;
    }

    private static async Task<(
        UserDataRestorePreview? Preview,
        UserDataBackupException? Error)> CaptureStageAsync(
        Func<Task<UserDataRestorePreview>> action)
    {
        try
        {
            return (await action(), null);
        }
        catch (UserDataBackupException exception)
        {
            return (null, exception);
        }
    }

    private sealed class DeleteStagedDatabaseAfterInspectService(
        IUserDataBackupService inner) : IUserDataBackupService
    {
        public Task<UserDataBackupCreationResult> CreateAsync(
            UserDataBackupCreateRequest request,
            CancellationToken cancellationToken) =>
            inner.CreateAsync(request, cancellationToken);

        public async Task<UserDataBackupInspection> InspectAsync(
            string backupManifestPath,
            CancellationToken cancellationToken)
        {
            UserDataBackupInspection inspection =
                await inner.InspectAsync(
                    backupManifestPath,
                    cancellationToken);
            File.Delete(inspection.DatabasePath);
            return inspection;
        }
    }

    private sealed class TamperChecksumAfterInspectService(
        IUserDataBackupService inner) : IUserDataBackupService
    {
        public Task<UserDataBackupCreationResult> CreateAsync(
            UserDataBackupCreateRequest request,
            CancellationToken cancellationToken) =>
            inner.CreateAsync(request, cancellationToken);

        public async Task<UserDataBackupInspection> InspectAsync(
            string backupManifestPath,
            CancellationToken cancellationToken)
        {
            UserDataBackupInspection inspection =
                await inner.InspectAsync(
                    backupManifestPath,
                    cancellationToken);
            await File.WriteAllTextAsync(
                inspection.ManifestChecksumPath,
                new string('0', 64) + "\n",
                cancellationToken);
            return inspection;
        }
    }

    private sealed class RewriteInspectionService(
        IUserDataBackupService inner,
        Func<UserDataBackupInspection, UserDataBackupInspection> rewrite)
        : IUserDataBackupService
    {
        public Task<UserDataBackupCreationResult> CreateAsync(
            UserDataBackupCreateRequest request,
            CancellationToken cancellationToken) =>
            inner.CreateAsync(request, cancellationToken);

        public async Task<UserDataBackupInspection> InspectAsync(
            string backupManifestPath,
            CancellationToken cancellationToken)
        {
            UserDataBackupInspection inspection =
                await inner.InspectAsync(
                    backupManifestPath,
                    cancellationToken);
            return rewrite(inspection);
        }
    }

    private sealed class StubPathIdentityResolver(
        IReadOnlyDictionary<string, RootIdentitySnapshot> snapshots)
        : IRootIdentityProbe
    {
        public RootIdentityProbeResult Probe(string directoryPath)
        {
            if (!snapshots.TryGetValue(
                    directoryPath,
                    out RootIdentitySnapshot? snapshot))
            {
                return new RootIdentityProbeResult(
                    RootIdentityProbeState.Unknown,
                    new SpaceClaimException(
                        "test.unexpected_identity_probe"));
            }

            return new RootIdentityProbeResult(
                new SnapshotHandle(snapshot));
        }

        private sealed class SnapshotHandle(
            RootIdentitySnapshot snapshot) : IRootIdentityHandle
        {
            public RootIdentitySnapshot Snapshot { get; } = snapshot;

            public void Dispose()
            {
            }
        }
    }

    private sealed class StubPathIdentityProbe(
        IReadOnlyDictionary<string, RootIdentitySnapshot> snapshots,
        string? unknownPath = null,
        RootIdentityProbeState defaultState =
            RootIdentityProbeState.Unknown)
        : IRootIdentityProbe
    {
        public RootIdentityProbeResult Probe(string directoryPath)
        {
            if (snapshots.TryGetValue(
                    directoryPath,
                    out RootIdentitySnapshot? snapshot))
            {
                return new RootIdentityProbeResult(
                    new SnapshotHandle(snapshot));
            }

            if (unknownPath is not null
                && StringComparer.OrdinalIgnoreCase.Equals(
                    directoryPath,
                    unknownPath))
            {
                return new RootIdentityProbeResult(
                    RootIdentityProbeState.Unknown,
                    new UnauthorizedAccessException(
                        "test.access_denied"));
            }

            return new RootIdentityProbeResult(
                defaultState,
                new SpaceClaimException(
                    defaultState == RootIdentityProbeState.NotFound
                        ? "test.requested_directory_not_found"
                        : "test.identity_unknown"));
        }

        private sealed class SnapshotHandle(
            RootIdentitySnapshot snapshot) : IRootIdentityHandle
        {
            public RootIdentitySnapshot Snapshot { get; } = snapshot;

            public void Dispose()
            {
            }
        }
    }
}
