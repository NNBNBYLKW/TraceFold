using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class LibraryMissingRecordRemovalTests
{
    [Fact]
    public async Task Remove_deletes_only_the_confirmed_missing_record_graph()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid author = await database.SeedTaxonomyAsync(
            TaxonomyKind.Author,
            "Kept Author");
        Guid tag = await database.SeedTaxonomyAsync(
            TaxonomyKind.Tag,
            "Kept Tag");
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: "Missing",
            metadataVersion: 4,
            authorIds: [author],
            tagIds: [tag]);
        Guid operationId = await SeedIngestOperationAsync(
            database,
            assetId,
            "completed",
            active: false,
            snapshot: """{"kept":true}""",
            backupState: "created");
        await SeedCleanupAsync(
            database,
            operationId,
            library,
            completed: true);
        string unrelated = Path.Combine(library, "unrelated.jpg");
        await File.WriteAllTextAsync(
            unrelated,
            "keep",
            TestContext.Current.CancellationToken);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        LibraryRemoveMissingRequest request = await MissingRequestAsync(
            database,
            assetId,
            4,
            library);

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal(0, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
        Assert.Equal(0, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_asset_authors"));
        Assert.Equal(0, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_asset_tags"));
        Assert.Equal(2, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM taxonomy_terms"));
        OperationHistory history = await ReadOperationHistoryAsync(
            database,
            operationId);
        Assert.Null(history.AssetId);
        Assert.Null(history.ReplacementAssetId);
        Assert.Equal("created", history.BackupState);
        Assert.Equal("""{"kept":true}""", history.MetadataSnapshotJson);
        Assert.False(File.Exists(Path.Combine(
            library,
            request.ExpectedRelativePath)));
        Assert.True(File.Exists(unrelated));

        LibraryRemoveMissingResult repeated = await store.RemoveAsync(
            request,
            TestContext.Current.CancellationToken);
        Assert.False(repeated.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.RecordMissing,
            repeated.ErrorCode);

        Guid replacement = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        Assert.NotEqual(assetId, replacement);
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Theory]
    [InlineData("databasecommitted", LibraryMissingRemoveErrorCodes.IngestBound)]
    [InlineData("cleanuppending", LibraryMissingRemoveErrorCodes.CleanupBound)]
    public async Task Remove_rejects_active_or_cleanup_bound_ingest_history(
        string stage,
        string expectedError)
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid operationId = await SeedIngestOperationAsync(
            database,
            assetId,
            stage,
            active: true,
            backupState: stage == "cleanuppending" ? "created" : "notrequired");
        if (stage == "cleanuppending")
        {
            await SeedCleanupAsync(
                database,
                operationId,
                library,
                completed: false);
        }

        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        LibraryRemoveMissingResult result = await store.RemoveAsync(
            await MissingRequestAsync(database, assetId, 0, library),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedError, result.ErrorCode);
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Fact]
    public async Task Remove_rejects_an_active_conflict_match()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        await SeedActiveConflictAsync(database, assetId);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            await MissingRequestAsync(database, assetId, 0, library),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(LibraryMissingRemoveErrorCodes.ConflictBound, result.ErrorCode);
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Fact]
    public async Task Remove_rejects_completed_backup_without_completed_cleanup()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        await SeedIngestOperationAsync(
            database,
            assetId,
            "completed",
            active: false,
            backupState: "created");
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            await MissingRequestAsync(database, assetId, 0, library),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(LibraryMissingRemoveErrorCodes.CleanupBound, result.ErrorCode);
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Theory]
    [InlineData(
        LibraryAssetAvailability.Available,
        LibraryMissingRemoveErrorCodes.Reappeared)]
    [InlineData(
        LibraryAssetAvailability.Unknown,
        LibraryMissingRemoveErrorCodes.NotConfirmedMissing)]
    [InlineData(
        LibraryAssetAvailability.AccessDenied,
        LibraryMissingRemoveErrorCodes.NotConfirmedMissing)]
    public async Task Remove_rechecks_the_current_availability(
        LibraryAssetAvailability availability,
        string expectedError)
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 3);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(availability));

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            await MissingRequestAsync(database, assetId, 3, library),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedError, result.ErrorCode);
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Fact]
    public async Task Remove_guards_root_version_and_path_before_deleting()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 3);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        string relativePath = await ReadAssetRelativePathAsync(
            database,
            assetId);
        long lifecycleVersion = await ReadAssetLifecycleVersionAsync(
            database,
            assetId);

        LibraryRemoveMissingResult changedRoot = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 3,
                ExpectedLifecycleVersion: lifecycleVersion,
                ExpectedLibraryDirectory:
                    Path.Combine(root.Path, "other-library"),
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);
        LibraryRemoveMissingResult changedVersion = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 4,
                ExpectedLifecycleVersion: lifecycleVersion,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);
        LibraryRemoveMissingResult changedPath = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 3,
                ExpectedLifecycleVersion: lifecycleVersion,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: $"{relativePath}.changed"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingRemoveErrorCodes.RootChanged,
            changedRoot.ErrorCode);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.VersionConflict,
            changedVersion.ErrorCode);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.PathChanged,
            changedPath.ErrorCode);
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Fact]
    public async Task Concurrent_remove_has_exactly_one_success_and_no_partial_delete()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid author = await database.SeedTaxonomyAsync(
            TaxonomyKind.Author,
            "Concurrent Author");
        Guid tag = await database.SeedTaxonomyAsync(
            TaxonomyKind.Tag,
            "Concurrent Tag");
        await using (MediaDesktopDbContext context =
                     database.CreateContextFactory().CreateDbContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO media_asset_authors
                    (media_asset_id, author_id, ordinal)
                VALUES ({assetId}, {author}, 0)
                """,
                TestContext.Current.CancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO media_asset_tags
                    (media_asset_id, tag_id, ordinal)
                VALUES ({assetId}, {tag}, 0)
                """,
                TestContext.Current.CancellationToken);
        }
        var firstStore = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        var secondStore = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        LibraryRemoveMissingRequest request = await MissingRequestAsync(
            database,
            assetId,
            0,
            library);

        LibraryRemoveMissingResult[] results = await Task.WhenAll(
            firstStore.RemoveAsync(
                request,
                TestContext.Current.CancellationToken),
            secondStore.RemoveAsync(
                request,
                TestContext.Current.CancellationToken));

        Assert.Equal(1, results.Count(result => result.Succeeded));
        LibraryRemoveMissingResult failed =
            Assert.Single(results, result => !result.Succeeded);
        Assert.Contains(
            failed.ErrorCode,
            new[]
            {
                LibraryMissingRemoveErrorCodes.RecordMissing,
                LibraryMissingRemoveErrorCodes.VersionConflict,
                LibraryMissingRemoveErrorCodes.PersistenceFailed
            });
        Assert.Equal(0, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
        Assert.Equal(0, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_asset_authors"));
        Assert.Equal(0, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_asset_tags"));
    }

    [Fact]
    public async Task Remove_clears_only_the_target_side_of_each_operation_reference()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid target = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid other = await database.SeedFormalAssetAsync(
            "other.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid forward = await SeedCrossReferencedOperationAsync(
            database,
            assetId: target,
            replacementAssetId: other);
        Guid reverse = await SeedCrossReferencedOperationAsync(
            database,
            assetId: other,
            replacementAssetId: target);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            await MissingRequestAsync(database, target, 0, library),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.ErrorCode);
        OperationHistory forwardHistory = await ReadOperationHistoryAsync(
            database,
            forward);
        Assert.Null(forwardHistory.AssetId);
        Assert.Equal(other, Guid.Parse(forwardHistory.ReplacementAssetId!));
        OperationHistory reverseHistory = await ReadOperationHistoryAsync(
            database,
            reverse);
        Assert.Equal(other, Guid.Parse(reverseHistory.AssetId!));
        Assert.Null(reverseHistory.ReplacementAssetId);
    }

    [Fact]
    public async Task Remove_rolls_back_nullable_detach_when_delete_fails()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, root.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid operationId = await SeedIngestOperationAsync(
            database,
            assetId,
            "completed",
            active: false);
        await database.ExecuteSqlAsync("""
            CREATE TRIGGER reject_media_asset_delete
            BEFORE DELETE ON media_assets
            BEGIN
                SELECT RAISE(ABORT, 'forced delete failure');
            END
            """);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            await MissingRequestAsync(database, assetId, 0, library),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.PersistenceFailed,
            result.ErrorCode);
        OperationHistory history = await ReadOperationHistoryAsync(
            database,
            operationId);
        Assert.Equal(assetId, Guid.Parse(history.AssetId!));
        Assert.Equal(assetId, Guid.Parse(history.ReplacementAssetId!));
        Assert.Equal(1, await ScalarAsync(
            database,
            "SELECT COUNT(*) FROM media_assets"));
    }

    [Fact]
    public async Task Remove_keeps_the_record_for_a_directory_link_before_and_after_target_breakage()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory parent = TestDirectory.Create();
        string target = Path.Combine(parent.Path, "target");
        string link = Path.Combine(parent.Path, "library-link");
        Directory.CreateDirectory(target);
        await CreateJunctionAsync(
            link,
            target,
            TestContext.Current.CancellationToken);
        await database.InsertStage1SettingsAsync(
            Path.Combine(parent.Path, "inbox"),
            link,
            Path.Combine(parent.Path, "work"));
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        string relativePath = await ReadAssetRelativePathAsync(
            database,
            assetId);
        long lifecycleVersion = await ReadAssetLifecycleVersionAsync(
            database,
            assetId);

        try
        {
            var store = new EfLibraryMissingRecordStore(
                database.CreateContextFactory(),
                new LocalLibraryAvailabilityProbe());

            LibraryRemoveMissingResult online = await store.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    AssetId: assetId,
                    ExpectedMetadataVersion: 0,
                    ExpectedLifecycleVersion: lifecycleVersion,
                    ExpectedLibraryDirectory: link,
                    ExpectedRelativePath: relativePath),
                TestContext.Current.CancellationToken);
            Assert.False(online.Succeeded);
            Assert.Equal(
                LibraryMissingRemoveErrorCodes.NotConfirmedMissing,
                online.ErrorCode);

            DeleteOwnedTree(parent.Path, target);
            LibraryRemoveMissingResult broken = await store.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    AssetId: assetId,
                    ExpectedMetadataVersion: 0,
                    ExpectedLifecycleVersion: lifecycleVersion,
                    ExpectedLibraryDirectory: link,
                    ExpectedRelativePath: relativePath),
                TestContext.Current.CancellationToken);
            Assert.False(broken.Succeeded);
            Assert.Equal(
                LibraryMissingRemoveErrorCodes.NotConfirmedMissing,
                broken.ErrorCode);
            Assert.Equal(1, await ScalarAsync(
                database,
                "SELECT COUNT(*) FROM media_assets"));
        }
        finally
        {
            try
            {
                Directory.Delete(link);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    [Fact]
    public async Task Remove_keeps_the_record_for_a_higher_linked_ancestor()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory parent = TestDirectory.Create();
        string library = Path.Combine(parent.Path, "library");
        string target = Path.Combine(parent.Path, "asset-target");
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(target);
        await database.InsertStage1SettingsAsync(
            Path.Combine(parent.Path, "inbox"),
            library,
            Path.Combine(parent.Path, "work"));
        Guid assetId = await database.SeedFormalAssetAsync(
            "missing.jpg",
            displayName: null,
            metadataVersion: 0);
        string relativePath = await ReadAssetRelativePathAsync(
            database,
            assetId);
        long lifecycleVersion = await ReadAssetLifecycleVersionAsync(
            database,
            assetId);
        string linkedAncestor = Path.Combine(library, "linked-parent");
        await CreateJunctionAsync(
            linkedAncestor,
            target,
            TestContext.Current.CancellationToken);
        const string linkedRelativePath = "linked-parent/nested/missing.jpg";
        await using (MediaDesktopDbContext context =
                     database.CreateContextFactory().CreateDbContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE media_assets
                SET relative_path = {linkedRelativePath},
                    normalized_relative_path =
                        {linkedRelativePath.ToUpperInvariant()}
                WHERE upper(id) = upper({assetId.ToString("D")})
                """,
                TestContext.Current.CancellationToken);
        }
        Directory.CreateDirectory(Path.Combine(target, "nested"));

        try
        {
            var store = new EfLibraryMissingRecordStore(
                database.CreateContextFactory(),
                new LocalLibraryAvailabilityProbe());
            LibraryRemoveMissingResult online = await store.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    AssetId: assetId,
                    ExpectedMetadataVersion: 0,
                    ExpectedLifecycleVersion: lifecycleVersion,
                    ExpectedLibraryDirectory: library,
                    ExpectedRelativePath: linkedRelativePath),
                TestContext.Current.CancellationToken);
            Assert.False(online.Succeeded);
            Assert.Equal(
                LibraryMissingRemoveErrorCodes.NotConfirmedMissing,
                online.ErrorCode);

            DeleteOwnedTree(parent.Path, target);
            LibraryRemoveMissingResult broken = await store.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    AssetId: assetId,
                    ExpectedMetadataVersion: 0,
                    ExpectedLifecycleVersion: lifecycleVersion,
                    ExpectedLibraryDirectory: library,
                    ExpectedRelativePath: linkedRelativePath),
                TestContext.Current.CancellationToken);
            Assert.False(broken.Succeeded);
            Assert.Equal(
                LibraryMissingRemoveErrorCodes.NotConfirmedMissing,
                broken.ErrorCode);
            Assert.Equal(1, await ScalarAsync(
                database,
                "SELECT COUNT(*) FROM media_assets"));
        }
        finally
        {
            try
            {
                Directory.Delete(linkedAncestor);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    private static Task InsertSettingsAsync(
        TestMediaDatabase database,
        string root,
        string library) =>
        database.InsertStage1SettingsAsync(
            Path.Combine(root, "inbox"),
            library,
            Path.Combine(root, "work"));

    private static async Task<LibraryRemoveMissingRequest> MissingRequestAsync(
        TestMediaDatabase database,
        Guid assetId,
        long metadataVersion,
        string library)
    {
        long lifecycleVersion = await ReadAssetLifecycleVersionAsync(
            database,
            assetId);
        return new(
            AssetId: assetId,
            ExpectedMetadataVersion: metadataVersion,
            ExpectedLifecycleVersion: lifecycleVersion,
            ExpectedLibraryDirectory: library,
            ExpectedRelativePath:
                await ReadAssetRelativePathAsync(database, assetId));
    }

    private static Task<long> ReadAssetLifecycleVersionAsync(
        TestMediaDatabase database,
        Guid assetId) =>
        database.ScalarAsync<long>(
            "SELECT lifecycle_version FROM media_assets WHERE id = $id",
            ("$id", assetId));

    private static async Task CreateJunctionAsync(
        string link,
        string target,
        CancellationToken cancellationToken)
    {
        string command = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "cmd.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(link);
        startInfo.ArgumentList.Add(target);
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "The junction helper process could not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(
            cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(
            cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        string standardOutput = await output;
        string standardError = await error;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The directory junction could not be created: "
                + $"{standardOutput} {standardError}".Trim());
        }
    }

    private static void DeleteOwnedTree(string ownedRoot, string target)
    {
        string root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(ownedRoot)) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(target);
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The test cleanup target is outside its owned root.");
        }

        Directory.Delete(candidate, recursive: true);
    }

    private static async Task<string> ReadAssetRelativePathAsync(
        TestMediaDatabase database,
        Guid assetId)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        DbConnection connection = context.Database.GetDbConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT relative_path FROM media_assets WHERE upper(id) = upper($id)";
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "$id";
        parameter.Value = assetId.ToString("D");
        command.Parameters.Add(parameter);
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return value is string relativePath
            ? relativePath
            : throw new InvalidOperationException(
                "The formal asset relative path is missing.");
    }

    private static async Task<Guid> SeedIngestOperationAsync(
        TestMediaDatabase database,
        Guid assetId,
        string stage,
        bool active,
        string snapshot = "{}",
        string backupState = "notrequired")
    {
        Guid inboxId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-24T12:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ({inboxId}, {"completed"}, {"image"}, {"missing.jpg"},
                 {"direct"}, {false}, {now}, {now})
            """,
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ingest_operations
                (id, inbox_item_id, active_inbox_item_id, stage, disposition,
                 source_path, source_size, source_last_write_time_utc,
                 source_sha256, target_filename, asset_id,
                 replacement_asset_id, backup_state, cleanup_attempt_count,
                 metadata_snapshot_json, created_at_utc, updated_at_utc)
            VALUES
                ({operationId}, {inboxId}, {(active ? (Guid?)inboxId : null)},
                 {stage}, {"create"}, {"C:\\inbox\\missing.jpg"}, 5, {now},
                 {new string('A', 64)}, {"missing.jpg"}, {assetId}, {assetId},
                 {backupState}, 0, {snapshot}, {now}, {now})
            """,
            TestContext.Current.CancellationToken);
        return operationId;
    }

    private static async Task<Guid> SeedCrossReferencedOperationAsync(
        TestMediaDatabase database,
        Guid assetId,
        Guid replacementAssetId)
    {
        Guid inboxId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-24T12:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ({inboxId}, {"completed"}, {"image"}, {"missing.jpg"},
                 {"direct"}, {false}, {now}, {now})
            """,
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ingest_operations
                (id, inbox_item_id, active_inbox_item_id, stage, disposition,
                 source_path, source_size, source_last_write_time_utc,
                 source_sha256, target_filename, asset_id,
                 replacement_asset_id, backup_state, cleanup_attempt_count,
                 metadata_snapshot_json, created_at_utc, updated_at_utc)
            VALUES
                ({operationId}, {inboxId}, {(Guid?)null}, {"completed"},
                 {"replaceRegistered"}, {"C:\\inbox\\missing.jpg"}, 5, {now},
                 {new string('E', 64)}, {"missing.jpg"}, {assetId},
                 {replacementAssetId}, {"notrequired"}, 0, {"{}"}, {now}, {now})
            """,
            TestContext.Current.CancellationToken);
        return operationId;
    }

    private static async Task SeedCleanupAsync(
        TestMediaDatabase database,
        Guid operationId,
        string library,
        bool completed)
    {
        Guid cleanupId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-24T12:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ingest_cleanup_entries
                (id, operation_id, ordinal, cleanup_kind, controlled_path,
                 size, sha256, completed_at_utc, last_attempt_at_utc,
                 last_error_code)
            VALUES
                ({cleanupId}, {operationId}, 0, {"replacementbackup"},
                 {Path.Combine(library, "backup.jpg")}, 5, {new string('B', 64)},
                 {(completed ? (DateTimeOffset?)now : null)},
                 {(DateTimeOffset?)now}, {(completed ? null : "retry")})
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task SeedActiveConflictAsync(
        TestMediaDatabase database,
        Guid assetId)
    {
        Guid inboxId = Guid.NewGuid();
        Guid conflictId = Guid.NewGuid();
        Guid matchId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-24T12:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ({inboxId}, {"conflictblocked"}, {"image"}, {"incoming.jpg"},
                 {"direct"}, {false}, {now}, {now})
            """,
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO conflict_cases
                (id, inbox_item_id, active_inbox_item_id, status, input_path,
                 input_size, input_last_write_time_utc, input_sha256,
                 target_filename, metadata_version, created_at_utc,
                 updated_at_utc)
            VALUES
                ({conflictId}, {inboxId}, {inboxId}, {"open"},
                 {"C:\\inbox\\incoming.jpg"}, 5, {now}, {new string('C', 64)},
                 {"missing.jpg"}, 0, {now}, {now})
            """,
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO conflict_matches
                (id, conflict_case_id, reason, is_registered, asset_id,
                 asset_metadata_version, relative_path, actual_filename,
                 display_name, media_kind, size, last_write_time_utc, sha256,
                 metadata_snapshot_json, technical_snapshot_json)
            VALUES
                ({matchId}, {conflictId}, 1, {true}, {assetId}, 0,
                 {"missing.jpg"}, {"missing.jpg"}, {"Missing"}, {"image"}, 5,
                 {now}, {new string('D', 64)}, {"{}"}, {"{}"})
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task<long> ScalarAsync(
        TestMediaDatabase database,
        string sql)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        DbConnection connection = context.Database.GetDbConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return Convert.ToInt64(value);
    }

    private static async Task<OperationHistory> ReadOperationHistoryAsync(
        TestMediaDatabase database,
        Guid operationId)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        DbConnection connection = context.Database.GetDbConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT asset_id, replacement_asset_id, metadata_snapshot_json,
                   backup_state
            FROM ingest_operations
            WHERE upper(id) = upper($id)
            """;
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "$id";
        parameter.Value = operationId.ToString("D").ToUpperInvariant();
        command.Parameters.Add(parameter);
        await using DbDataReader reader = await command.ExecuteReaderAsync(
            TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return new OperationHistory(
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3));
    }

    private sealed record OperationHistory(
        string? AssetId,
        string? ReplacementAssetId,
        string MetadataSnapshotJson,
        string BackupState);

    private sealed class FixedProbe(params LibraryAssetAvailability[] states)
        : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<string> relativePaths,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(
                states.Length == relativePaths.Count
                    ? states
                    : Enumerable.Repeat(
                        LibraryAssetAvailability.ConfirmedMissing,
                        relativePaths.Count).ToArray());
    }
}
