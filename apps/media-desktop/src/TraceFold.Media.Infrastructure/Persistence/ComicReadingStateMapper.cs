using System.Text.Json;
using TraceFold.Media.Application.Comics;

namespace TraceFold.Media.Infrastructure.Persistence;

internal static class ComicReadingStateMapper
{
    internal static ComicSourceManifest MapManifest(ComicSourceVersionRow version)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.ManifestVersion != 1)
            throw new ComicException(ComicErrorCode.ManifestInvalid);

        ComicPageRow[] pages = version.Pages
            .OrderBy(page => page.SourceOrder)
            .ToArray();
        if (pages.Length == 0
            || pages.Where((page, index) => page.SourceOrder != index).Any())
            throw new ComicException(ComicErrorCode.ManifestInvalid);

        ComicSourceKind kind = ParseSourceKind(version.SourceKind);
        Dictionary<Guid, ComicSourceTimeFacts> pageTimes = MapPageTimes(pages);
        foreach (ComicSourceTimeFacts facts in pageTimes.Values)
            ValidateTimeFacts(kind, facts);
        return kind switch
        {
            ComicSourceKind.CbzArchive => MapArchive(version, pages, pageTimes),
            ComicSourceKind.ImageDirectory => MapDirectory(version, pages, pageTimes),
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };
    }

    internal static ComicSourceVersionState MapVersion(
        ComicSourceVersionRow version,
        ComicOrderSnapshotRow? currentSnapshot)
    {
        ArgumentNullException.ThrowIfNull(version);
        var issues = new List<string>();
        ComicSourceManifest? manifest = null;
        try
        {
            manifest = MapManifest(version);
        }
        catch (Exception error) when (error is ComicException or OverflowException)
        {
            issues.Add("comics.history_manifest_invalid");
        }

        ComicPageRow[] display = version.Pages
            .OrderBy(page => page.DisplayOrder)
            .ToArray();
        if (display.Length != version.Pages.Count
            || display.Where((page, index) => page.DisplayOrder != index).Any())
            issues.Add("comics.history_order_invalid");

        ComicOrderKind orderKind = ComicOrderKind.Custom;
        try
        {
            if (currentSnapshot is null)
                throw new ComicException(ComicErrorCode.ManifestInvalid);
            orderKind = ParseOrderKind(currentSnapshot.OrderKind);
            Guid[] snapshotOrder = JsonSerializer.Deserialize<Guid[]>(
                currentSnapshot.DisplayPageIdsJson)
                ?? throw new ComicException(ComicErrorCode.ManifestInvalid);
            if (!snapshotOrder.SequenceEqual(display.Select(page => page.Id)))
                throw new ComicException(ComicErrorCode.ManifestInvalid);
        }
        catch (Exception error) when (error is ComicException or JsonException)
        {
            issues.Add("comics.history_snapshot_invalid");
        }

        ComicProgress? progress = version.Progress is null
            ? null
            : new ComicProgress(
                version.Progress.CurrentPageId,
                version.Progress.PageOffset,
                version.Progress.IsCompleted,
                version.Progress.ProgressVersion);
        if (progress is null)
        {
            issues.Add("comics.history_progress_missing");
        }
        else if (!double.IsFinite(progress.PageOffset)
            || progress.PageOffset is < 0 or > 1
            || (progress.CurrentPageId is Guid current
                && display.All(page => page.Id != current))
            || (progress.CurrentPageId is null
                && (progress.PageOffset != 0 || progress.IsCompleted)))
        {
            issues.Add("comics.history_progress_invalid");
        }

        return ComicSourceVersionState.FromSource(
            version.Id,
            manifest,
            orderKind,
            Array.AsReadOnly(display.Select(page => page.Id).ToArray()),
            version.OrderVersion,
            version.HistoryVersion,
            progress,
            Array.AsReadOnly(version.Bookmarks
                .Select(mark => new ComicBookmark(
                    mark.Id,
                    mark.PageId,
                    mark.PageOffset,
                    mark.Label))
                .ToArray()),
            issues.AsReadOnly());
    }

    private static ComicSourceManifest MapArchive(
        ComicSourceVersionRow version,
        ComicPageRow[] pages,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts> pageTimes)
    {
        ComicPageManifest[] archivePages = pages.Select(page =>
            new ComicPageManifest(
                page.Id,
                page.ArchiveEntryIndex ?? page.EntryIndex,
                page.SourceOrder,
                page.EntryName,
                ParseImageFormat(page.ImageFormat),
                page.Length,
                page.ArchiveCompressedLength ?? page.CompressedLength,
                checked((uint)(page.ArchiveCrc32 ?? page.Crc32)),
                page.Width,
                page.Height))
            .ToArray();
        var archive = new ComicArchiveManifest(
            version.SourceSha256,
            version.SourceLength,
            archivePages,
            pageTimes);
        return ComicSourceManifest.FromArchive(archive);
    }

    private static ComicSourceManifest MapDirectory(
        ComicSourceVersionRow version,
        ComicPageRow[] pages,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts> pageTimes)
    {
        if (pages.Any(page => page.ArchiveEntryIndex is not null
            || page.ArchiveCompressedLength is not null
            || page.ArchiveCrc32 is not null))
            throw new ComicException(ComicErrorCode.ManifestInvalid);

        ComicDirectoryFile[] files = version.SourceFiles
            .OrderBy(file => file.RelativePath, StringComparer.Ordinal)
            .Select(file => new ComicDirectoryFile(
                file.RelativePath,
                file.Length,
                file.Sha256))
            .ToArray();
        string[] directories = version.SourceDirectories
            .OrderBy(directory => directory.RelativePath, StringComparer.Ordinal)
            .Select(directory => directory.RelativePath)
            .ToArray();
        ComicContentPage[] contentPages = pages.Select(page =>
            new ComicContentPage(
                page.Id,
                page.EntryName,
                page.SourceOrder,
                ParseImageFormat(page.ImageFormat),
                page.Length,
                page.ContentSha256 ?? throw new ComicException(
                    ComicErrorCode.ManifestInvalid),
                page.Width,
                page.Height,
                null))
            .ToArray();
        ComicSourceManifest manifest = ComicSourceManifest.FromDirectory(
            files,
            directories,
            contentPages,
            pageTimes);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                manifest.SourceSha256,
                version.SourceSha256)
            || manifest.SourceLength != version.SourceLength)
            throw new ComicException(ComicErrorCode.SourceChanged);
        return manifest;
    }

    private static Dictionary<Guid, ComicSourceTimeFacts> MapPageTimes(
        IEnumerable<ComicPageRow> pages)
    {
        var result = new Dictionary<Guid, ComicSourceTimeFacts>();
        foreach (ComicPageRow page in pages)
        {
            bool hasValue = page.SourceTimeOrigin is not null
                || page.SourceWallTime is not null
                || page.SourceUtcInstant is not null
                || page.SourceTimeQuality is not null
                || page.SourceTimeZoneConfidence is not null
                || page.SourceTimeResolutionSeconds is not null;
            if (!hasValue)
                continue;
            if (page.SourceTimeOrigin is null
                || page.SourceTimeQuality is null
                || page.SourceTimeZoneConfidence is null)
                throw new ComicException(ComicErrorCode.ManifestInvalid);
            var facts = new ComicSourceTimeFacts(
                ParseTimeOrigin(page.SourceTimeOrigin),
                page.SourceWallTime,
                page.SourceUtcInstant,
                ParseTimeQuality(page.SourceTimeQuality),
                ParseTimeZoneConfidence(page.SourceTimeZoneConfidence),
                page.SourceTimeResolutionSeconds);
            result.Add(page.Id, facts);
        }
        return result;
    }

    private static void ValidateTimeFacts(
        ComicSourceKind sourceKind,
        ComicSourceTimeFacts facts)
    {
        if (facts.ResolutionSeconds is < 0)
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        bool valid = sourceKind switch
        {
            ComicSourceKind.CbzArchive =>
                facts.Origin == ComicSourceTimeOrigin.ZipRecordedLastWrite
                && facts.WallTime is { Kind: DateTimeKind.Unspecified }
                && facts.UtcInstant is null
                && facts.Quality
                    == ComicSourceTimeQuality.RecordedUnverified
                && facts.ZoneConfidence
                    == ComicTimeZoneConfidence.UnspecifiedWallTime,
            ComicSourceKind.ImageDirectory =>
                facts.Origin
                    == ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc
                && facts.WallTime is null
                && facts.UtcInstant is not null
                && facts.Quality
                    == ComicSourceTimeQuality.FilesystemReported
                && facts.ZoneConfidence
                    == ComicTimeZoneConfidence.ReportedUtc,
            _ => false
        };
        if (!valid)
            throw new ComicException(ComicErrorCode.ManifestInvalid);
    }

    private static ComicSourceKind ParseSourceKind(string value) =>
        value switch
        {
            nameof(ComicSourceKind.CbzArchive) => ComicSourceKind.CbzArchive,
            nameof(ComicSourceKind.ImageDirectory) => ComicSourceKind.ImageDirectory,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };

    private static ComicSourceTimeOrigin ParseTimeOrigin(string value) =>
        value switch
        {
            nameof(ComicSourceTimeOrigin.ZipRecordedLastWrite) =>
                ComicSourceTimeOrigin.ZipRecordedLastWrite,
            nameof(ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc) =>
                ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };

    private static ComicSourceTimeQuality ParseTimeQuality(string value) =>
        value switch
        {
            nameof(ComicSourceTimeQuality.RecordedUnverified) =>
                ComicSourceTimeQuality.RecordedUnverified,
            nameof(ComicSourceTimeQuality.FilesystemReported) =>
                ComicSourceTimeQuality.FilesystemReported,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };

    private static ComicTimeZoneConfidence ParseTimeZoneConfidence(string value) =>
        value switch
        {
            nameof(ComicTimeZoneConfidence.UnspecifiedWallTime) =>
                ComicTimeZoneConfidence.UnspecifiedWallTime,
            nameof(ComicTimeZoneConfidence.ReportedUtc) =>
                ComicTimeZoneConfidence.ReportedUtc,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };

    private static ComicImageFormat ParseImageFormat(string value) =>
        value switch
        {
            "png" => ComicImageFormat.Png,
            "jpeg" or "jpg" => ComicImageFormat.Jpeg,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };

    private static ComicOrderKind ParseOrderKind(string value) =>
        value switch
        {
            "natural" => ComicOrderKind.Natural,
            "custom" => ComicOrderKind.Custom,
            "source" => ComicOrderKind.Source,
            _ => throw new ComicException(ComicErrorCode.ManifestInvalid)
        };
}
