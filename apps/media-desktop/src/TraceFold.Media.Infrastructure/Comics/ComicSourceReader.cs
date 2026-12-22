using TraceFold.Media.Application.Comics;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Explicit-kind dispatch; never guesses that any image folder is an imported volume.</summary>
public sealed class ComicSourceReader(ICbzArchiveReader archiveReader, IComicDirectoryReader directoryReader) : IComicSourceReader
{
    private readonly ICbzArchiveReader _archive = archiveReader ?? throw new ArgumentNullException(nameof(archiveReader));
    private readonly IComicDirectoryReader _directory = directoryReader ?? throw new ArgumentNullException(nameof(directoryReader));
    public async Task<ComicSourceManifest> IndexAsync(ComicSourceLocation source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source.TimeCapture is not (ComicSourceTimeCapture.None or ComicSourceTimeCapture.OriginalSource))
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        if (source.Kind == ComicSourceKind.CbzArchive)
        {
            if (source.ExpectedSourceSha256 is null || source.ExpectedSourceLength is not long length || source.ImportPageOrder is not null)
                throw new ComicException(ComicErrorCode.ManifestInvalid);
            return ComicSourceManifest.FromArchive(await _archive.IndexAsync(source.FullPath,
                source.ExpectedSourceSha256, length, cancellationToken));
        }
        if (source.Kind != ComicSourceKind.ImageDirectory) throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        ComicSourceManifest manifest;
        if (source.TimeCapture == ComicSourceTimeCapture.OriginalSource)
        {
            if (_directory is not IComicDirectoryTimeReader times) throw new ComicException(ComicErrorCode.SourceUnavailable);
            manifest = await times.IndexOriginalAsync(source.FullPath, source.ImportPageOrder, cancellationToken);
        }
        else manifest = await _directory.IndexAsync(source.FullPath, source.ImportPageOrder, cancellationToken);
        if ((source.ExpectedSourceSha256 is { } sha && manifest.SourceSha256 != ComicArchiveManifest.RequireSha256(sha))
            || (source.ExpectedSourceLength is long size && manifest.SourceLength != size))
            throw new ComicException(ComicErrorCode.SourceChanged);
        return manifest;
    }
    public async Task<IComicSourceSession> OpenAsync(ComicSourceLocation source, ComicSourceManifest expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Kind != expected.Kind) throw new ComicException(ComicErrorCode.SourceChanged);
        if ((source.ExpectedSourceSha256 is { } sha && expected.SourceSha256 != ComicArchiveManifest.RequireSha256(sha))
            || (source.ExpectedSourceLength is long length && expected.SourceLength != length))
            throw new ComicException(ComicErrorCode.SourceChanged);
        if (source.Kind == ComicSourceKind.ImageDirectory)
            return await _directory.OpenAsync(source.FullPath, expected, cancellationToken);
        if (source.Kind != ComicSourceKind.CbzArchive || expected.Archive is null)
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        IComicPageSession session = await _archive.OpenAsync(source.FullPath, expected.Archive, cancellationToken);
        return ComicSourceSession.FromArchive(session, expected);
    }
}
