using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Comics;

public sealed class LibraryComicPageSource : IComicPageSource
{
    private readonly LibraryComicContentSource _content;
    public LibraryComicPageSource(ComicLibraryBinding binding, ICbzArchiveReader reader)
        : this(binding, new ComicSourceReader(reader, new DirectoryComicSourceReader())) { }
    public LibraryComicPageSource(ComicLibraryBinding binding, IComicSourceReader reader)
    { _content = new(binding, reader); }
    internal LibraryComicPageSource(LibraryComicContentSource content)
    { _content = content ?? throw new ArgumentNullException(nameof(content)); }
    internal LibraryComicPageSource(ComicLibraryBinding binding, IComicSourceReader reader,
        LibraryLifecycleContentUseRegistry.ProducerRegistration? producer,
        Action<IAsyncDisposable> retainUnknown, Action<IAsyncDisposable> released)
    { _content = new(binding, reader, producer, retainUnknown, released); }
    public ComicLibraryBinding Binding => _content.Binding;
    public async Task<IComicPageSession> OpenAsync(ComicVolumeState volume, CancellationToken cancellationToken)
    {
        if (volume.SourceKind != ComicSourceKind.CbzArchive)
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        return new LegacySession(volume.Manifest, await OpenSourceAsync(volume, cancellationToken));
    }
    public Task<IComicSourceSession> OpenSourceAsync(ComicVolumeState volume, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(volume);
        if (volume.Status == ComicVolumeStatus.NeedsReconcile) throw new ComicException(ComicErrorCode.ReconcileRequired);
        if (volume.Status != ComicVolumeStatus.Active) throw new ComicException(ComicErrorCode.SourceChanged);
        return _content.OpenAsync(volume.AssetId, volume.LibraryRelativePath, volume.SourceManifest, cancellationToken);
    }
    private sealed class LegacySession(ComicArchiveManifest manifest, IComicSourceSession pages) : IComicPageSession
    {
        public ComicArchiveManifest Manifest => manifest;
        public Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken) =>
            pages.OpenPageAsync(pageId, cancellationToken);
        public ValueTask DisposeAsync() => pages.DisposeAsync();
    }
    internal static string ResolvePath(ComicLibraryBinding binding, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':')
            || relative.Split(new[] { '/', '\\' }).Any(part => part is "" or "." or ".."))
            throw new ComicException(ComicErrorCode.ContextMismatch);
        string path;
        try
        {
            path = ControlledPathGuard.RequireDescendant(binding.LibraryRoot, Path.Combine(binding.LibraryRoot, relative));
            ControlledReparseGuard.RejectPath(binding.LibraryRoot, path, includeCandidate: true);
        }
        catch (Exception error) when (error is ControlledPathException or ArgumentException or UnauthorizedAccessException)
        { throw new ComicException(ComicErrorCode.ContextMismatch, error); }
        return path;
    }
}
