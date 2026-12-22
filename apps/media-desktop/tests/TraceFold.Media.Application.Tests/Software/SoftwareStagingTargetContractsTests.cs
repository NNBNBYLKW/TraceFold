using System.Text;
using TraceFold.Media.Application.Software;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software;

public sealed class SoftwareStagingTargetContractsTests
{
    private const string ToolSha =
        "1111111111111111111111111111111111111111111111111111111111111111";
    private const string LibrarySha =
        "2222222222222222222222222222222222222222222222222222222222222222";
    private const string ImageSha =
        "3333333333333333333333333333333333333333333333333333333333333333";
    private const string DataSha =
        "4444444444444444444444444444444444444444444444444444444444444444";
    private const string EmptyFileSha =
        "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";
    private const string ZipSha =
        "5555555555555555555555555555555555555555555555555555555555555555";
    private const string ZipInventorySha =
        "6666666666666666666666666666666666666666666666666666666666666666";
    private const string DirectoryInventorySha =
        "7777777777777777777777777777777777777777777777777777777777777777";

    [Fact]
    public void Zip_preview_projects_to_complete_target_tree_with_implicit_parents()
    {
        SoftwarePackagePreview source = ZipPreview();

        SoftwareTargetPayload payload = SoftwareTargetPayloadPlanner.Create(
            source,
            new SoftwarePreviewLimits());

        Assert.Equal(4, payload.FileCount);
        Assert.Equal(4, payload.DirectoryCount);
        Assert.Equal(10, payload.TotalFileBytes);
        Assert.Equal(
            [
                "assets",
                "assets/sample.png",
                "empty",
                "library.dll",
                "nested",
                "nested/deeper",
                "nested/deeper/values.dat",
                "tool.exe"
            ],
            payload.Entries.Select(item => item.RelativePath));
        Assert.Equal(SoftwarePackageSourceKind.ZipArchive, payload.Source.SourceKind);
        Assert.Equal(ZipInventorySha, payload.Source.InventorySha256);
        Assert.Equal(source.SourceFullPath, payload.Source.SourceFullPath);
        Assert.Equal(source.SourceLength, payload.Source.SourceLength);
        Assert.Equal(source.SourceSha256, payload.Source.SourceSha256);
        Assert.Equal(
            SoftwareEntryKind.Directory,
            Assert.Single(payload.Entries, item => item.RelativePath == "assets").Kind);
        Assert.Equal(
            0,
            Assert.Single(payload.Entries, item => item.RelativePath == "assets").Length);
        Assert.Null(
            Assert.Single(payload.Entries, item => item.RelativePath == "assets").Sha256);
        Assert.Matches("^[0-9A-F]{64}$", payload.PayloadSha256);
        Assert.Equal(
            Path.Combine(Path.GetTempPath(), "software-source.zip"),
            payload.Source.SourceFullPath);
    }

    [Fact]
    public void Same_content_zip_and_folder_have_same_source_neutral_payload_but_distinct_source_identity()
    {
        SoftwareTargetPayload zip = SoftwareTargetPayloadPlanner.Create(
            ZipPreview(),
            new SoftwarePreviewLimits());
        SoftwareTargetPayload folder = SoftwareTargetPayloadPlanner.Create(
            FolderPreview(),
            new SoftwarePreviewLimits());

        Assert.Equal(zip.Entries, folder.Entries);
        Assert.Equal(zip.PayloadSha256, folder.PayloadSha256);
        Assert.Equal(zip.TotalFileBytes, folder.TotalFileBytes);
        Assert.Equal(zip.FileCount, folder.FileCount);
        Assert.Equal(zip.DirectoryCount, folder.DirectoryCount);
        Assert.NotEqual(zip.Source.SourceKind, folder.Source.SourceKind);
        Assert.NotEqual(zip.Source.InventorySha256, folder.Source.InventorySha256);
    }

