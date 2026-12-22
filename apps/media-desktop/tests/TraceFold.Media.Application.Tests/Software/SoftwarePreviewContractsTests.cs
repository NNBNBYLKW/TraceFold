using System.Collections.ObjectModel;
using TraceFold.Media.Application.Software;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software;

public sealed class SoftwarePreviewContractsTests
{
    private const string FileSha =
        "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    [Fact]
    public void Default_limits_are_bounded_and_validate_without_io()
    {
        var limits = new SoftwarePreviewLimits();

        Assert.Equal(65534, limits.MaximumEntries);
        Assert.Equal(16384, limits.MaximumDirectories);
        Assert.Equal(2L * 1024 * 1024 * 1024, limits.MaximumArchiveBytes);
        Assert.Equal(32 * 1024 * 1024, limits.MaximumCentralDirectoryBytes);
        Assert.Equal(4096, limits.MaximumMemberNameBytes);
        Assert.Equal(32767, limits.MaximumRelativePathBytes);
        Assert.Equal(64, limits.MaximumDepth);
        Assert.Equal(1024L * 1024 * 1024, limits.MaximumSingleFileBytes);
        Assert.Equal(4L * 1024 * 1024 * 1024, limits.MaximumTotalFileBytes);
        Assert.Equal(1000, limits.MaximumCompressionRatio);
        limits.Validate();
    }

    [Fact]
    public void Limit_validation_accepts_all_documented_lower_boundaries()
    {
        var limits = new SoftwarePreviewLimits
        {
            MaximumEntries = 1,
            MaximumDirectories = 0,
            MaximumArchiveBytes = 22,
            MaximumCentralDirectoryBytes = 46,
            MaximumMemberNameBytes = 1,
            MaximumRelativePathBytes = 1,
            MaximumDepth = 1,
            MaximumSingleFileBytes = 0,
            MaximumTotalFileBytes = 0,
            MaximumCompressionRatio = 1
        };

        limits.Validate();
    }

    [Fact]
    public void Limit_validation_rejects_each_out_of_range_field_with_stable_code()
    {
        SoftwarePreviewLimits[] invalid =
        [
            new() { MaximumEntries = 0 },
            new() { MaximumEntries = 65535 },
            new() { MaximumDirectories = -1 },
            new() { MaximumDirectories = 65535 },
            new() { MaximumArchiveBytes = 21 },
            new() { MaximumArchiveBytes = (long)uint.MaxValue + 1 },
            new() { MaximumCentralDirectoryBytes = 45 },
            new() { MaximumCentralDirectoryBytes = (64 * 1024 * 1024) + 1 },
            new() { MaximumMemberNameBytes = 0 },
            new() { MaximumMemberNameBytes = 65536 },
            new() { MaximumRelativePathBytes = 0 },
            new() { MaximumRelativePathBytes = 32768 },
            new() { MaximumDepth = 0 },
            new() { MaximumDepth = 129 },
            new() { MaximumSingleFileBytes = -1 },
            new() { MaximumSingleFileBytes = 2, MaximumTotalFileBytes = 1 },
            new() { MaximumCompressionRatio = 0 }
        ];

        foreach (SoftwarePreviewLimits limits in invalid)
        {
            SoftwarePreviewException error =
                Assert.Throws<SoftwarePreviewException>(() => limits.Validate());
            Assert.Equal(SoftwarePreviewErrorCode.InvalidRequest, error.Code);
        }
    }

    [Fact]
    public void Request_construction_does_not_touch_the_source_path()
    {
        string source = Path.Combine(
            Path.GetTempPath(),
            "tracefold-software-preview-not-created-" + Guid.NewGuid().ToString("N"));
        Assert.False(File.Exists(source));
        Assert.False(Directory.Exists(source));

        var request = new SoftwarePreviewRequest(
            source,
            SoftwarePackageSourceKind.ZipArchive);

        Assert.Equal(source, request.FullPath);
        Assert.Equal(SoftwarePackageSourceKind.ZipArchive, request.SourceKind);
        Assert.NotNull(request.Limits);
        Assert.False(File.Exists(source));
        Assert.False(Directory.Exists(source));
    }

