using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class LibraryLifecyclePersistenceTests
{
    [Fact]
    public async Task Existing_assets_migrate_to_active_version_one_and_keep_path_unique()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAtMigrationAsync(
                "20261029130000_P3CSavedViews");
        Guid author = await database.SeedTaxonomyAsync(
            TaxonomyKind.Author,
            "Legacy Author");
        Guid tag = await database.SeedTaxonomyAsync(
            TaxonomyKind.Tag,
            "Legacy Tag");
        Guid series = await database.SeedTaxonomyAsync(
            TaxonomyKind.Series,
            "Legacy Series");
        const string relativePath = "legacy/archive.cbz";
        Guid assetId = await database.SeedFormalAssetAsync(
            "archive.cbz",
            displayName: "Legacy",
            metadataVersion: 7,
            mediaKind: MediaKind.Comic,
            authorIds: [author],
            seriesId: series,
            tagIds: [tag],
            relativePath: relativePath);
        Guid audioAssetId = await database.SeedFormalAssetAsync(
            "legacy-track.mp3",
            displayName: "Legacy Track",
            metadataVersion: 3,
            mediaKind: MediaKind.Audio,
            authorIds: [author],
            seriesId: series,
            tagIds: [tag],
            relativePath: "legacy/legacy-track.mp3");
        Guid comicSourceVersionId = Guid.NewGuid();
        await InsertComicGraphAsync(
            database,
            assetId,
            comicSourceVersionId);
        await InsertAudioMetadataAsync(database, audioAssetId);

        await database.MigrateAsync();

        foreach (Guid migratedAssetId in new[] { assetId, audioAssetId })
        {
            Assert.Equal(
                "active",
                await database.ScalarAsync<string>(
                    "SELECT lifecycle_state FROM media_assets WHERE id = $id",
                    ("$id", migratedAssetId)));
            Assert.Equal(
                1L,
                await database.ScalarAsync<long>(
                    "SELECT lifecycle_version FROM media_assets WHERE id = $id",
                    ("$id", migratedAssetId)));
        }

        Assert.Equal(
            relativePath,
            await database.ScalarAsync<string>(
                "SELECT relative_path FROM media_assets WHERE id = $id",
                ("$id", assetId)));
        Assert.Equal(
            7L,
            await database.ScalarAsync<long>(
                "SELECT metadata_version FROM media_assets WHERE id = $id",
                ("$id", assetId)));
        Assert.Equal(author, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT author_id FROM media_asset_authors WHERE media_asset_id = $id",
                ("$id", assetId))));
        Assert.Equal(tag, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT tag_id FROM media_asset_tags WHERE media_asset_id = $id",
                ("$id", assetId))));
        Assert.Equal(series, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT series_id FROM media_assets WHERE id = $id",
                ("$id", assetId))));
        Assert.Equal(comicSourceVersionId, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT active_source_version_id FROM comic_volumes WHERE asset_id = $id",
                ("$id", assetId))));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_source_versions WHERE id = $id AND comic_asset_id = $asset",
            ("$id", comicSourceVersionId),
            ("$asset", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM audio_metadata WHERE media_asset_id = $id",
            ("$id", audioAssetId)));
        Assert.Equal(
            "legacy/legacy-track.mp3",
            await database.ScalarAsync<string>(
                "SELECT relative_path FROM media_assets WHERE id = $id",
                ("$id", audioAssetId)));
        Assert.Equal(3L, await database.ScalarAsync<long>(
            "SELECT metadata_version FROM media_assets WHERE id = $id",
            ("$id", audioAssetId)));
        Assert.Equal("Legacy Album", await database.ScalarAsync<string>(
            "SELECT album FROM audio_metadata WHERE media_asset_id = $id",
            ("$id", audioAssetId)));

        await SetLifecycleAsync(
            database,
            assetId,
            LibraryLifecycleState.Archived,
            lifecycleVersion: 2);
        await Assert.ThrowsAsync<SqliteException>(() =>
            InsertDuplicatePathAssetAsync(database, relativePath));
    }

    [Fact]
    public async Task Default_library_queries_and_details_only_include_active_assets()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid active = await database.SeedFormalAssetAsync(
            "active.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid archived = await database.SeedFormalAssetAsync(
            "archived.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid removed = await database.SeedFormalAssetAsync(
            "removed.jpg",
            displayName: null,
            metadataVersion: 0);
        await SetLifecycleAsync(
            database,
            active,
            LibraryLifecycleState.Archived,
            lifecycleVersion: 2);
        await SetLifecycleAsync(
            database,
            active,
            LibraryLifecycleState.Active,
            lifecycleVersion: 3);
        await SetLifecycleAsync(
            database,
            archived,
            LibraryLifecycleState.Archived,
            lifecycleVersion: 2);
        await SetLifecycleAsync(
            database,
            removed,
            LibraryLifecycleState.Removed,
            lifecycleVersion: 3);
        var store = new EfLibraryQueryStore(
            database.CreateContextFactory());

        LibraryAssetDto listed = Assert.Single(
            await store.SearchAsync(
                LibraryQuery.Default,
                TestContext.Current.CancellationToken));
        Assert.Equal(active, listed.Id);
        Assert.Equal(3L, listed.LifecycleVersion);
        LibraryAssetDetailsDto? details = await store.GetDetailsAsync(
            active,
            TestContext.Current.CancellationToken);
        Assert.NotNull(details);
        Assert.Equal(3L, details.Card.LifecycleVersion);
        Assert.Null(await store.GetDetailsAsync(
            archived,
            TestContext.Current.CancellationToken));
        Assert.Null(await store.GetDetailsAsync(
            removed,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Missing_confirmation_rejects_stale_lifecycle_ABA_and_accepts_current_version()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory directory = TestDirectory.Create();
        string library = Path.Combine(directory.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, directory.Path, library);
        Guid author = await database.SeedTaxonomyAsync(
            TaxonomyKind.Author,
            "ABA Author");
        Guid tag = await database.SeedTaxonomyAsync(
            TaxonomyKind.Tag,
            "ABA Tag");
        Guid series = await database.SeedTaxonomyAsync(
            TaxonomyKind.Series,
            "ABA Series");
        Guid assetId = await database.SeedFormalAssetAsync(
            "aba.jpg",
            displayName: "ABA",
            metadataVersion: 4,
            authorIds: [author],
            seriesId: series,
            tagIds: [tag]);
        string relativePath = await database.ScalarAsync<string>(
            "SELECT relative_path FROM media_assets WHERE id = $id",
            ("$id", assetId));
        await SetLifecycleAsync(
            database,
            assetId,
            LibraryLifecycleState.Archived,
            lifecycleVersion: 2);
        await SetLifecycleAsync(
            database,
            assetId,
            LibraryLifecycleState.Active,
            lifecycleVersion: 3);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult stale = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 4,
                ExpectedLifecycleVersion: 1,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);

        Assert.False(stale.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.VersionConflict,
            stale.ErrorCode);
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_asset_authors WHERE media_asset_id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_asset_tags WHERE media_asset_id = $id",
            ("$id", assetId)));
        Assert.Equal("active", await database.ScalarAsync<string>(
            "SELECT lifecycle_state FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(3L, await database.ScalarAsync<long>(
            "SELECT lifecycle_version FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(relativePath, await database.ScalarAsync<string>(
            "SELECT relative_path FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(4L, await database.ScalarAsync<long>(
            "SELECT metadata_version FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT size FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(assetId.ToString("N").PadRight(64, 'A'),
            await database.ScalarAsync<string>(
                "SELECT sha256 FROM media_assets WHERE id = $id",
                ("$id", assetId)));
        Assert.Equal(series, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT series_id FROM media_assets WHERE id = $id",
                ("$id", assetId))));

        LibraryRemoveMissingResult current = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 4,
                ExpectedLifecycleVersion: 3,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);

        Assert.True(current.Succeeded, current.ErrorCode);
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE id = $id",
            ("$id", assetId)));
    }

    [Fact]
    public async Task Missing_delete_cas_rejects_version_change_after_initial_validation()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory directory = TestDirectory.Create();
        string library = Path.Combine(directory.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, directory.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "delete-cas.jpg",
            displayName: "Delete CAS",
            metadataVersion: 0);
        string relativePath = await database.ScalarAsync<string>(
            "SELECT relative_path FROM media_assets WHERE id = $id",
            ("$id", assetId));
        await SetLifecycleAsync(
            database,
            assetId,
            LibraryLifecycleState.Archived,
            lifecycleVersion: 2);
        await SetLifecycleAsync(
            database,
            assetId,
            LibraryLifecycleState.Active,
            lifecycleVersion: 3);
        Guid operationId = await InsertDetachableIngestReferenceAsync(
            database,
            assetId);
        await using (MediaDesktopDbContext context =
                     database.CreateContextFactory().CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER test_missing_delete_lifecycle_aba
                AFTER UPDATE OF asset_id ON ingest_operations
                WHEN OLD.asset_id IS NOT NULL
                BEGIN
                    UPDATE media_assets
                    SET lifecycle_version = 4
                    WHERE id = OLD.asset_id;
                END
                """, TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        LibraryRemoveMissingResult result = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 0,
                ExpectedLifecycleVersion: 3,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.VersionConflict,
            result.ErrorCode);
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(3L, await database.ScalarAsync<long>(
            "SELECT lifecycle_version FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(assetId, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT asset_id FROM ingest_operations WHERE id = $id",
                ("$id", operationId))));
    }

    [Theory]
    [InlineData("state")]
    [InlineData("version")]
    public async Task Invalid_lifecycle_writes_roll_back_and_keep_the_original_row(
        string invalidField)
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await database.SeedFormalAssetAsync(
            "guarded.jpg",
            displayName: null,
            metadataVersion: 0);
        await SetLifecycleAsync(
            database,
            assetId,
            LibraryLifecycleState.Archived,
            lifecycleVersion: 2);

        await Assert.ThrowsAsync<SqliteException>(() =>
            TryInvalidLifecycleWriteAsync(
                database,
                assetId,
                invalidField));

        Assert.Equal("archived", await database.ScalarAsync<string>(
            "SELECT lifecycle_state FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT lifecycle_version FROM media_assets WHERE id = $id",
            ("$id", assetId)));
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("removed")]
    public async Task Non_active_assets_cannot_be_hard_removed_as_missing(
        string lifecycleState)
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory directory = TestDirectory.Create();
        string library = Path.Combine(directory.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, directory.Path, library);
        Guid author = await database.SeedTaxonomyAsync(
            TaxonomyKind.Author,
            "Retained Author");
        Guid tag = await database.SeedTaxonomyAsync(
            TaxonomyKind.Tag,
            "Retained Tag");
        Guid series = await database.SeedTaxonomyAsync(
            TaxonomyKind.Series,
            "Retained Series");
        Guid assetId = await database.SeedFormalAssetAsync(
            $"{lifecycleState}.jpg",
            displayName: "Retained",
            metadataVersion: 4,
            authorIds: [author],
            seriesId: series,
            tagIds: [tag]);
        string relativePath = await database.ScalarAsync<string>(
            "SELECT relative_path FROM media_assets WHERE id = $id",
            ("$id", assetId));
        await SetLifecycleAsync(
            database,
            assetId,
            Enum.Parse<LibraryLifecycleState>(lifecycleState, true),
            lifecycleVersion: 2);
        string intent = lifecycleState == "archived"
            ? """{"action":"archive","lifecycleVersion":1}"""
            : """{"action":"remove","lifecycleVersion":1}""";
        string resultPayload =
            "{\"lifecycleVersion\":2,\"state\":\"" + lifecycleState + "\"}";
        Guid operationId = await InsertLifecycleOperationAsync(
            database,
            assetId,
            intent,
            resultPayload);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult result = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 4,
                ExpectedLifecycleVersion: 1,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.NotConfirmedMissing,
            result.ErrorCode);
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_asset_authors WHERE media_asset_id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_asset_tags WHERE media_asset_id = $id",
            ("$id", assetId)));
        Assert.Equal(lifecycleState, await database.ScalarAsync<string>(
            "SELECT lifecycle_state FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT lifecycle_version FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(
            relativePath,
            await database.ScalarAsync<string>(
                "SELECT relative_path FROM media_assets WHERE id = $id",
                ("$id", assetId)));
        Assert.Equal("Retained", await database.ScalarAsync<string>(
            "SELECT display_name FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(4L, await database.ScalarAsync<long>(
            "SELECT metadata_version FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT size FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(
            assetId.ToString("N").PadRight(64, 'A'),
            await database.ScalarAsync<string>(
                "SELECT sha256 FROM media_assets WHERE id = $id",
                ("$id", assetId)));
        Assert.Equal(series, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT series_id FROM media_assets WHERE id = $id",
                ("$id", assetId))));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId)));
        Assert.Equal(assetId, Guid.Parse(
            await database.ScalarAsync<string>(
                "SELECT asset_id FROM library_lifecycle_operations WHERE operation_id = $id",
                ("$id", operationId))));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT payload_version FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId)));
        Assert.Equal(intent, await database.ScalarAsync<string>(
            "SELECT intent_json FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId)));

        await Assert.ThrowsAsync<SqliteException>(() =>
            InsertDuplicatePathAssetAsync(database, relativePath));
    }

    [Fact]
    public async Task Active_missing_removal_stays_compatible_and_keeps_receipt_history()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory directory = TestDirectory.Create();
        string library = Path.Combine(directory.Path, "library");
        Directory.CreateDirectory(library);
        await InsertSettingsAsync(database, directory.Path, library);
        Guid assetId = await database.SeedFormalAssetAsync(
            "active-missing.jpg",
            displayName: null,
            metadataVersion: 0);
        string relativePath = await database.ScalarAsync<string>(
            "SELECT relative_path FROM media_assets WHERE id = $id",
            ("$id", assetId));
        const string intent = """{"action":"archive","lifecycleVersion":1}""";
        const string result = """{"lifecycleVersion":2,"state":"archived"}""";
        Guid operationId = await InsertLifecycleOperationAsync(
            database,
            assetId,
            intent,
            result);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));

        LibraryRemoveMissingResult removed = await store.RemoveAsync(
            new LibraryRemoveMissingRequest(
                AssetId: assetId,
                ExpectedMetadataVersion: 0,
                ExpectedLifecycleVersion: 1,
                ExpectedLibraryDirectory: library,
                ExpectedRelativePath: relativePath),
            TestContext.Current.CancellationToken);

        Assert.True(removed.Succeeded, removed.ErrorCode);
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE id = $id",
            ("$id", assetId)));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId)));
        Assert.Equal(assetId, Guid.Parse(await database.ScalarAsync<string>(
            "SELECT asset_id FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId))));
        Assert.Equal(intent, await database.ScalarAsync<string>(
            "SELECT intent_json FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId)));
        Assert.Equal(result, await database.ScalarAsync<string>(
            "SELECT result_json FROM library_lifecycle_operations WHERE operation_id = $id",
            ("$id", operationId)));

        Guid replacement = await database.SeedFormalAssetAsync(
            "active-missing.jpg",
            displayName: null,
            metadataVersion: 0,
            relativePath: relativePath);
        Assert.NotEqual(assetId, replacement);
    }

    [Fact]
    public async Task Lifecycle_receipt_enforces_unique_operation_and_payload_version()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await database.SeedFormalAssetAsync(
            "receipt.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid operationId = await InsertLifecycleOperationAsync(
            database,
            assetId,
            intent: "{}",
            result: "{}");

        await Assert.ThrowsAsync<SqliteException>(() =>
            InsertLifecycleOperationAsync(
                database,
                assetId,
                intent: """{"different":true}""",
                result: "{}",
                operationId: operationId));
        await Assert.ThrowsAsync<SqliteException>(() =>
            InsertLifecycleOperationAsync(
                database,
                assetId,
                intent: "{}",
                result: "{}",
                payloadVersion: 0));
    }

    private static async Task SetLifecycleAsync(
        TestMediaDatabase database,
        Guid assetId,
        LibraryLifecycleState state,
        long lifecycleVersion)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        int updated = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE media_assets
            SET lifecycle_state = {state.ToString().ToLowerInvariant()},
                lifecycle_version = {lifecycleVersion}
            WHERE id = {assetId}
            """, TestContext.Current.CancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException(
                "Lifecycle fixture update did not affect exactly one row.");
        }
    }

    private static async Task TryInvalidLifecycleWriteAsync(
        TestMediaDatabase database,
        Guid assetId,
        string invalidField)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        if (invalidField == "state")
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE media_assets
                SET lifecycle_state = 'unknown'
                WHERE id = {assetId}
                """, TestContext.Current.CancellationToken);
            return;
        }

        if (invalidField == "version")
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE media_assets
                SET lifecycle_version = 0
                WHERE id = {assetId}
                """, TestContext.Current.CancellationToken);
            return;
        }

        throw new ArgumentOutOfRangeException(
            nameof(invalidField),
            invalidField,
            "The invalid lifecycle field is not defined.");
    }

    private static async Task<Guid> InsertLifecycleOperationAsync(
        TestMediaDatabase database,
        Guid assetId,
        string intent,
        string result,
        Guid? operationId = null,
        int payloadVersion = 1)
    {
        Guid id = operationId ?? Guid.NewGuid();
        DateTimeOffset recordedAtUtc =
            DateTimeOffset.Parse("2026-10-29T00:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO library_lifecycle_operations
                (operation_id, asset_id, payload_version, intent_json,
                 result_json, recorded_at_utc)
            VALUES
                ({id}, {assetId}, {payloadVersion}, {intent}, {result},
                 {recordedAtUtc})
            """, TestContext.Current.CancellationToken);
        return id;
    }

    private static async Task InsertDuplicatePathAssetAsync(
        TestMediaDatabase database,
        string relativePath)
    {
        Guid duplicateId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-29T00:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO media_assets
                (id, media_kind, actual_filename, relative_path,
                 normalized_relative_path, display_name, size, sha256,
                 series_id, metadata_version, created_at_utc, updated_at_utc)
            VALUES
                ({duplicateId}, {"image"}, {"duplicate.jpg"}, {relativePath},
                 {relativePath.ToUpperInvariant()}, {(string?)null}, 1,
                 {duplicateId.ToString("N").PadRight(64, 'A')},
                 {(Guid?)null}, 0, {now}, {now})
            """, TestContext.Current.CancellationToken);
    }

    private static async Task InsertComicGraphAsync(
        TestMediaDatabase database,
        Guid assetId,
        Guid sourceVersionId)
    {
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-29T00:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_volumes
                (asset_id, active_source_version_id, volume_state,
                 created_at_utc, updated_at_utc)
            VALUES
                ({assetId}, {(Guid?)null}, {"active"}, {now}, {now})
            """, TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_source_versions
                (id, comic_asset_id, source_sha256, source_length,
                 manifest_version, order_version, history_version,
                 current_order_snapshot_id, created_at_utc, retired_at_utc,
                 source_kind)
            VALUES
                ({sourceVersionId}, {assetId},
                 {sourceVersionId.ToString("N").PadRight(64, 'C')},
                 {4096}, {1}, {0}, {0}, {(Guid?)null}, {now},
                 {(DateTimeOffset?)null}, {"CbzArchive"})
            """, TestContext.Current.CancellationToken);
        int updated = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE comic_volumes
            SET active_source_version_id = {sourceVersionId}
            WHERE asset_id = {assetId}
            """, TestContext.Current.CancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException(
                "Comic fixture activation did not affect exactly one row.");
        }
    }

    private static async Task InsertAudioMetadataAsync(
        TestMediaDatabase database,
        Guid assetId)
    {
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-29T00:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audio_metadata
                (media_asset_id, album, album_origin, album_artist,
                 album_artist_origin, artist, artist_origin, track,
                 track_origin, disc, disc_origin, year, year_origin,
                 duration_ticks, bitrate, codec_name, sample_rate, channels,
                 updated_at_utc)
            VALUES
                ({assetId}, {"Legacy Album"}, {"ffprobeformattags"},
                 {"Legacy Artist"}, {"ffprobeformattags"}, {"Legacy Artist"},
                 {"ffprobeformattags"}, {"1"}, {"ffprobeformattags"},
                 {"1"}, {"ffprobeformattags"}, {"2026"},
                 {"ffprobeformattags"}, {30000000}, {128000}, {"mp3"},
                 {44100}, {2}, {now})
            """, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> InsertDetachableIngestReferenceAsync(
        TestMediaDatabase database,
        Guid assetId)
    {
        Guid inboxId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-29T00:00:00Z");
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ({inboxId}, {"completed"}, {"image"}, {"delete-cas.jpg"},
                 {"direct"}, {false}, {now}, {now})
            """, TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ingest_operations
                (id, inbox_item_id, active_inbox_item_id, stage, disposition,
                 source_path, source_size, source_last_write_time_utc,
                 source_sha256, target_filename, asset_id, backup_state,
                 cleanup_attempt_count, metadata_snapshot_json,
                 created_at_utc, updated_at_utc)
            VALUES
                ({operationId}, {inboxId}, {(Guid?)null}, {"completed"},
                 {"create"}, {"C:\\inbox\\delete-cas.jpg"}, 1, {now},
                 {new string('D', 64)}, {"delete-cas.jpg"}, {assetId},
                 {"notrequired"}, 0, {"{}"}, {now}, {now})
            """, TestContext.Current.CancellationToken);
        return operationId;
    }

    private static async Task InsertSettingsAsync(
        TestMediaDatabase database,
        string root,
        string library)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 UpdatedAtUtc)
            VALUES
                (1, {Path.Combine(root, "inbox")}, {library},
                 {Path.Combine(root, "work")},
                 {DateTimeOffset.Parse("2026-10-29T00:00:00Z")})
            """, TestContext.Current.CancellationToken);
    }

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
