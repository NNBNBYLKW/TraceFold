using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Comics;

public enum ComicImageFormat { Png, Jpeg }

public static partial class ComicErrorCode
{
    public const string NotFound = "comics.not_found";
    public const string SourceMissing = "comics.source_missing";
    public const string SourceUnavailable = "comics.source_unavailable";
    public const string SourceChanged = "comics.source_changed";
    public const string SourceAmbiguous = "comics.source_ambiguous";
    public const string ContextMismatch = "comics.context_mismatch";
    public const string ArchiveInvalid = "comics.archive_invalid";
    public const string ArchiveUnsupported = "comics.archive_unsupported";
    public const string ArchiveLimit = "comics.archive_limit";
    public const string MemberPathInvalid = "comics.member_path_invalid";
    public const string MemberAmbiguous = "comics.member_ambiguous";
    public const string PageCorrupt = "comics.page_corrupt";
    public const string PageUnsupported = "comics.page_unsupported";
    public const string PageNotFound = "comics.page_not_found";
    public const string ManifestInvalid = "comics.manifest_invalid";
}

public sealed class ComicException(string code, Exception? innerException = null) : IOException(code, innerException)
{
    public string Code { get; } = code;
}

/// <summary>EntryIndex is the original ZIP member index; SourceOrder counts original image members.</summary>
public sealed record ComicPageManifest(Guid PageId, int EntryIndex, int SourceOrder, string EntryName,
    ComicImageFormat Format, long Length, long CompressedLength, uint Crc32, int Width, int Height);

public sealed class ComicArchiveManifest
{
    public ComicArchiveManifest(string sourceSha256, long sourceLength, IEnumerable<ComicPageManifest> pages,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts>? pageTimes = null)
    {
        SourceSha256 = RequireSha256(sourceSha256);
        if (sourceLength <= 0) throw new ComicException(ComicErrorCode.ManifestInvalid);
        SourceLength = sourceLength;
        ComicPageManifest[] values = pages.ToArray();
        if (values.Length is 0 or > 65534) throw new ComicException(ComicErrorCode.ManifestInvalid);
        var ids = new HashSet<Guid>();
        var entries = new HashSet<int>();
        for (int index = 0; index < values.Length; index++)
        {
            ComicPageManifest page = values[index];
            if (page.SourceOrder != index || page.EntryIndex < 0 || string.IsNullOrEmpty(page.EntryName)
                || page.Length <= 0 || page.CompressedLength < 0 || page.Width <= 0 || page.Height <= 0
                || page.Format is not (ComicImageFormat.Png or ComicImageFormat.Jpeg)
                || !ids.Add(page.PageId) || !entries.Add(page.EntryIndex)
                || page.PageId != ComicPageIdentity.Create(SourceSha256, page.EntryIndex, page.EntryName))
                throw new ComicException(ComicErrorCode.ManifestInvalid);
        }
        Pages = Array.AsReadOnly(values);
        NaturalPageIds = Array.AsReadOnly(ComicNaturalOrder.PageIds(values));
        PageTimes = ComicSourceTimes.Freeze(values.Select(page => page.PageId), pageTimes);
    }
    public string SourceSha256 { get; }
    public long SourceLength { get; }
    public ReadOnlyCollection<ComicPageManifest> Pages { get; }
    public ReadOnlyCollection<Guid> NaturalPageIds { get; }
    public ReadOnlyDictionary<Guid, ComicSourceTimeFacts> PageTimes { get; }
    public ComicSourceTimeFacts GetPageTime(Guid pageId) => PageTimes.GetValueOrDefault(pageId, ComicSourceTimeFacts.Unknown);
    public static string RequireSha256(string value)
    {
        if (value is null || value.Length != 64 || !value.All(Uri.IsHexDigit))
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        return value.ToUpperInvariant();
    }
}

/// <summary>Trusted ingest supplies the committed library CBZ, never a cleaned Inbox path.</summary>
public interface ICbzArchiveReader
{
    Task<ComicArchiveManifest> IndexAsync(string fullPath, string expectedSourceSha256, long expectedLength,
        CancellationToken cancellationToken);
    Task<IComicPageSession> OpenAsync(string fullPath, ComicArchiveManifest expectedManifest,
        CancellationToken cancellationToken);
}

public interface IComicPageSession : IAsyncDisposable
{
    ComicArchiveManifest Manifest { get; }
    Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken);
}

/// <summary>Caller owns the read-only encoded stream; disposal releases its page permit.</summary>
public sealed class ComicPageContent(Guid pageId, ComicImageFormat format, int width, int height, Stream content)
    : IDisposable, IAsyncDisposable
{
    public Guid PageId { get; } = pageId;
    public ComicImageFormat Format { get; } = format;
    public string MediaType => Format == ComicImageFormat.Png ? "image/png" : "image/jpeg";
    public int Width { get; } = width;
    public int Height { get; } = height;
    public Stream Content { get; } = content.CanRead && !content.CanWrite
        ? content : throw new ArgumentException("comics.readonly_page_stream_required");
    public void Dispose() => Content.Dispose();
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}