    [Fact]
    public void Files_require_sha_and_directory_entries_cannot_carry_file_facts()
    {
        var file = new SoftwarePackageEntry(
            "bin/tool.exe",
            SoftwareEntryKind.File,
            12,
            FileSha.ToLowerInvariant(),
            compressedLength: 7,
            crc32: 0x12345678,
            zipDosLastWrite: 0x00210021);
        var directory = new SoftwarePackageEntry(
            "empty",
            SoftwareEntryKind.Directory,
            0);
        var zipDirectory = new SoftwarePackageEntry(
            "zip-empty",
            SoftwareEntryKind.Directory,
            0,
            zipDosLastWrite: 0x00210021);

        Assert.Equal(FileSha, file.Sha256);
        Assert.Equal(SoftwareEntryKind.Directory, directory.Kind);
        Assert.NotNull(zipDirectory.ZipDosLastWrite);
        Assert.Equal(0x00210021U, zipDirectory.ZipDosLastWrite.Value);
        Assert.Throws<SoftwarePreviewException>(() =>
            new SoftwarePackageEntry(
                "file.bin",
                SoftwareEntryKind.File,
                1));
        Assert.Throws<SoftwarePreviewException>(() =>
            new SoftwarePackageEntry(
                "dir",
                SoftwareEntryKind.Directory,
                0,
                FileSha));
        Assert.Throws<SoftwarePreviewException>(() =>
            new SoftwarePackageEntry(
                "dir",
                SoftwareEntryKind.Directory,
                0,
                compressedLength: 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/absolute")]
    [InlineData("C:/absolute")]
    [InlineData("a//b")]
    [InlineData("a/./b")]
    [InlineData("a/../b")]
    [InlineData("a/b/")]
    [InlineData("a\\b")]
    public void Entry_paths_must_be_canonical_package_relative_slash_paths(
        string relativePath)
    {
        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() =>
                new SoftwarePackageEntry(
                    relativePath,
                    SoftwareEntryKind.File,
                    1,
                    FileSha));

        Assert.Equal(SoftwarePreviewErrorCode.MemberPathInvalid, error.Code);
    }

    [Fact]
    public void Preview_sorts_only_by_accepting_and_preserving_ordinal_order()
    {
        SoftwarePackageEntry[] entries =
        [
            new("a.txt", SoftwareEntryKind.File, 1, FileSha),
            new("b", SoftwareEntryKind.Directory, 0),
            new("b/c.txt", SoftwareEntryKind.File, 2, FileSha)
        ];

        var preview = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "tracefold-software-folder"),
            null,
            null,
            entries,
            totalFileBytes: 3,
            totalCompressedBytes: 0,
            inventorySha256: FileSha.ToLowerInvariant());

        Assert.Equal(entries, preview.Entries);
        Assert.Equal(2, preview.FileCount);
        Assert.Equal(1, preview.DirectoryCount);
        Assert.Equal(FileSha, preview.InventorySha256);
        Assert.IsType<ReadOnlyCollection<SoftwarePackageEntry>>(preview.Entries);
        Assert.IsAssignableFrom<IList<SoftwarePackageEntry>>(preview.Entries);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<SoftwarePackageEntry>)preview.Entries).Add(entries[0]));
    }

    [Fact]
    public void Preview_rejects_unsorted_and_case_ambiguous_entry_sets()
    {
        SoftwarePackageEntry first =
            new("a.txt", SoftwareEntryKind.File, 1, FileSha);
        SoftwarePackageEntry second =
            new("b.txt", SoftwareEntryKind.File, 1, FileSha);

        SoftwarePreviewException unsorted =
            Assert.Throws<SoftwarePreviewException>(() => CreatePreview(
                [second, first]));
        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, unsorted.Code);

        SoftwarePreviewException duplicate =
            Assert.Throws<SoftwarePreviewException>(() => CreatePreview(
                [
                    new("A.TXT", SoftwareEntryKind.File, 1, FileSha),
                    first
                ]));
        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, duplicate.Code);
    }

    [Fact]
    public void Empty_preview_is_a_complete_zero_entry_observation()
    {
        var preview = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "tracefold-empty-software-folder"),
            null,
            null,
            Array.Empty<SoftwarePackageEntry>(),
            totalFileBytes: 0,
            totalCompressedBytes: 0,
            inventorySha256: FileSha);

        Assert.Empty(preview.Entries);
        Assert.Equal(0, preview.FileCount);
        Assert.Equal(0, preview.DirectoryCount);
    }

    [Fact]
    public void Preview_rejects_totals_that_do_not_match_entries()
    {
        SoftwarePackageEntry file =
            new("a.bin", SoftwareEntryKind.File, 5, FileSha);

        SoftwarePreviewException fileBytes =
            Assert.Throws<SoftwarePreviewException>(() => CreatePreview(
                [file],
                totalFileBytes: 6));
        Assert.Equal(SoftwarePreviewErrorCode.InvalidRequest, fileBytes.Code);

        SoftwarePackageEntry compressedFile =
            new(
                "a.bin",
                SoftwareEntryKind.File,
                5,
                FileSha,
                compressedLength: 2,
                crc32: 0,
                zipDosLastWrite: 0);
        SoftwarePreviewException compressedBytes =
            Assert.Throws<SoftwarePreviewException>(() =>
                new SoftwarePackagePreview(
                    SoftwarePackageSourceKind.ZipArchive,
                    Path.Combine(Path.GetTempPath(), "package.zip"),
                    9,
                    FileSha,
                    [compressedFile],
                    totalFileBytes: 5,
                    totalCompressedBytes: 3,
                    inventorySha256: FileSha));
        Assert.Equal(SoftwarePreviewErrorCode.InvalidRequest, compressedBytes.Code);
    }

    [Fact]
    public void Source_shape_distinguishes_zip_identity_from_folder_inventory()
    {
        SoftwarePackageEntry file =
            new("a.bin", SoftwareEntryKind.File, 1, FileSha);

        SoftwarePreviewException zipWithoutSource =
            Assert.Throws<SoftwarePreviewException>(() =>
                new SoftwarePackagePreview(
                    SoftwarePackageSourceKind.ZipArchive,
                    Path.Combine(Path.GetTempPath(), "package.zip"),
                    null,
                    null,
                    [file],
                    1,
                    1,
                    FileSha));
        Assert.Equal(
            SoftwarePreviewErrorCode.InvalidRequest,
            zipWithoutSource.Code);

        SoftwarePreviewException folderWithArchiveIdentity =
            Assert.Throws<SoftwarePreviewException>(() =>
                new SoftwarePackagePreview(
                    SoftwarePackageSourceKind.Directory,
                    Path.Combine(Path.GetTempPath(), "package"),
                    1,
                    FileSha,
                    [file],
                    1,
                    0,
                    FileSha));
        Assert.Equal(
            SoftwarePreviewErrorCode.InvalidRequest,
            folderWithArchiveIdentity.Code);
    }

    private static SoftwarePackagePreview CreatePreview(
        IReadOnlyList<SoftwarePackageEntry> entries,
        long? totalFileBytes = null)
    {
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "tracefold-software-folder"),
            null,
            null,
            entries,
            totalFileBytes ?? entries
                .Where(item => item.Kind == SoftwareEntryKind.File)
                .Sum(item => item.Length),
            0,
            FileSha);
    }
}
