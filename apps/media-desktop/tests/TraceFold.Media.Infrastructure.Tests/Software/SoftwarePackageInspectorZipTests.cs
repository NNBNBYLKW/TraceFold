using System.Security.Cryptography;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

public sealed class SoftwarePackageInspectorZipTests
{
    [Fact]
    public async Task Zip_inventory_hashes_each_member_and_reports_archive_identity()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Path,
                SoftwarePackageSourceKind.ZipArchive),
            TestContext.Current.CancellationToken);

        Assert.Equal(SoftwarePackageSourceKind.ZipArchive, preview.SourceKind);
        Assert.Equal(Path.GetFullPath(fixture.Path), preview.SourceFullPath);
        Assert.Equal(new FileInfo(fixture.Path).Length, preview.SourceLength);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(
                File.ReadAllBytes(fixture.Path))),
            preview.SourceSha256);
        Assert.Equal(4, preview.FileCount);
        Assert.Equal(1, preview.DirectoryCount);
        Assert.Equal(
            [
                "assets/sample.png",
                "empty",
                "library.dll",
                "nested/deeper/values.dat",
                "tool.exe"
            ],
            preview.Entries.Select(item => item.RelativePath));
        Assert.Equal(
            preview.Entries
                .Where(item => item.Kind == SoftwareEntryKind.File)
                .Sum(item => item.CompressedLength!.Value),
            preview.TotalCompressedBytes);
        Assert.Equal(
            preview.Entries
                .Where(item => item.Kind == SoftwareEntryKind.File)
                .Sum(item => item.Length),
            preview.TotalFileBytes);
        Assert.Matches("^[0-9A-F]{64}$", preview.InventorySha256);
        AssertZipEntry(
            preview,
            "tool.exe",
            SoftwarePreviewFixtures.ExecutableBytes);
        AssertZipEntry(
            preview,
            "library.dll",
            SoftwarePreviewFixtures.LibraryBytes);
        AssertZipEntry(
            preview,
            "assets/sample.png",
            SoftwarePreviewFixtures.PngBytes);
        AssertZipEntry(
            preview,
            "nested/deeper/values.dat",
            SoftwarePreviewFixtures.DataBytes);
        SoftwarePackageEntry emptyDirectory = Assert.Single(
            preview.Entries,
            item => item.Kind == SoftwareEntryKind.Directory
                && item.RelativePath == "empty");
        Assert.Equal(0, emptyDirectory.Length);
        Assert.Null(emptyDirectory.Sha256);
        Assert.Null(emptyDirectory.CompressedLength);
        Assert.Null(emptyDirectory.Crc32);
        Assert.NotNull(emptyDirectory.ZipDosLastWrite);
        Assert.Null(emptyDirectory.LastWriteTimeUtc);
    }

    [Fact]
    public async Task Zip_inventory_is_deterministic_independent_of_archive_entry_order()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture firstPath =
            SoftwarePreviewFixtures.CreateZipPackage(
                testRoot,
                "first.zip",
                reverseOrder: false);
        ZipFixture secondPath =
            SoftwarePreviewFixtures.CreateZipPackage(
                testRoot,
                "second.zip",
                reverseOrder: true);
        var inspector = new SoftwarePackageInspector();

        SoftwarePackagePreview first = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                firstPath.Path,
                SoftwarePackageSourceKind.ZipArchive),
            TestContext.Current.CancellationToken);
        SoftwarePackagePreview second = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                secondPath.Path,
                SoftwarePackageSourceKind.ZipArchive),
            TestContext.Current.CancellationToken);

        Assert.Equal(first.InventorySha256, second.InventorySha256);
        Assert.Equal(
            first.Entries.Select(ProjectEntry),
            second.Entries.Select(ProjectEntry));
    }

    [Fact]
    public async Task Empty_zip_is_a_complete_zero_entry_observation()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateEmptyZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Path,
                SoftwarePackageSourceKind.ZipArchive),
            TestContext.Current.CancellationToken);

        Assert.Empty(preview.Entries);
        Assert.Equal(0, preview.FileCount);
        Assert.Equal(0, preview.DirectoryCount);
        Assert.Equal(0, preview.TotalFileBytes);
        Assert.Equal(0, preview.TotalCompressedBytes);
        Assert.Matches("^[0-9A-F]{64}$", preview.InventorySha256);
    }

    [Fact]
    public async Task Zip_with_only_an_explicit_empty_directory_preserves_that_directory()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryOnlyZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Path,
                SoftwarePackageSourceKind.ZipArchive),
            TestContext.Current.CancellationToken);

        SoftwarePackageEntry directory = Assert.Single(preview.Entries);
        Assert.Equal("empty", directory.RelativePath);
        Assert.Equal(SoftwareEntryKind.Directory, directory.Kind);
        Assert.NotNull(directory.ZipDosLastWrite);
        Assert.Null(directory.LastWriteTimeUtc);
        Assert.Equal(0, preview.FileCount);
        Assert.Equal(1, preview.DirectoryCount);
        Assert.Equal(0, preview.TotalFileBytes);
        Assert.Equal(0, preview.TotalCompressedBytes);
        Assert.Matches("^[0-9A-F]{64}$", preview.InventorySha256);
    }

    [Fact]
    public async Task Zero_and_one_byte_zip_members_are_valid_under_matching_budgets()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateSmallFileZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();
        var request = new SoftwarePreviewRequest(
            fixture.Path,
            SoftwarePackageSourceKind.ZipArchive)
        {
            Limits = new SoftwarePreviewLimits
            {
                MaximumEntries = 2,
                MaximumDirectories = 0,
                MaximumSingleFileBytes = 1,
                MaximumTotalFileBytes = 1
            }
        };

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, preview.FileCount);
        Assert.Equal(1, preview.TotalFileBytes);
        Assert.Equal(
            SoftwarePreviewFixtures.Sha256Hex(Array.Empty<byte>()),
            Assert.Single(
                preview.Entries,
                item => item.RelativePath == "empty.bin").Sha256);
        Assert.Equal(
            SoftwarePreviewFixtures.Sha256Hex(new byte[] { 1 }),
            Assert.Single(
                preview.Entries,
                item => item.RelativePath == "tiny.bin").Sha256);
    }

    [Fact]
    public async Task Zip_inspection_does_not_extract_or_create_side_files()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateZipPackage(testRoot);
        string[] before = SoftwarePreviewFixtures.SnapshotTree(testRoot);
        var inspector = new SoftwarePackageInspector();

        await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Path,
                SoftwarePackageSourceKind.ZipArchive),
            TestContext.Current.CancellationToken);

        Assert.Equal(before, SoftwarePreviewFixtures.SnapshotTree(testRoot));
    }

    [Fact]
    public async Task Cancellation_is_observed_before_archive_open()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            inspector.InspectAsync(
                new SoftwarePreviewRequest(
                    fixture.Path,
                    SoftwarePackageSourceKind.ZipArchive),
                source.Token));
    }

    [Fact]
    public async Task Unsafe_and_ambiguous_zip_members_fail_without_partial_preview()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        UnsafeZipSet files =
            SoftwarePreviewFixtures.CreateUnsafeZipSet(testRoot);
        var inspector = new SoftwarePackageInspector();

        await AssertCode(
            inspector,
            files.CaseDuplicate,
            SoftwarePreviewErrorCode.MemberAmbiguous);
        await AssertCode(
            inspector,
            files.Traversal,
            SoftwarePreviewErrorCode.MemberPathInvalid);
        await AssertCode(
            inspector,
            files.LeadingRoot,
            SoftwarePreviewErrorCode.MemberPathInvalid);
        await AssertCode(
            inspector,
            files.Backslash,
            SoftwarePreviewErrorCode.MemberPathInvalid);
        await AssertCode(
            inspector,
            files.AlternateDataStream,
            SoftwarePreviewErrorCode.MemberPathInvalid);
        await AssertCode(
            inspector,
            files.WindowsInvalid,
            SoftwarePreviewErrorCode.MemberPathInvalid);
        await AssertCode(
            inspector,
            SoftwarePreviewFixtures.CreateSymlinkAttributeZip(testRoot),
            SoftwarePreviewErrorCode.MemberPathInvalid);
        await AssertCode(
            inspector,
            files.Truncated,
            SoftwarePreviewErrorCode.PackageInvalid);
    }

    [Fact]
    public async Task Package_and_member_limits_fail_closed()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        foreach (SoftwarePreviewLimits limits in new[]
                 {
                     new SoftwarePreviewLimits { MaximumEntries = 1 },
                     new SoftwarePreviewLimits { MaximumDirectories = 0 },
                     new SoftwarePreviewLimits { MaximumArchiveBytes = 22 },
                     new SoftwarePreviewLimits
                     {
                         MaximumCentralDirectoryBytes = 46
                     },
                     new SoftwarePreviewLimits { MaximumSingleFileBytes = 4 },
                     new SoftwarePreviewLimits
                     {
                         MaximumSingleFileBytes = 4,
                         MaximumTotalFileBytes = 4
                     },
                     new SoftwarePreviewLimits { MaximumDepth = 1 },
                     new SoftwarePreviewLimits { MaximumMemberNameBytes = 4 },
                     new SoftwarePreviewLimits { MaximumRelativePathBytes = 4 }
                 })
        {
            SoftwarePreviewException error =
                await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                    inspector.InspectAsync(
                        new SoftwarePreviewRequest(
                            fixture.Path,
                            SoftwarePackageSourceKind.ZipArchive)
                        {
                            Limits = limits
                        },
                        TestContext.Current.CancellationToken));
            Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
        }
    }

    [Fact]
    public async Task Compression_ratio_budget_is_enforced_for_highly_compressible_member()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        string path =
            SoftwarePreviewFixtures.CreateCompressedRatioZip(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePreviewException error =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                inspector.InspectAsync(
                    new SoftwarePreviewRequest(
                        path,
                        SoftwarePackageSourceKind.ZipArchive)
                    {
                        Limits = new SoftwarePreviewLimits
                        {
                            MaximumCompressionRatio = 2
                        }
                    },
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
    }

    [Fact]
    public async Task Zip_path_rejects_directory_source()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        ZipFixture fixture =
            SoftwarePreviewFixtures.CreateZipPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePreviewException error =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                inspector.InspectAsync(
                    new SoftwarePreviewRequest(
                        fixture.Path,
                        SoftwarePackageSourceKind.Directory),
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwarePreviewErrorCode.InvalidRequest, error.Code);
    }

    private static async Task AssertCode(
        SoftwarePackageInspector inspector,
        string path,
        string expectedCode)
    {
        SoftwarePreviewException error =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                inspector.InspectAsync(
                    new SoftwarePreviewRequest(
                        path,
                        SoftwarePackageSourceKind.ZipArchive),
                    TestContext.Current.CancellationToken));
        Assert.Equal(expectedCode, error.Code);
    }

    private static void AssertZipEntry(
        SoftwarePackagePreview preview,
        string relativePath,
        byte[] bytes)
    {
        SoftwarePackageEntry entry = Assert.Single(
            preview.Entries,
            item => item.RelativePath == relativePath);
        Assert.Equal(SoftwareEntryKind.File, entry.Kind);
        Assert.Equal(bytes.LongLength, entry.Length);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(bytes)),
            entry.Sha256);
        Assert.NotNull(entry.CompressedLength);
        Assert.NotNull(entry.Crc32);
        Assert.NotNull(entry.ZipDosLastWrite);
        Assert.Null(entry.LastWriteTimeUtc);
    }

    private static string ProjectEntry(SoftwarePackageEntry entry) =>
        $"{entry.RelativePath}|{entry.Kind}|{entry.Length}|{entry.Sha256}";
}
