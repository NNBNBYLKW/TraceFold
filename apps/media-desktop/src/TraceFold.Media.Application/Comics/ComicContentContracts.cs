using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Comics;

public enum ComicSourceKind { Unknown, CbzArchive, ImageDirectory }
public sealed record ComicZipEntryDetails(int EntryIndex, long CompressedLength, uint Crc32);
/// <summary>Encoded image bytes are general; ZIP-only details are absent for a directory page.</summary>
public sealed record ComicContentPage(Guid PageId, string RelativePath, int SourceOrder,
    ComicImageFormat Format, long ContentLength, string? ContentSha256, int Width, int Height,
    ComicZipEntryDetails? Zip);
public sealed record ComicDirectoryFile(string RelativePath, long ContentLength, string ContentSha256);

public sealed class ComicSourceManifest
{
    private ComicSourceManifest(ComicSourceKind kind, string sha, long sourceLength,
        ComicContentPage[] pages, ComicArchiveManifest? archive, ComicDirectoryFile[]? files, string[]? directories,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts>? pageTimes)
    {
        if (pages.Length == 0 || pages.Where((page, index) => page.SourceOrder != index).Any()
            || pages.Any(page => page.PageId == Guid.Empty || page.ContentLength <= 0 || page.Width <= 0 || page.Height <= 0)
            || pages.Select(page => page.PageId).Distinct().Count() != pages.Length)
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        Kind = kind; SourceSha256 = ComicArchiveManifest.RequireSha256(sha); SourceLength = sourceLength;
        Pages = Array.AsReadOnly(pages); Archive = archive;
        DirectoryFiles = files is null ? null : Array.AsReadOnly(files);
        Directories = directories is null ? null : Array.AsReadOnly(directories);
        PageTimes = ComicSourceTimes.Freeze(pages.Select(page => page.PageId), pageTimes);
        ContentLength = checked(pages.Sum(page => page.ContentLength));
        NaturalPageIds = Array.AsReadOnly(pages.Select(page => (Page: page, Key: page.RelativePath.Normalize(System.Text.NormalizationForm.FormC)))
            .OrderBy(item => item.Key, ComicNaturalOrder.Instance).ThenBy(item => item.Page.SourceOrder)
            .Select(item => item.Page.PageId).ToArray());
    }
    public ComicSourceKind Kind { get; }
    /// <summary>Archive byte hash for CBZ; canonical complete inventory/import-baseline digest for directories.</summary>
    public string SourceSha256 { get; }
    /// <summary>CBZ container bytes, or total original directory file bytes. Interpret with Kind.</summary>
    public long SourceLength { get; }
    /// <summary>Total encoded image page bytes, never ZIP compressed length.</summary>
    public long ContentLength { get; }
    public ReadOnlyCollection<ComicContentPage> Pages { get; }
    public ReadOnlyCollection<Guid> NaturalPageIds { get; }
    public ComicArchiveManifest? Archive { get; }
    public ReadOnlyCollection<ComicDirectoryFile>? DirectoryFiles { get; }
    public ReadOnlyCollection<string>? Directories { get; }
    public ReadOnlyDictionary<Guid, ComicSourceTimeFacts> PageTimes { get; }
    public ComicSourceTimeFacts GetPageTime(Guid pageId) => PageTimes.GetValueOrDefault(pageId, ComicSourceTimeFacts.Unknown);

    public static ComicSourceManifest FromArchive(ComicArchiveManifest archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        return new(ComicSourceKind.CbzArchive, archive.SourceSha256, archive.SourceLength,
            archive.Pages.Select(page => new ComicContentPage(page.PageId, page.EntryName, page.SourceOrder, page.Format,
                page.Length, null, page.Width, page.Height, new(page.EntryIndex, page.CompressedLength, page.Crc32))).ToArray(),
            archive, null, null, archive.PageTimes);
    }

