using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

/// <summary>
/// Isolated SQLite definitions. These test DB idempotency/CAS/transactions and
/// manifest rows; they do not create staged files, publish directories, or execute entries.
/// </summary>
public sealed class SoftwareImportPersistenceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 30, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Prepare_is_create_new_and_same_intent_returns_original_package_id()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        Guid importId = Guid.NewGuid();
        Guid firstPackageId = Guid.NewGuid();
        SoftwareImportIntent first =
            Intent(importId, firstPackageId);
        SoftwareImportIntent retry =
            Intent(importId, Guid.NewGuid());

        PreparedImportReceipt prepared =
            await store.PrepareImportAsync(
                first,
                TestContext.Current.CancellationToken);
        PreparedImportReceipt repeated =
            await store.PrepareImportAsync(
                retry,
                TestContext.Current.CancellationToken);

        Assert.Equal(firstPackageId, prepared.Operation.PackageId);
        Assert.Equal(firstPackageId, repeated.Operation.PackageId);
        Assert.Equal(
            SoftwareImportState.Prepared,
            repeated.Operation.State);
        Assert.Equal(first.Fingerprint, repeated.Intent.Fingerprint);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Confirmed,
            repeated.CommitKnowledge);
        Assert.Equal(1, await CountAsync(database, "software_import_operations"));
        Assert.Equal(0, await CountAsync(database, "media_assets"));
        Assert.Equal(0, await CountAsync(database, "software_packages"));
    }

    [Fact]
    public async Task Prepare_conflicting_business_intent_is_a_typed_operation_conflict()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        Guid importId = Guid.NewGuid();
        await store.PrepareImportAsync(
            Intent(importId, Guid.NewGuid(), displayName: "Alpha"),
            TestContext.Current.CancellationToken);

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                store.PrepareImportAsync(
                    Intent(importId, Guid.NewGuid(), displayName: "Beta"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwareImportCode.OperationConflict, error.Code);
        Assert.Equal(
            SoftwareImportCommitKnowledge.NotAttempted,
            error.CommitKnowledge);
        Assert.Equal(1, await CountAsync(database, "software_import_operations"));
    }

    [Fact]
    public async Task Staging_association_is_durable_idempotent_and_precedes_package_rows()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            Guid.NewGuid());
        await store.PrepareImportAsync(
            intent,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation association =
            Association(intent);

        StagingAssociationReceipt first =
            await store.RecordStagingAssociationAsync(
                intent.ImportOperationId,
                association,
                TestContext.Current.CancellationToken);
        StagingAssociationReceipt repeated =
            await store.RecordStagingAssociationAsync(
                intent.ImportOperationId,
                association,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareImportState.StagingAssociated,
            first.Operation.State);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Confirmed,
            first.CommitKnowledge);
        Assert.Equal(
            first.Operation.Staging!.OperationId,
            repeated.Operation.Staging!.OperationId);
        Assert.Equal(
            first.Operation.Staging.OperationRoot.Identity,
            repeated.Operation.Staging.OperationRoot.Identity);
        Assert.Equal(
            first.Operation.Staging.PayloadIdentity,
            repeated.Operation.Staging.PayloadIdentity);
        Assert.Equal(
            first.Operation.Staging.PayloadPath,
            repeated.Operation.Staging.PayloadPath);
        Assert.Equal(0, await CountAsync(database, "media_assets"));
    }

    [Fact]
    public async Task Staging_association_mismatch_does_not_replace_first_facts()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            Guid.NewGuid());
        await store.PrepareImportAsync(
            intent,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation first = Association(intent);
        await store.RecordStagingAssociationAsync(
            intent.ImportOperationId,
            first,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation different =
            first with
            {
                PayloadIdentity = new RootIdentity(
                    0x1234,
                    new string('9', 32)),
            };

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                store.RecordStagingAssociationAsync(
                    intent.ImportOperationId,
                    different,
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwareImportCode.OperationConflict, error.Code);
        SoftwareImportReceipt? current =
            await store.GetImportAsync(
                intent.ImportOperationId,
                TestContext.Current.CancellationToken);
        Assert.Equal(first.OperationId, current!.Staging!.OperationId);
        Assert.Equal(first.PayloadPath, current.Staging.PayloadPath);
    }

    [Fact]
    public async Task Target_binding_reserves_planned_path_without_creating_asset_or_moving()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            Guid.NewGuid());
        SoftwareStagingAssociation staging =
            await PrepareAndAssociateAsync(store, intent);
        SoftwarePublicationTargetBinding target =
            Target(staging, intent);

        PublicationTargetReceipt receipt =
            await store.RecordPublicationTargetAsync(
                intent.ImportOperationId,
                target,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareImportState.PublicationTargetBound,
            receipt.Operation.State);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Confirmed,
            receipt.CommitKnowledge);
        Assert.Null(receipt.Operation.Published);
        Assert.Equal(0, await CountAsync(database, "media_assets"));
        Assert.Equal(1, await CountAsync(
            database,
            "software_import_operations",
            "normalized_payload_relative_path IS NOT NULL"));
    }

    [Fact]
    public async Task Commit_writes_base_package_ordered_inventory_launch_and_receipt_once()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            Guid.NewGuid());
        SoftwareStagingAssociation staging =
            await PrepareAndAssociateAsync(store, intent);
        SoftwarePublicationTargetBinding target =
            Target(staging, intent);
        await store.RecordPublicationTargetAsync(
            intent.ImportOperationId,
            target,
            TestContext.Current.CancellationToken);
        SoftwarePublishedBinding published =
            Published(target);

        SoftwareImportReceipt first =
            await store.CommitPublishedAsync(
                intent.ImportOperationId,
                published,
                TestContext.Current.CancellationToken);
        SoftwareImportReceipt repeated =
            await store.CommitPublishedAsync(
                intent.ImportOperationId,
                published,
                TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareImportState.Committed, first.State);
        Assert.Equal(intent.ProposedPackageId, first.PackageId);
        Assert.Equal(intent.Fingerprint, first.IntentFingerprint);
        Assert.Equal(first.State, repeated.State);
        Assert.Equal(first.PackageId, repeated.PackageId);
        Assert.Equal(first.Package, repeated.Package);
        Assert.Equal(first.Published, repeated.Published);
        Assert.Equal(1, await CountAsync(database, "media_assets"));
        Assert.Equal(1, await CountAsync(database, "software_packages"));
        Assert.Equal(
            intent.Entries.Count,
            await CountAsync(database, "software_entries"));
        Assert.Equal(
            intent.LaunchEntries.Count,
            await CountAsync(database, "software_launch_entries"));

        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        MediaAssetRow asset = await context.MediaAssets
            .SingleAsync(
                item => item.Id == intent.ProposedPackageId,
                TestContext.Current.CancellationToken);
        Assert.Equal(MediaKind.Software, asset.MediaKind);
        Assert.Equal(LibraryStorageRoot.Software, asset.StorageRoot);
        Assert.Equal(
            target.PlannedPayloadRelativePath,
            asset.RelativePath);
        Assert.Equal(intent.Payload.PayloadSha256, asset.Sha256);

        SoftwarePackageEntryRow[] entries =
            await context.SoftwarePackageEntries
                .Where(item => item.AssetId == intent.ProposedPackageId)
                .OrderBy(item => item.RawOrdinal)
                .ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(
            intent.Entries.Select(item => item.RawOrdinal),
            entries.Select(item => item.RawOrdinal));
        Assert.Equal(
            intent.Entries.Select(item => item.RelativePath),
            entries.Select(item => item.RelativePath));
    }

    [Fact]
    public async Task Commit_failure_rolls_back_base_package_inventory_and_receipt()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = Store(database);
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            Guid.NewGuid());
        SoftwareStagingAssociation staging =
            await PrepareAndAssociateAsync(store, intent);
        SoftwarePublicationTargetBinding target =
            Target(staging, intent);
        await store.RecordPublicationTargetAsync(
            intent.ImportOperationId,
            target,
            TestContext.Current.CancellationToken);
        await database.ExecuteSqlAsync(
            """
            CREATE TRIGGER test_fail_software_commit
            BEFORE INSERT ON software_entries
            BEGIN
                SELECT RAISE(ABORT, 'test software commit failure');
            END
            """);

        SoftwareImportException error =
            await Assert.ThrowsAsync<SoftwareImportException>(() =>
                store.CommitPublishedAsync(
                    intent.ImportOperationId,
                    Published(target),
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwareImportCode.Failed, error.Code);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Unknown,
            error.CommitKnowledge);
        SoftwareImportReceipt? recovered =
            await store.GetImportAsync(
                intent.ImportOperationId,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            SoftwareImportState.PublicationTargetBound,
            recovered!.State);
        Assert.Equal(0, await CountAsync(database, "media_assets"));
        Assert.Equal(0, await CountAsync(database, "software_packages"));
        Assert.Equal(0, await CountAsync(database, "software_entries"));
        Assert.Equal(
            0,
            await CountAsync(
                database,
                "software_launch_entries"));
    }

    [Fact]
    public async Task Migration_backfills_library_storage_root_and_allows_cross_root_same_path()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAtMigrationAsync(
                "20261029213000_D3IngestLifecycleConfirmation");
        Guid libraryAssetId = Guid.NewGuid();
        DateTimeOffset created =
            new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);
        await database.ExecuteSqlAsync(
            $"""
            INSERT INTO media_assets
                (id, media_kind, actual_filename, relative_path,
                 normalized_relative_path, size, sha256, metadata_version,
                 created_at_utc, updated_at_utc)
            VALUES
                ('{libraryAssetId:D}', 'image', 'same.jpg', 'same/path.jpg',
                 'SAME/PATH.JPG', 1, '{new string('A', 64)}', 0,
                 '{created:O}', '{created:O}')
            """);

        await database.MigrateAsync();

        Assert.Equal(
            "library",
            await database.ScalarAsync<string>(
                "SELECT storage_root FROM media_assets WHERE id = $id",
                ("$id", libraryAssetId.ToString("D"))));
        Assert.Equal(
            0,
            await database.ScalarAsync<int>(
                """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'index'
                  AND name = 'IX_media_assets_normalized_relative_path'
                """));
        Guid softwareAssetId = Guid.NewGuid();
        await database.ExecuteSqlAsync(
            $"""
            INSERT INTO media_assets
                (id, media_kind, actual_filename, relative_path,
                 normalized_relative_path, storage_root, size, sha256,
                 metadata_version, created_at_utc, updated_at_utc)
            VALUES
                ('{softwareAssetId:D}', 'software', 'same.jpg',
                 'same/path.jpg', 'SAME/PATH.JPG', 'software', 1,
                 '{new string('B', 64)}', 0, '{created:O}', '{created:O}')
            """);
        Assert.Equal(
            2,
            await database.ScalarAsync<int>(
                "SELECT COUNT(*) FROM media_assets"));
    }

    private static EfSoftwareImportStore Store(
        TestMediaDatabase database) =>
        new(database.CreateContextFactory(), new Clock());

    private static async Task<SoftwareStagingAssociation>
        PrepareAndAssociateAsync(
            EfSoftwareImportStore store,
            SoftwareImportIntent intent)
    {
        await store.PrepareImportAsync(
            intent,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation association =
            Association(intent);
        await store.RecordStagingAssociationAsync(
            intent.ImportOperationId,
            association,
            TestContext.Current.CancellationToken);
        return association;
    }

    private static SoftwareImportIntent Intent(
        Guid importId,
        Guid packageId,
        string displayName = "Example package")
    {
        Guid fileShaA = Guid.Parse(
            "11111111-1111-1111-1111-111111111111");
        Guid fileShaB = Guid.Parse(
            "22222222-2222-2222-2222-222222222222");
        SoftwarePackageEntry[] entries =
        [
            new("bin", SoftwareEntryKind.Directory, 0),
            new(
                "bin/app.exe",
                SoftwareEntryKind.File,
                3,
                fileShaA.ToString("N").PadRight(64, 'A')),
            new(
                "readme.txt",
                SoftwareEntryKind.File,
                4,
                fileShaB.ToString("N").PadRight(64, 'B')),
        ];
        var source = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-software-source"),
            null,
            null,
            entries,
            totalFileBytes: 7,
            totalCompressedBytes: 0,
            inventorySha256: new string('C', 64));
        var request = new SoftwarePackageImportRequest(
            importId,
            source,
            displayName,
            [
                new SoftwareLaunchEntry(
                    "bin/app.exe",
                    ["--read-only"],
                    "bin")
            ]);
        return SoftwareImportIntent.Create(
            request,
            packageId);
    }

    private static SoftwareStagingAssociation Association(
        SoftwareImportIntent intent)
    {
        Guid operationId = Guid.NewGuid();
        string operationRoot = Path.Combine(
            Path.GetTempPath(),
            "tracefold-stage",
            operationId.ToString("N"));
        var rootIdentity = new RootIdentity(
            0x1234,
            new string('D', 32));
        var ancestor = new RootIdentity(
            0x1234,
            new string('E', 32));
        var payloadIdentity = new RootIdentity(
            0x1234,
            new string('F', 32));
        var root = new RootIdentitySnapshot(
            rootIdentity,
            operationRoot,
            [ancestor],
            ancestryVerified: true);
        return new(
            operationId,
            root,
            payloadIdentity,
            Path.Combine(operationRoot, "payload"),
            intent.Payload.Source,
            intent.Payload);
    }

    private static SoftwarePublicationTargetBinding Target(
        SoftwareStagingAssociation association,
        SoftwareImportIntent intent)
    {
        Guid publicationId = Guid.NewGuid();
        string container =
            ".tracefold-software-publication-"
            + publicationId.ToString("N");
        return new(
            association.OperationId,
            publicationId,
            new RootIdentity(0x1234, new string('A', 32)),
            association.PayloadIdentity,
            container,
            container + "/payload",
            intent.Payload.PayloadSha256,
            Now);
    }

    private static SoftwarePublishedBinding Published(
        SoftwarePublicationTargetBinding target) =>
        new(
            target,
            target.ExpectedPayloadIdentity,
            target.PlannedPayloadRelativePath,
            target.ObservedAtUtc.AddSeconds(1));

    private static Task<int> CountAsync(
        TestMediaDatabase database,
        string table,
        string? predicate = null)
    {
        string trustedTable = table switch
        {
            "media_assets" => "media_assets",
            "software_import_operations" =>
                "software_import_operations",
            "software_packages" => "software_packages",
            "software_entries" => "software_entries",
            "software_launch_entries" =>
                "software_launch_entries",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        return database.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM {trustedTable}"
            + (predicate is null ? string.Empty : $" WHERE {predicate}"));
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
