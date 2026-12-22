using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

/// <summary>
/// Owned SQLite definitions only. These do not launch software, read package
/// payloads, acquire roots, or exercise a Host/UI.
/// </summary>
public sealed class SoftwareLaunchCatalogReaderTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 30, 19, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Committed_package_projects_raw_manifest_and_launch_order()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        (SoftwareImportIntent intent, SoftwareImportReceipt receipt) =
            await SeedCommittedAsync(
                database,
                withLaunchEntries: true);
        var reader = new EfSoftwareLaunchCatalogReader(
            database.CreateContextFactory());

        SoftwareLaunchCatalogSnapshot snapshot =
            Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                await reader.ReadAsync(
                    receipt.PackageId,
                    receipt.PackageId,
                    TestContext.Current.CancellationToken));

        Assert.Equal(receipt.PackageId, snapshot.PackageId);
        Assert.Equal(receipt.PackageId, snapshot.MediaAssetId);
        Assert.True(snapshot.IsActive);
        Assert.Equal(0L, snapshot.MetadataVersion);
        Assert.Equal(1L, snapshot.LifecycleVersion);
        Assert.Equal(receipt.ImportOperationId,
            snapshot.ImportOperationId);
        Assert.Equal(receipt.Package!.PublicationId,
            snapshot.PublicationId);
        Assert.Equal(receipt.Package.RelativePayloadPath,
            snapshot.RelativePayloadPath);
        Assert.Equal(receipt.Package.PayloadVersion,
            snapshot.PayloadVersion);
        Assert.Equal(intent.Fingerprint,
            snapshot.IntentFingerprint);
        Assert.Equal(intent.Payload.PayloadSha256,
            snapshot.PayloadSha256);
        Assert.Equal(
            intent.Entries.Select(item => (
                item.RawOrdinal,
                item.RelativePath,
                item.Kind,
                item.Length,
                item.Sha256)),
            snapshot.Manifest.Select(item => (
                item.RawOrdinal,
                item.RelativePath,
                item.Kind,
                item.Length,
                item.Sha256)));
        SoftwareLaunchCatalogEntry launch =
            Assert.Single(snapshot.LaunchEntries);
        Assert.Equal(0, launch.Ordinal);
        Assert.Equal("bin/app.exe", launch.RelativeFile);
        Assert.Equal(
            new[] { "--read-only", "two words" },
            launch.Arguments);
        Assert.Equal("bin", launch.RelativeWorkingDirectory);
    }

    [Fact]
    public async Task Missing_package_is_null_and_nonmatching_identity_is_typed()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var reader = new EfSoftwareLaunchCatalogReader(
            database.CreateContextFactory());
        Guid missing = Guid.NewGuid();

        Assert.Null(await reader.ReadAsync(
            missing,
            missing,
            TestContext.Current.CancellationToken));
        SoftwareLaunchException identity =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                async () => await reader.ReadAsync(
                    missing,
                    Guid.NewGuid(),
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            SoftwareLaunchErrorCode.IdentityMismatch,
            identity.Code);
    }

    [Fact]
    public async Task Inactive_asset_is_observed_without_becoming_launch_ready()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        (_, SoftwareImportReceipt receipt) =
            await SeedCommittedAsync(
                database,
                withLaunchEntries: true);
        await using (MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext())
        {
            MediaAssetRow asset = await context.MediaAssets
                .SingleAsync(
                    item => item.Id == receipt.PackageId,
                    TestContext.Current.CancellationToken);
            asset.LifecycleState =
                LibraryLifecycleState.Archived;
            asset.LifecycleVersion++;
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }
        var reader = new EfSoftwareLaunchCatalogReader(
            database.CreateContextFactory());

        SoftwareLaunchCatalogSnapshot? snapshot =
            await reader.ReadAsync(
                receipt.PackageId,
                receipt.PackageId,
                TestContext.Current.CancellationToken);

        Assert.NotNull(snapshot);
        Assert.False(snapshot.IsActive);
        SoftwareLaunchException error =
            Assert.Throws<SoftwareLaunchException>(() =>
                SoftwareLaunchPlanner.Create(
                    snapshot,
                    new SoftwareLaunchPlanRequest(
                        snapshot.PackageId,
                        snapshot.MediaAssetId,
                        snapshot.MetadataVersion,
                        snapshot.LifecycleVersion,
                        0)));
        Assert.Equal(SoftwareLaunchErrorCode.Inactive, error.Code);
    }

    [Fact]
    public async Task Noncommitted_import_ledger_is_a_typed_manifest_failure()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        (_, SoftwareImportReceipt receipt) =
            await SeedCommittedAsync(
                database,
                withLaunchEntries: true);
        await using (MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext())
        {
            SoftwareImportOperationRow import =
                await context.SoftwareImportOperations.SingleAsync(
                    item => item.ImportOperationId
                        == receipt.ImportOperationId,
                    TestContext.Current.CancellationToken);
            import.State = SoftwareImportState.PublicationTargetBound;
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }
        var reader = new EfSoftwareLaunchCatalogReader(
            database.CreateContextFactory());

        SoftwareLaunchException error =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                async () => await reader.ReadAsync(
                    receipt.PackageId,
                    receipt.PackageId,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SoftwareLaunchErrorCode.InvalidManifest,
            error.Code);
    }

    [Fact]
    public async Task Nonsoftware_asset_root_is_a_typed_manifest_failure()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        (_, SoftwareImportReceipt receipt) =
            await SeedCommittedAsync(
                database,
                withLaunchEntries: true);
        await using (MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext())
        {
            MediaAssetRow asset = await context.MediaAssets
                .SingleAsync(
                    item => item.Id == receipt.PackageId,
                    TestContext.Current.CancellationToken);
            asset.StorageRoot = LibraryStorageRoot.Library;
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }
        var reader = new EfSoftwareLaunchCatalogReader(
            database.CreateContextFactory());

        SoftwareLaunchException error =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                async () => await reader.ReadAsync(
                    receipt.PackageId,
                    receipt.PackageId,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SoftwareLaunchErrorCode.InvalidManifest,
            error.Code);
    }

    [Fact]
    public async Task Oversized_arguments_json_is_rejected_before_deserialization()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        (_, SoftwareImportReceipt receipt) =
            await SeedCommittedAsync(
                database,
                withLaunchEntries: true);
        await using (MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext())
        {
            SoftwareLaunchEntryRow launch =
                await context.SoftwareLaunchEntries.SingleAsync(
                    item => item.AssetId == receipt.PackageId,
                    TestContext.Current.CancellationToken);
            launch.ArgumentsJson = new string('x', 60_000);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }
        var reader = new EfSoftwareLaunchCatalogReader(
            database.CreateContextFactory());

        SoftwareLaunchException error =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                async () => await reader.ReadAsync(
                    receipt.PackageId,
                    receipt.PackageId,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SoftwareLaunchErrorCode.BudgetExceeded,
            error.Code);
    }

    [Fact]
    public async Task All_catalog_queries_share_one_read_transaction()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        (_, SoftwareImportReceipt receipt) =
            await SeedCommittedAsync(
                database,
                withLaunchEntries: true);
        var observer = new TransactionObserver();
        var options =
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    $"Data Source={database.DatabasePath};Pooling=False")
                .AddInterceptors(observer)
                .Options;
        var reader = new EfSoftwareLaunchCatalogReader(
            new InterceptedContextFactory(options));

        Assert.NotNull(await reader.ReadAsync(
            receipt.PackageId,
            receipt.PackageId,
            TestContext.Current.CancellationToken));

        Assert.True(observer.RelevantQueries >= 5);
        Assert.Single(observer.Connections);
        Assert.Single(observer.Transactions);
    }

    private static async Task<(
        SoftwareImportIntent Intent,
        SoftwareImportReceipt Receipt)> SeedCommittedAsync(
        TestMediaDatabase database,
        bool withLaunchEntries)
    {
        var store = new EfSoftwareImportStore(
            database.CreateContextFactory(),
            new Clock());
        SoftwareImportIntent intent =
            Intent(Guid.NewGuid(), Guid.NewGuid(),
                withLaunchEntries);
        await store.PrepareImportAsync(
            intent,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation association =
            Association(intent);
        await store.RecordStagingAssociationAsync(
            intent.ImportOperationId,
            association,
            TestContext.Current.CancellationToken);
        SoftwarePublicationTargetBinding target =
            Target(association, intent);
        await store.RecordPublicationTargetAsync(
            intent.ImportOperationId,
            target,
            TestContext.Current.CancellationToken);
        SoftwareImportReceipt receipt =
            await store.CommitPublishedAsync(
                intent.ImportOperationId,
                Published(target),
                TestContext.Current.CancellationToken);
        return (intent, receipt);
    }

    private static SoftwareImportIntent Intent(
        Guid importId,
        Guid packageId,
        bool withLaunchEntries)
    {
        string executableSha =
            new string('A', 64);
        string readmeSha =
            new string('B', 64);
        SoftwarePackageEntry[] entries =
        [
            new("bin", SoftwareEntryKind.Directory, 0),
            new("bin/app.exe", SoftwareEntryKind.File, 3,
                executableSha),
            new("readme.txt", SoftwareEntryKind.File, 4,
                readmeSha),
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
            "Example package",
            withLaunchEntries
                ?
                [
                    new SoftwareLaunchEntry(
                        "bin/app.exe",
                        ["--read-only", "two words"],
                        "bin")
                ]
                : []);
        return SoftwareImportIntent.Create(request, packageId);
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
            new RootIdentity(
                0x1234,
                new string('A', 32)),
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

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class InterceptedContextFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new MediaDesktopDbContext(options));
        }
    }

    private sealed class TransactionObserver : DbCommandInterceptor
    {
        public int RelevantQueries { get; private set; }
        public HashSet<DbConnection> Connections { get; } = [];
        public HashSet<DbTransaction> Transactions { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            string sql = command.CommandText;
            if (sql.Contains("software_packages",
                    StringComparison.OrdinalIgnoreCase)
                || sql.Contains("software_import_operations",
                    StringComparison.OrdinalIgnoreCase)
                || sql.Contains("software_entries",
                    StringComparison.OrdinalIgnoreCase)
                || sql.Contains("software_launch_entries",
                    StringComparison.OrdinalIgnoreCase))
            {
                RelevantQueries++;
                Assert.NotNull(command.Connection);
                Assert.NotNull(command.Transaction);
                Connections.Add(command.Connection!);
                Transactions.Add(command.Transaction!);
            }
            return base.ReaderExecutingAsync(
                command,
                eventData,
                result,
                cancellationToken);
        }
    }
}
