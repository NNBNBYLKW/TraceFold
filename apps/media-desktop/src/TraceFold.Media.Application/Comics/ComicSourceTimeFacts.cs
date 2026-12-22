using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Comics;

public enum ComicSourceTimeOrigin { Unknown, ZipRecordedLastWrite, OriginalDirectoryLastWriteUtc }
public enum ComicSourceTimeQuality { Unknown, RecordedUnverified, FilesystemReported }
public enum ComicTimeZoneConfidence { Unknown, UnspecifiedWallTime, ReportedUtc }
public enum ComicSourceTimeCapture { None, OriginalSource }

/// <summary>Last-write evidence only. Neither a creation time nor proof that a source clock was correct.</summary>
public sealed record ComicSourceTimeFacts(ComicSourceTimeOrigin Origin, DateTime? WallTime,
    DateTimeOffset? UtcInstant, ComicSourceTimeQuality Quality, ComicTimeZoneConfidence ZoneConfidence,
    int? ResolutionSeconds)
{
    public static ComicSourceTimeFacts Unknown { get; } = new(ComicSourceTimeOrigin.Unknown, null, null,
        ComicSourceTimeQuality.Unknown, ComicTimeZoneConfidence.Unknown, null);
    public static ComicSourceTimeFacts FromZipDos(ushort date, ushort time)
    {
        try
        {
            var wall = new DateTime(1980 + (date >> 9), (date >> 5) & 15, date & 31,
                time >> 11, (time >> 5) & 63, (time & 31) * 2, DateTimeKind.Unspecified);
            return new(ComicSourceTimeOrigin.ZipRecordedLastWrite, wall, null,
                ComicSourceTimeQuality.RecordedUnverified, ComicTimeZoneConfidence.UnspecifiedWallTime, 2);
        }
        catch (ArgumentOutOfRangeException) { return Unknown; }
    }
    public static ComicSourceTimeFacts FromOriginalDirectoryUtc(DateTime value) => value.Kind != DateTimeKind.Utc
        ? Unknown : new(ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc, null,
            new DateTimeOffset(value, TimeSpan.Zero), ComicSourceTimeQuality.FilesystemReported,
            ComicTimeZoneConfidence.ReportedUtc, null);
}

internal static class ComicSourceTimes
{
    public static ReadOnlyDictionary<Guid, ComicSourceTimeFacts> Freeze(IEnumerable<Guid> pageIds,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts>? times)
    {
        HashSet<Guid> known = pageIds.ToHashSet();
        var copy = new Dictionary<Guid, ComicSourceTimeFacts>();
        if (times is null) return new(copy);
        int count = times.Count;
        if (count < 0 || count > known.Count) throw new ComicException(ComicErrorCode.ManifestInvalid);
        foreach (Guid id in known)
            if (times.TryGetValue(id, out ComicSourceTimeFacts? value))
                copy.Add(id, value ?? throw new ComicException(ComicErrorCode.ManifestInvalid));
        if (copy.Count != count) throw new ComicException(ComicErrorCode.ManifestInvalid);
        return new(copy);
    }
}

public interface IComicDirectoryTimeReader
{
    Task<ComicSourceManifest> IndexOriginalAsync(string fullDirectoryPath, IReadOnlyList<string>? importPageOrder,
        CancellationToken cancellationToken);
}

public sealed record ComicSourceTimeOrderResult(IReadOnlyList<Guid> PageIds, bool HasUnknown,
    bool HasIncomparable, bool HasUncertainZone);

/// <summary>Explicit user metadata command helper. It never writes order or progress.</summary>
public static class ComicSourceTimeOrder
{
    public static ComicSourceTimeOrderResult Create(ComicSourceManifest manifest, bool descending)
    {
        bool unknown = false, incomparable = false, uncertain = false;
        var values = manifest.Pages.Select(page =>
        {
            ComicSourceTimeFacts facts = manifest.GetPageTime(page.PageId);
            long? key = null;
            if (facts.Quality == ComicSourceTimeQuality.Unknown) unknown = true;
            else if (manifest.Kind == ComicSourceKind.CbzArchive
                && facts.Origin == ComicSourceTimeOrigin.ZipRecordedLastWrite
                && facts.Quality == ComicSourceTimeQuality.RecordedUnverified
                && facts.WallTime is { Kind: DateTimeKind.Unspecified } wall
                && facts.ZoneConfidence == ComicTimeZoneConfidence.UnspecifiedWallTime && facts.UtcInstant is null)
            { key = wall.Ticks; uncertain = true; }
            else if (manifest.Kind == ComicSourceKind.ImageDirectory
                && facts.Origin == ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc
                && facts.Quality == ComicSourceTimeQuality.FilesystemReported
                && facts.UtcInstant is { } utc && facts.ZoneConfidence == ComicTimeZoneConfidence.ReportedUtc)
                key = utc.UtcTicks;
            else incomparable = true;
            return (Page: page, Key: key, Name: page.RelativePath.Normalize(System.Text.NormalizationForm.FormC));
        }).ToArray();
        var groups = values.OrderBy(value => value.Key is null ? 1 : 0);
        IOrderedEnumerable<(ComicContentPage Page, long? Key, string Name)> ordered = descending
            ? groups.ThenByDescending(value => value.Key) : groups.ThenBy(value => value.Key);
        Guid[] ids = ordered.ThenBy(value => value.Name, ComicNaturalOrder.Instance)
            .ThenBy(value => value.Page.SourceOrder).Select(value => value.Page.PageId).ToArray();
        return new(Array.AsReadOnly(ids), unknown, incomparable, uncertain);
    }
}
