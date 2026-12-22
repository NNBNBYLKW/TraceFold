using System.Text.Json;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class ComicReadingStateMapperTests
{
    private const string SourceHash =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string PageHash =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string NoteHash =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    [Fact]
    public void Cbz_rows_map_archive_pages_times_and_current_reading_state()
    {
        Guid pageId = ComicPageIdentity.Create(SourceHash, 7, "page.png");
        ComicSourceTimeFacts time = ComicSourceTimeFacts.FromZipDos(
            date: 0x5C21,
            time: 0x4A40);
        ComicSourceVersionRow version = Version(
            ComicSourceKind.CbzArchive,
            SourceHash,
            4096);
        version.Pages.Add(Page(
            version,
            pageId,
            "page.png",
            sourceOrder: 0,
            displayOrder: 0,
            time));
        version.Progress = Progress(version, pageId);
        ComicOrderSnapshotRow snapshot = Snapshot(
            version,
            [pageId],
            "natural");

        ComicSourceVersionState state =
            ComicReadingStateMapper.MapVersion(version, snapshot);

        ComicSourceManifest manifest =
            Assert.IsType<ComicSourceManifest>(state.SourceManifest);
        Assert.Equal(ComicSourceKind.CbzArchive, manifest.Kind);
        ComicZipEntryDetails zip =
            Assert.IsType<ComicZipEntryDetails>(manifest.Pages[0].Zip);
        Assert.Equal((7, 50L, (uint)3), (
            zip.EntryIndex,
            zip.CompressedLength,
            zip.Crc32));
        Assert.Equal(time, manifest.GetPageTime(pageId));
        Assert.Empty(state.Issues);
        Assert.Equal(ComicOrderKind.Natural, state.OrderKind);
        Assert.Equal([pageId], state.DisplayPageIds);
        Assert.Equal(0.25, state.Progress!.PageOffset);
    }

    [Fact]
    public void Directory_rows_map_complete_inventory_and_original_time()
    {
        Guid pageId = ComicDirectoryIdentity.PageId("pages/1.png", PageHash);
        DateTime originalUtc = DateTime.SpecifyKind(
            new DateTime(2026, 10, 20, 12, 34, 56),
            DateTimeKind.Utc);
        ComicSourceTimeFacts time =
            ComicSourceTimeFacts.FromOriginalDirectoryUtc(originalUtc);
        ComicContentPage sourcePage = new(
            pageId,
            "pages/1.png",
            0,
            ComicImageFormat.Png,
            100,
            PageHash,
            2,
            3,
            null);
        ComicSourceManifest expected = ComicSourceManifest.FromDirectory(
            [
                new ComicDirectoryFile(
                    "pages/1.png",
                    sourcePage.ContentLength,
                    sourcePage.ContentSha256!),
                new ComicDirectoryFile("notes.txt", 7, NoteHash)
            ],
            ["empty", "pages"],
            [sourcePage],
            new Dictionary<Guid, ComicSourceTimeFacts>
            {
                [pageId] = time
            });
        ComicSourceVersionRow version = Version(
            ComicSourceKind.ImageDirectory,
            expected.SourceSha256,
            expected.SourceLength);
        version.Pages.Add(Page(
            version,
            pageId,
            sourcePage.RelativePath,
            sourcePage.SourceOrder,
            displayOrder: 0,
            time,
            page: sourcePage));
        foreach (ComicDirectoryFile file in expected.DirectoryFiles!)
            version.SourceFiles.Add(new ComicSourceFileRow
            {
                SourceVersionId = version.Id,
                SourceVersion = version,
                RelativePath = file.RelativePath,
                Length = file.ContentLength,
                Sha256 = file.ContentSha256
            });
        foreach (string directory in expected.Directories!)
            version.SourceDirectories.Add(new ComicSourceDirectoryRow
            {
                SourceVersionId = version.Id,
                SourceVersion = version,
                RelativePath = directory
            });
        version.Progress = Progress(version, pageId);
        ComicOrderSnapshotRow snapshot =
            Snapshot(version, [pageId], "natural");

        ComicSourceVersionState state =
            ComicReadingStateMapper.MapVersion(version, snapshot);

        ComicSourceManifest actual =
            Assert.IsType<ComicSourceManifest>(state.SourceManifest);
        Assert.Equal(ComicSourceKind.ImageDirectory, actual.Kind);
        Assert.Equal(expected.SourceSha256, actual.SourceSha256);
        Assert.Equal(expected.SourceLength, actual.SourceLength);
        Assert.Equal(
            expected.DirectoryFiles!.Select(file => (
                file.RelativePath,
                file.ContentLength,
                file.ContentSha256)),
            actual.DirectoryFiles!.Select(file => (
                file.RelativePath,
                file.ContentLength,
                file.ContentSha256)));
        Assert.Equal(expected.Directories, actual.Directories);
        Assert.Null(actual.Pages[0].Zip);
        Assert.Equal(time, actual.GetPageTime(pageId));
        Assert.Empty(state.Issues);
    }

    [Fact]
    public void Directory_without_inventory_fails_closed_without_reconstruction()
    {
        Guid pageId = ComicDirectoryIdentity.PageId("1.png", PageHash);
        ComicSourceVersionRow version = Version(
            ComicSourceKind.ImageDirectory,
            SourceHash,
            sourceLength: 100);
        ComicContentPage sourcePage = new(
            pageId,
            "1.png",
            0,
            ComicImageFormat.Png,
            100,
            PageHash,
            1,
            1,
            null);
        version.Pages.Add(Page(
            version,
            pageId,
            sourcePage.RelativePath,
            sourcePage.SourceOrder,
            displayOrder: 0,
            ComicSourceTimeFacts.Unknown,
            sourcePage));
        version.Progress = Progress(version, pageId);
        ComicOrderSnapshotRow snapshot =
            Snapshot(version, [pageId], "natural");

        ComicSourceVersionState state =
            ComicReadingStateMapper.MapVersion(version, snapshot);

        Assert.Null(state.SourceManifest);
        Assert.Contains(
            "comics.history_manifest_invalid",
            state.Issues);
    }

    private static ComicSourceVersionRow Version(
        ComicSourceKind kind,
        string sha256,
        long sourceLength) =>
        new()
        {
            Id = Guid.NewGuid(),
            ComicAssetId = Guid.NewGuid(),
            SourceSha256 = sha256,
            SourceLength = sourceLength,
            SourceKind = kind.ToString(),
            ManifestVersion = 1,
            OrderVersion = 0,
            HistoryVersion = 0,
            CreatedAtUtc =
                DateTimeOffset.Parse("2026-10-26T00:00:00Z")
        };

    private static ComicPageRow Page(
        ComicSourceVersionRow version,
        Guid pageId,
        string relativePath,
        int sourceOrder,
        int displayOrder,
        ComicSourceTimeFacts time,
        ComicContentPage? page = null)
    {
        ComicContentPage content = page ?? new ComicContentPage(
            pageId,
            relativePath,
            sourceOrder,
            ComicImageFormat.Png,
            100,
            null,
            2,
            3,
            new ComicZipEntryDetails(7, 50, 3));
        return new ComicPageRow
        {
            Id = pageId,
            SourceVersionId = version.Id,
            SourceVersion = version,
            EntryIndex = 7,
            EntryName = relativePath,
            SourceOrder = sourceOrder,
            DisplayOrder = displayOrder,
            ImageFormat = content.Format.ToString().ToLowerInvariant(),
            Length = content.ContentLength,
            CompressedLength = 50,
            Crc32 = 3,
            ArchiveEntryIndex = content.Zip?.EntryIndex,
            ArchiveCompressedLength = content.Zip?.CompressedLength,
            ArchiveCrc32 = content.Zip?.Crc32,
            Width = content.Width,
            Height = content.Height,
            ContentSha256 = content.ContentSha256,
            SourceTimeOrigin = time.Origin.ToString(),
            SourceWallTime = time.WallTime,
            SourceUtcInstant = time.UtcInstant,
            SourceTimeQuality = time.Quality.ToString(),
            SourceTimeZoneConfidence = time.ZoneConfidence.ToString(),
            SourceTimeResolutionSeconds = time.ResolutionSeconds
        };
    }

    private static ComicReadingProgressRow Progress(
        ComicSourceVersionRow version,
        Guid pageId) =>
        new()
        {
            SourceVersionId = version.Id,
            SourceVersion = version,
            CurrentPageId = pageId,
            PageOffset = 0.25,
            IsCompleted = false,
            ProgressVersion = 2,
            UpdatedAtUtc =
                DateTimeOffset.Parse("2026-10-26T00:01:00Z")
        };

    private static ComicOrderSnapshotRow Snapshot(
        ComicSourceVersionRow version,
        Guid[] pageIds,
        string orderKind)
    {
        var snapshot = new ComicOrderSnapshotRow
        {
            Id = Guid.NewGuid(),
            SourceVersionId = version.Id,
            SourceVersion = version,
            Sequence = 0,
            DisplayPageIdsJson = JsonSerializer.Serialize(pageIds),
            OrderKind = orderKind,
            CreatedAtUtc =
                DateTimeOffset.Parse("2026-10-26T00:02:00Z")
        };
        version.CurrentOrderSnapshotId = snapshot.Id;
        return snapshot;
    }
}
