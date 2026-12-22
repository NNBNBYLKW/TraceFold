using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

/// <summary>
/// Isolated SQLite and owned temporary directories. No native publication,
/// installer execution, Host, or product process is exercised.
/// </summary>
public sealed class SoftwareCatalogConsumerTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 30, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Library_and_software_roots_can_hold_the_same_relative_path()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid libraryId = Guid.NewGuid();
        Guid softwareId = Guid.NewGuid();
        await using (MediaDesktopDbContext context =
                     database.CreateContextFactory().CreateDbContext())
        {
            context.MediaAssets.Add(Asset(
                libraryId,
                "same/path.bin",
                MediaKind.Image,
                LibraryStorageRoot.Library));
            context.MediaAssets.Add(Asset(
                softwareId,
                "same/path.bin",
                MediaKind.Software,
                LibraryStorageRoot.Software));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }
        var store = new EfLibraryQueryStore(
            database.CreateContextFactory());

        LibraryAssetDto library = Assert.Single(
            await store.SearchAsync(
                Query(LibraryMediaFilter.Image),
                TestContext.Current.CancellationToken));
        LibraryAssetDto software = Assert.Single(
            await store.SearchAsync(
                Query(LibraryMediaFilter.Software),
                TestContext.Current.CancellationToken));

        Assert.Equal(libraryId, library.Id);
        Assert.Equal(LibraryStorageRoot.Library, library.StorageRoot);
        Assert.Equal(LibraryAssetEntryKind.File, library.EntryKind);
        Assert.Equal(softwareId, software.Id);
        Assert.Equal(LibraryStorageRoot.Software, software.StorageRoot);
        Assert.Equal(
            LibraryAssetEntryKind.SoftwarePackage,
            software.EntryKind);
    }

    [Fact]
    public async Task Software_availability_verifies_complete_package_inventory()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory softwareRoot = TestDirectory.Create();
        Guid assetId = Guid.NewGuid();
        string relativePayload =
            ".tracefold-software-publication-"
            + Guid.NewGuid().ToString("N")
            + "/payload";
        string payload = Path.Combine(
            softwareRoot.Path,
            relativePayload.Replace(
                '/',
                Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.Combine(payload, "bin"));
        await File.WriteAllBytesAsync(
            Path.Combine(payload, "bin", "app.exe"),
            new byte[] { 1, 2, 3 },
            TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(
            Path.Combine(payload, "readme.txt"),
            new byte[] { 4, 5, 6, 7 },
            TestContext.Current.CancellationToken);
        await SeedSoftwarePackageAsync(
            database,
            assetId,
            relativePayload,
            payloadEntries:
            [
                ("bin", SoftwareEntryKind.Directory, 0L, null),
                (
                    "bin/app.exe",
                    SoftwareEntryKind.File,
                    3L,
                    new string('A', 64)),
                (
                    "readme.txt",
                    SoftwareEntryKind.File,
                    4L,
                    new string('B', 64)),
            ]);
        var probe = new LocalLibraryAvailabilityProbe(
            database.CreateContextFactory());
        LibraryAvailabilityEntry entry = new(
            relativePayload,
            LibraryAssetEntryKind.SoftwarePackage,
            LibraryStorageRoot.Software,
            assetId);

        IReadOnlyList<LibraryAssetAvailability> complete =
            await probe.ProbeStorageRootAsync(
                softwareRoot.Path,
                LibraryStorageRoot.Software,
                [entry],
                TestContext.Current.CancellationToken);
        Assert.Equal(
            LibraryAssetAvailability.Available,
            Assert.Single(complete));

        File.Delete(Path.Combine(payload, "readme.txt"));
        IReadOnlyList<LibraryAssetAvailability> changed =
            await probe.ProbeStorageRootAsync(
                softwareRoot.Path,
                LibraryStorageRoot.Software,
                [entry],
                TestContext.Current.CancellationToken);
        Assert.Equal(
            LibraryAssetAvailability.Unknown,
            Assert.Single(changed));

        Directory.Delete(payload, recursive: true);
        IReadOnlyList<LibraryAssetAvailability> missing =
            await probe.ProbeStorageRootAsync(
                softwareRoot.Path,
                LibraryStorageRoot.Software,
                [entry],
                TestContext.Current.CancellationToken);
        Assert.Equal(
            LibraryAssetAvailability.ConfirmedMissing,
            Assert.Single(missing));
    }

    [Fact]
    public async Task Legacy_missing_removal_rejects_software_at_store_boundary()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new LocalLibraryAvailabilityProbe());

        LibraryRemoveMissingResult result =
            await store.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    Guid.NewGuid(),
                    ExpectedMetadataVersion: 0,
                    ExpectedLifecycleVersion: 1,
                    ExpectedLibraryDirectory:
                        Path.GetTempPath(),
                    ExpectedRelativePath: "same/path.bin",
                    ExpectedStorageRoot:
                        LibraryStorageRoot.Software),
                TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.UnsupportedStorage,
            result.ErrorCode);
    }

    private static LibraryQuery Query(LibraryMediaFilter media) =>
        LibraryQuery.Create(
            null,
            media,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending);

    private static MediaAssetRow Asset(
        Guid id,
        string relativePath,
        MediaKind mediaKind,
        LibraryStorageRoot storageRoot) => new()
    {
        Id = id,
        MediaKind = mediaKind,
        ActualFilename = Path.GetFileName(relativePath),
        RelativePath = relativePath,
        NormalizedRelativePath = relativePath.ToUpperInvariant(),
        StorageRoot = storageRoot,
        DisplayName = null,
        Size = 1,
        Sha256 = new string('C', 64),
        MetadataVersion = 0,
        LifecycleState = LibraryLifecycleState.Active,
        LifecycleVersion = 1,
        CreatedAtUtc = Now,
        UpdatedAtUtc = Now,
    };

    private static async Task SeedSoftwarePackageAsync(
        TestMediaDatabase database,
        Guid assetId,
        string relativePayload,
        IReadOnlyList<(
            string Path,
            SoftwareEntryKind Kind,
            long Length,
            string? Sha256)> payloadEntries)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        MediaAssetRow asset = Asset(
            assetId,
            relativePayload,
            MediaKind.Software,
            LibraryStorageRoot.Software);
        Guid importOperationId = Guid.NewGuid();
        var package = new SoftwarePackageRow
        {
            AssetId = assetId,
            ImportOperationId = importOperationId,
            StageOperationId = Guid.NewGuid(),
            PublicationId = Guid.NewGuid(),
            SourceKind = SoftwarePackageSourceKind.Directory,
            SourceFullPath = Path.Combine(
                Path.GetTempPath(),
                "software-source"),
            SourceLength = null,
            SourceSha256 = null,
            SourceInventorySha256 = new string('D', 64),
            TotalCompressedBytes = 0,
            RelativePayloadPath = relativePayload,
            NormalizedRelativePath =
                relativePayload.ToUpperInvariant(),
            PayloadSha256 = new string('E', 64),
            PayloadVersion = 1,
            TotalFileBytes = 7,
            FileCount = 2,
            DirectoryCount = 1,
            ContainerVolumeSerialNumber = "0000000000001234",
            ContainerFileId = new string('1', 32),
            TargetPayloadVolumeSerialNumber = "0000000000001234",
            TargetPayloadFileId = new string('2', 32),
            PublishedAtUtc = Now,
            Asset = asset,
        };
        context.SoftwareImportOperations.Add(
            new SoftwareImportOperationRow
            {
                ImportOperationId = importOperationId,
                PackageId = assetId,
                IntentFingerprint = new string('D', 64),
                IntentJson = "{}",
                State = SoftwareImportState.Committed,
                CommitKnowledge =
                    SoftwareImportCommitKnowledge.Confirmed,
                PayloadVersion = 1,
                SourceCleanupState =
                    SoftwareSourceCleanupState.Kept,
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now,
                CommittedAtUtc = Now,
            });
        for (int ordinal = 0; ordinal < payloadEntries.Count; ordinal++)
        {
            var entry = payloadEntries[ordinal];
            package.Entries.Add(new()
            {
                AssetId = assetId,
                RawOrdinal = ordinal,
                RelativePath = entry.Path,
                CollisionKey = entry.Path.Normalize(
                        System.Text.NormalizationForm.FormC)
                    .ToUpperInvariant(),
                Kind = entry.Kind,
                Length = entry.Length,
                Sha256 = entry.Sha256,
            });
        }
        context.MediaAssets.Add(asset);
        context.SoftwarePackages.Add(package);
        await context.SaveChangesAsync(
            TestContext.Current.CancellationToken);
    }
}