    [Fact]
    public void Planner_preserves_raw_unicode_paths_and_rejects_normalization_collisions()
    {
        const string nfcPath = "caf\u00e9.bin";
        const string nfdPath = "cafe\u0301.bin";
        Assert.Equal(nfcPath, nfdPath.Normalize(NormalizationForm.FormC));
        Assert.NotEqual(nfcPath, nfdPath);

        SoftwareTargetPayload nfd = SoftwareTargetPayloadPlanner.Create(
            DirectoryPreview(
                [new(nfdPath, SoftwareEntryKind.File, 1, ToolSha)]),
            new SoftwarePreviewLimits());
        SoftwareTargetPayload nfc = SoftwareTargetPayloadPlanner.Create(
            DirectoryPreview(
                [new(nfcPath, SoftwareEntryKind.File, 1, ToolSha)]),
            new SoftwarePreviewLimits());

        Assert.Equal(nfdPath, Assert.Single(nfd.Entries).RelativePath);
        Assert.Equal(nfcPath, Assert.Single(nfc.Entries).RelativePath);
        Assert.NotEqual(nfd.PayloadSha256, nfc.PayloadSha256);
        SoftwarePreviewException collision =
            Assert.Throws<SoftwarePreviewException>(() =>
                DirectoryPreview(
                [
                    new(nfdPath, SoftwareEntryKind.File, 1, ToolSha),
                    new(nfcPath, SoftwareEntryKind.File, 1, LibrarySha)
                ]));
        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, collision.Code);
    }

    [Fact]
    public void Complete_directory_match_rejects_extra_missing_and_changed_members()
    {
        SoftwareTargetPayload payload = SoftwareTargetPayloadPlanner.Create(
            ZipPreview(),
            new SoftwarePreviewLimits());
        var matching = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "target"),
            null,
            null,
            FolderEntries(),
            totalFileBytes: 10,
            totalCompressedBytes: 0,
            inventorySha256: DirectoryInventorySha);
        Assert.True(payload.MatchesCompleteDirectory(matching));

        Assert.False(payload.MatchesCompleteDirectory(
            DirectoryPreview(
                FolderEntries()
                    .Append(new SoftwarePackageEntry(
                        "extra.txt",
                        SoftwareEntryKind.File,
                        1,
                        ToolSha))
                    .ToArray())));
        Assert.False(payload.MatchesCompleteDirectory(
            DirectoryPreview(
                FolderEntries()
                    .Where(item => item.RelativePath != "nested")
                    .ToArray())));
        Assert.False(payload.MatchesCompleteDirectory(
            DirectoryPreview(
                FolderEntries()
                    .Select(item => item.RelativePath == "tool.exe"
                        ? new SoftwarePackageEntry(
                            item.RelativePath,
                            item.Kind,
                            item.Length + 1,
                            item.Sha256)
                        : item)
                    .ToArray())));
        Assert.False(payload.MatchesCompleteDirectory(ZipPreview()));
    }

    [Fact]
    public void Empty_zip_and_empty_folder_plan_to_the_same_zero_entry_payload()
    {
        var folderSource = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "empty"),
            null,
            null,
            [],
            totalFileBytes: 0,
            totalCompressedBytes: 0,
            inventorySha256: DirectoryInventorySha);
        var zipSource = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.ZipArchive,
            Path.Combine(Path.GetTempPath(), "empty.zip"),
            22,
            ZipSha,
            [],
            totalFileBytes: 0,
            totalCompressedBytes: 0,
            inventorySha256: ZipInventorySha);

        SoftwareTargetPayload folderPayload = SoftwareTargetPayloadPlanner.Create(
            folderSource,
            new SoftwarePreviewLimits());
        SoftwareTargetPayload zipPayload = SoftwareTargetPayloadPlanner.Create(
            zipSource,
            new SoftwarePreviewLimits());

        Assert.Empty(folderPayload.Entries);
        Assert.Empty(zipPayload.Entries);
        Assert.Equal(0, folderPayload.FileCount);
        Assert.Equal(0, zipPayload.FileCount);
        Assert.Equal(0, folderPayload.DirectoryCount);
        Assert.Equal(0, zipPayload.DirectoryCount);
        Assert.Equal(0, folderPayload.TotalFileBytes);
        Assert.Equal(0, zipPayload.TotalFileBytes);
        Assert.Equal(folderPayload.PayloadSha256, zipPayload.PayloadSha256);
        Assert.NotEqual(folderPayload.Source.SourceKind, zipPayload.Source.SourceKind);
    }

    [Fact]
    public void Planner_rejects_file_parent_conflict()
    {
        SoftwarePackageEntry[] entries =
        [
            new("parent", SoftwareEntryKind.File, 1, ToolSha),
            new("parent/child.txt", SoftwareEntryKind.File, 1, LibrarySha)
        ];

        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() =>
                SoftwareTargetPayloadPlanner.Create(
                    DirectoryPreview(entries),
                    new SoftwarePreviewLimits()));

        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, error.Code);
    }

    [Fact]
    public void Planner_rejects_implicit_parents_that_differ_only_by_case()
    {
        SoftwarePackageEntry[] entries =
        [
            new("A/one.dat", SoftwareEntryKind.File, 1, ToolSha),
            new("a/two.dat", SoftwareEntryKind.File, 1, LibrarySha)
        ];

        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() =>
                SoftwareTargetPayloadPlanner.Create(
                    DirectoryPreview(entries),
                    new SoftwarePreviewLimits()));

        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, error.Code);
    }

    [Fact]
    public void Planner_rejects_explicit_directory_and_file_parent_case_collision()
    {
        SoftwarePackageEntry[] entries =
        [
            new("Assets", SoftwareEntryKind.Directory, 0),
            new("assets/a", SoftwareEntryKind.File, 1, ToolSha)
        ];

        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() =>
                SoftwareTargetPayloadPlanner.Create(
                    DirectoryPreview(entries),
                    new SoftwarePreviewLimits()));

        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, error.Code);
    }

    [Fact]
    public void Planner_reports_exhausted_directory_budget_before_a_later_case_collision()
    {
        SoftwarePackageEntry[] entries =
        [
            new("A", SoftwareEntryKind.Directory, 0),
            new("B/file.bin", SoftwareEntryKind.File, 1, ToolSha),
            new("C/file.bin", SoftwareEntryKind.File, 1, LibrarySha),
            new("a/other.bin", SoftwareEntryKind.File, 1, DataSha)
        ];

        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() =>
                SoftwareTargetPayloadPlanner.Create(
                    DirectoryPreview(entries),
                    new SoftwarePreviewLimits
                    {
                        MaximumDirectories = 2
                    }));

        Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Planner_stops_at_the_first_implicit_budget_exhaustion_before_a_later_case_collision(
        bool exhaustDirectoryBudget)
    {
        SoftwarePackageEntry[] entries =
        [
            .. Enumerable.Range(0, 12).Select(index =>
                new SoftwarePackageEntry(
                    $"a{index:D2}/level-0/level-1/zero.bin",
                    SoftwareEntryKind.File,
                    0,
                    EmptyFileSha)),
            new("zz-Alpha/file.bin", SoftwareEntryKind.File, 0, EmptyFileSha),
            new("zz-alpha/other.bin", SoftwareEntryKind.File, 0, EmptyFileSha)
        ];
        var limits = exhaustDirectoryBudget
            ? new SoftwarePreviewLimits { MaximumDirectories = 3 }
            : new SoftwarePreviewLimits { MaximumEntries = 6 };

        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() =>
                SoftwareTargetPayloadPlanner.Create(
                    DirectoryPreview(entries),
                    limits));

        Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
    }

    [Fact]
    public void Planner_applies_target_tree_budgets_after_adding_implicit_directories()
    {
        SoftwareTargetPayload Create(SoftwarePreviewLimits limits) =>
            SoftwareTargetPayloadPlanner.Create(ZipPreview(), limits);

        AssertRejects(
            new SoftwarePreviewLimits { MaximumEntries = 7 },
            Create);
        AssertRejects(
            new SoftwarePreviewLimits { MaximumDirectories = 3 },
            Create);
        AssertRejects(
            new SoftwarePreviewLimits { MaximumDepth = 1 },
            Create);
        AssertRejects(
            new SoftwarePreviewLimits { MaximumMemberNameBytes = 4 },
            Create);
        AssertRejects(
            new SoftwarePreviewLimits { MaximumRelativePathBytes = 4 },
            Create);
        AssertRejects(
            new SoftwarePreviewLimits
            {
                MaximumSingleFileBytes = 3,
                MaximumTotalFileBytes = 10
            },
            Create);
        AssertRejects(
            new SoftwarePreviewLimits
            {
                MaximumSingleFileBytes = 4,
                MaximumTotalFileBytes = 9
            },
            Create);
    }

    [Fact]
    public void Planner_has_no_filesystem_side_effects()
    {
        string sourcePath = Path.Combine(
            Path.GetTempPath(),
            "tracefold-staging-source-not-created-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(sourcePath));
        var source = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            sourcePath,
            null,
            null,
            [new("file.bin", SoftwareEntryKind.File, 1, ToolSha)],
            totalFileBytes: 1,
            totalCompressedBytes: 0,
            inventorySha256: DirectoryInventorySha);

        _ = SoftwareTargetPayloadPlanner.Create(
            source,
            new SoftwarePreviewLimits());

        Assert.False(Directory.Exists(sourcePath));
        Assert.False(File.Exists(sourcePath));
    }

    private static void AssertRejects(
        SoftwarePreviewLimits limits,
        Func<SoftwarePreviewLimits, SoftwareTargetPayload> create)
    {
        SoftwarePreviewException error =
            Assert.Throws<SoftwarePreviewException>(() => create(limits));
        Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
    }

    private static SoftwarePackagePreview DirectoryPreview(
        IReadOnlyList<SoftwarePackageEntry> entries)
    {
        SoftwarePackageEntry[] sorted = entries
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "target"),
            null,
            null,
            sorted,
            sorted.Where(item => item.Kind == SoftwareEntryKind.File)
                .Sum(item => item.Length),
            totalCompressedBytes: 0,
            inventorySha256: DirectoryInventorySha);
    }

    private static SoftwarePackagePreview FolderPreview() =>
        new(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "software-folder"),
            null,
            null,
            FolderEntries(),
            totalFileBytes: 10,
            totalCompressedBytes: 0,
            inventorySha256: DirectoryInventorySha);

    private static SoftwarePackageEntry[] FolderEntries()
    {
        DateTimeOffset timestamp = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
        return
        [
            new("assets", SoftwareEntryKind.Directory, 0,
                lastWriteTimeUtc: timestamp),
            new("assets/sample.png", SoftwareEntryKind.File, 3, ImageSha,
                lastWriteTimeUtc: timestamp),
            new("empty", SoftwareEntryKind.Directory, 0,
                lastWriteTimeUtc: timestamp),
            new("library.dll", SoftwareEntryKind.File, 2, LibrarySha,
                lastWriteTimeUtc: timestamp),
            new("nested", SoftwareEntryKind.Directory, 0,
                lastWriteTimeUtc: timestamp),
            new("nested/deeper", SoftwareEntryKind.Directory, 0,
                lastWriteTimeUtc: timestamp),
            new("nested/deeper/values.dat", SoftwareEntryKind.File, 4, DataSha,
                lastWriteTimeUtc: timestamp),
            new("tool.exe", SoftwareEntryKind.File, 1, ToolSha,
                lastWriteTimeUtc: timestamp)
        ];
    }

    private static SoftwarePackagePreview ZipPreview()
    {
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.ZipArchive,
            Path.Combine(Path.GetTempPath(), "software-source.zip"),
            100,
            ZipSha,
            [
                new("assets/sample.png", SoftwareEntryKind.File, 3, ImageSha,
                    compressedLength: 2, crc32: 1, zipDosLastWrite: 1),
                new("empty", SoftwareEntryKind.Directory, 0,
                    zipDosLastWrite: 1),
                new("library.dll", SoftwareEntryKind.File, 2, LibrarySha,
                    compressedLength: 1, crc32: 2, zipDosLastWrite: 1),
                new("nested/deeper/values.dat", SoftwareEntryKind.File, 4, DataSha,
                    compressedLength: 2, crc32: 3, zipDosLastWrite: 1),
                new("tool.exe", SoftwareEntryKind.File, 1, ToolSha,
                    compressedLength: 1, crc32: 4, zipDosLastWrite: 1)
            ],
            totalFileBytes: 10,
            totalCompressedBytes: 6,
            inventorySha256: ZipInventorySha);
    }
}