    public static ComicSourceManifest FromDirectory(IEnumerable<ComicDirectoryFile> files,
        IEnumerable<string> directories, IEnumerable<ComicContentPage> pages,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts>? pageTimes = null)
    {
        ComicDirectoryFile[] inventory = files.Take(65535).OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray();
        string[] folders = directories.Take(65535).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        ComicContentPage[] images = pages.Take(65535).ToArray();
        if (inventory.Length > 65534 || folders.Length > 65534 || images.Length > 65534)
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in folders.Concat(inventory.Select(file => file.RelativePath)))
            if (!keys.Add(ComicDirectoryIdentity.RequireRelativePath(path).Normalize(System.Text.NormalizationForm.FormC)))
                throw new ComicException(ComicErrorCode.MemberAmbiguous);
        var folderSet = folders.ToHashSet(StringComparer.Ordinal);
        foreach (string path in folders.Concat(inventory.Select(file => file.RelativePath)))
        {
            int separator = path.LastIndexOf('/');
            if (separator >= 0 && !folderSet.Contains(path[..separator]))
                throw new ComicException(ComicErrorCode.ManifestInvalid);
        }
        Dictionary<string, ComicDirectoryFile> byPath = inventory.ToDictionary(file => file.RelativePath, StringComparer.Ordinal);
        foreach (ComicDirectoryFile file in inventory)
            if (file.ContentLength < 0 || file.ContentSha256 != ComicArchiveManifest.RequireSha256(file.ContentSha256))
                throw new ComicException(ComicErrorCode.ManifestInvalid);
        foreach (ComicContentPage page in images)
        {
            if (page.Zip is not null || page.ContentSha256 is null
                || !byPath.TryGetValue(page.RelativePath, out ComicDirectoryFile? file)
                || file.ContentLength != page.ContentLength || file.ContentSha256 != page.ContentSha256
                || page.PageId != ComicDirectoryIdentity.PageId(page.RelativePath, page.ContentSha256)
                || page.Format is not (ComicImageFormat.Png or ComicImageFormat.Jpeg))
                throw new ComicException(ComicErrorCode.ManifestInvalid);
        }
        string digest = ComicDirectoryIdentity.InventorySha256(inventory, folders, images.Select(page => page.RelativePath));
        return new(ComicSourceKind.ImageDirectory, digest, checked(inventory.Sum(file => file.ContentLength)),
            images, null, inventory, folders, pageTimes);
    }
}

/// <summary>Kind is explicit. CBZ indexing requires its known byte SHA/length; directory indexing may discover them.</summary>
public sealed record ComicSourceLocation(ComicSourceKind Kind, string FullPath,
    string? ExpectedSourceSha256 = null, long? ExpectedSourceLength = null, IReadOnlyList<string>? ImportPageOrder = null,
    ComicSourceTimeCapture TimeCapture = ComicSourceTimeCapture.None);

public interface IComicSourceSession : IAsyncDisposable
{
    ComicSourceManifest Manifest { get; }
    Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken);
}

/// <summary>Adapts a held CBZ session without changing its page identity or captured source times.</summary>
public static class ComicSourceSession
{
    public static IComicSourceSession FromArchive(IComicPageSession pages, ComicSourceManifest? expected = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ComicSourceManifest manifest = expected ?? ComicSourceManifest.FromArchive(pages.Manifest);
        if (manifest.Kind != ComicSourceKind.CbzArchive || manifest.Archive is null)
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        return new ArchiveSession(manifest, pages);
    }
    private sealed class ArchiveSession(ComicSourceManifest manifest, IComicPageSession pages) : IComicSourceSession
    {
        public ComicSourceManifest Manifest => manifest;
        public Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken) =>
            pages.OpenPageAsync(pageId, cancellationToken);
        public ValueTask DisposeAsync() => pages.DisposeAsync();
    }
}
public interface IComicSourceReader
{
    Task<ComicSourceManifest> IndexAsync(ComicSourceLocation source, CancellationToken cancellationToken);
    Task<IComicSourceSession> OpenAsync(ComicSourceLocation source, ComicSourceManifest expected,
        CancellationToken cancellationToken);
}
public interface IComicDirectoryReader
{
    Task<ComicSourceManifest> IndexAsync(string fullDirectoryPath, IReadOnlyList<string>? importPageOrder,
        CancellationToken cancellationToken);
    Task<IComicSourceSession> OpenAsync(string fullDirectoryPath, ComicSourceManifest expected,
        CancellationToken cancellationToken);
}
