using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Filesystem;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Read-only directory inventory/page consumer. Never imports, rewrites, deletes or repairs source files.</summary>
public sealed class DirectoryComicSourceReader : IComicDirectoryReader, IComicDirectoryTimeReader
{
    private readonly ComicDirectoryReadLimits _limits;
    private readonly CbzReadLimits _images;
    public DirectoryComicSourceReader(ComicDirectoryReadLimits? limits = null)
    { _limits = limits ?? new(); _limits.Validate(); _images = _limits.ImageLimits(); }

    public Task<ComicSourceManifest> IndexAsync(string fullDirectoryPath, IReadOnlyList<string>? importPageOrder,
        CancellationToken cancellationToken) => IndexCoreAsync(fullDirectoryPath, importPageOrder, false, cancellationToken);
    public Task<ComicSourceManifest> IndexOriginalAsync(string fullDirectoryPath, IReadOnlyList<string>? importPageOrder,
        CancellationToken cancellationToken) => IndexCoreAsync(fullDirectoryPath, importPageOrder, true, cancellationToken);

    private async Task<ComicSourceManifest> IndexCoreAsync(string fullDirectoryPath, IReadOnlyList<string>? importPageOrder,
        bool captureOriginalTime, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string root = Root(fullDirectoryPath);
        try
        {
            Inventory before = Scan(root, cancellationToken);
            var files = new List<ComicDirectoryFile>(before.Files.Count);
            var images = new Dictionary<string, ComicContentPage>(StringComparer.Ordinal);
            var headerBudget = new CbzHeaderBudget(_images);
            foreach (FileEntry entry in before.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Resolve(root, entry.RelativePath);
                await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (input.Length != entry.Length) throw new ComicException(ComicErrorCode.SourceChanged);
                string sha = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken));
                files.Add(new(entry.RelativePath, entry.Length, sha));
                if (entry.Format is ComicImageFormat format)
                {
                    input.Position = 0;
                    (int width, int height) dimensions;
                    try
                    {
                        CbzReadLimits headerLimits = _images with
                        { MaximumPageHeaderBytes = (int)Math.Min(_images.MaximumPageHeaderBytes, entry.Length) };
                        dimensions = await CbzImageValidation.HeaderAsync(input, format, headerLimits, headerBudget, cancellationToken);
                    }
                    catch (ComicException) { throw; }
                    catch (Exception error) when (error is IOException or InvalidDataException)
                    { throw new ComicException(ComicErrorCode.PageCorrupt, error); }
                    images.Add(entry.RelativePath, new(ComicDirectoryIdentity.PageId(entry.RelativePath, sha),
                        entry.RelativePath, 0, format, entry.Length, sha, dimensions.width, dimensions.height, null));
                }
            }
            Inventory after = Scan(root, cancellationToken);
            if (!before.Files.SequenceEqual(after.Files) || !before.Directories.SequenceEqual(after.Directories))
                throw new ComicException(ComicErrorCode.SourceChanged);
            if (images.Count == 0) throw new ComicException(ComicErrorCode.PageUnsupported);
            string[] order;
            if (importPageOrder is null) order = images.Keys.OrderBy(path => path, StringComparer.Ordinal).ToArray();
            else
            {
                int count = importPageOrder.Count;
                if (count != images.Count || count > _limits.MaximumMembers)
                    throw new ComicException(ComicErrorCode.OrderInvalid);
                order = new string[count];
                // IReadOnlyList can advertise one Count and enumerate forever.
                // Copy exactly the already bounded indexed elements, never its enumerator.
                for (int index = 0; index < count; index++)
                { cancellationToken.ThrowIfCancellationRequested(); order[index] = importPageOrder[index]; }
            }
            if (order.Length != images.Count || order.Distinct(StringComparer.Ordinal).Count() != order.Length
                || order.Any(path => !images.ContainsKey(path))) throw new ComicException(ComicErrorCode.OrderInvalid);
            ComicContentPage[] pages = order.Select((path, index) => images[path] with { SourceOrder = index }).ToArray();
            IReadOnlyDictionary<Guid, ComicSourceTimeFacts>? times = null;
            if (captureOriginalTime)
            {
                Dictionary<string, DateTime> originals = before.Files.Where(file => file.Format is not null)
                    .ToDictionary(file => file.RelativePath, file => file.LastWriteUtc, StringComparer.Ordinal);
                times = pages.ToDictionary(page => page.PageId,
                    page => ComicSourceTimeFacts.FromOriginalDirectoryUtc(originals[page.RelativePath]));
            }
            return ComicSourceManifest.FromDirectory(files, before.Directories, pages, times);
        }
        catch (OperationCanceledException) { throw; }
        catch (ComicException) { throw; }
        catch (ControlledPathException error) { throw new ComicException(ComicErrorCode.MemberPathInvalid, error); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw new ComicException(ComicErrorCode.SourceChanged, error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw new ComicException(ComicErrorCode.SourceUnavailable, error); }
    }

    public async Task<IComicSourceSession> OpenAsync(string fullDirectoryPath, ComicSourceManifest expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        if (expected.Kind != ComicSourceKind.ImageDirectory || expected.DirectoryFiles is null || expected.Directories is null)
            throw new ComicException(ComicErrorCode.ManifestInvalid);
        string root = Root(fullDirectoryPath);
        ComicSourceManifest actual = await IndexAsync(root, expected.Pages.Select(page => page.RelativePath).ToArray(), cancellationToken);
        if (actual.SourceSha256 != expected.SourceSha256 || actual.SourceLength != expected.SourceLength
            || !actual.Pages.SequenceEqual(expected.Pages) || !actual.DirectoryFiles!.SequenceEqual(expected.DirectoryFiles)
            || !actual.Directories!.SequenceEqual(expected.Directories)) throw new ComicException(ComicErrorCode.SourceChanged);
        return new Session(this, root, expected);
    }

    private string Root(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ComicException(ComicErrorCode.ContextMismatch);
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            FileAttributes attributes = File.GetAttributes(root);
            if ((attributes & FileAttributes.Directory) == 0) throw new ComicException(ComicErrorCode.SourceChanged);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new ComicException(ComicErrorCode.MemberPathInvalid);
            return root;
        }
        catch (ComicException) { throw; }
        catch (FileNotFoundException error) { throw new ComicException(ComicErrorCode.SourceMissing, error); }
        catch (DirectoryNotFoundException error) { throw new ComicException(ComicErrorCode.SourceMissing, error); }
        catch (UnauthorizedAccessException error) { throw new ComicException(ComicErrorCode.SourceUnavailable, error); }
        catch (IOException error) { throw new ComicException(ComicErrorCode.SourceUnavailable, error); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        { throw new ComicException(ComicErrorCode.ContextMismatch, error); }
    }

    private Inventory Scan(string root, CancellationToken token)
    {
        _ = Root(root);
        var stack = new Stack<(string Path, int Depth)>(); stack.Push((root, 0));
        var files = new List<FileEntry>(); var directories = new List<string>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int members = 0; long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false,
            ReturnSpecialDirectories = false, AttributesToSkip = 0 };
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            (string directory, int depth) = stack.Pop();
            ControlledReparseGuard.RejectPath(root, directory, includeCandidate: true);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory, "*", options))
            {
                token.ThrowIfCancellationRequested();
                if (++members > _limits.MaximumMembers) throw new ComicException(ComicErrorCode.ArchiveLimit);
                string relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                ComicDirectoryIdentity.RequireRelativePath(relative);
                if (Encoding.UTF8.GetByteCount(relative) > _limits.MaximumRelativePathBytes)
                    throw new ComicException(ComicErrorCode.ArchiveLimit);
                if (!keys.Add(relative.Normalize(NormalizationForm.FormC))) throw new ComicException(ComicErrorCode.MemberAmbiguous);
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new ComicException(ComicErrorCode.MemberPathInvalid);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (depth + 1 > _limits.MaximumDepth) throw new ComicException(ComicErrorCode.ArchiveLimit);
                    directories.Add(relative); stack.Push((path, depth + 1)); continue;
                }
                string extension = Path.GetExtension(relative).ToLowerInvariant();
                ComicImageFormat? format = extension switch
                { ".png" => ComicImageFormat.Png, ".jpg" or ".jpeg" => ComicImageFormat.Jpeg, _ => null };
                if (format is null && (extension is ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff" or ".avif"))
                    throw new ComicException(ComicErrorCode.PageUnsupported);
                var info = new FileInfo(path);
                long length = info.Length;
                total = checked(total + length);
                if (total > _limits.MaximumTotalFileBytes || length > (format is null ? _limits.MaximumOtherFileBytes : _limits.MaximumPageBytes))
                    throw new ComicException(ComicErrorCode.ArchiveLimit);
                if (format is not null && length < (format == ComicImageFormat.Png ? 33 : 4))
                    throw new ComicException(ComicErrorCode.PageCorrupt);
                files.Add(new(relative, length, info.LastWriteTimeUtc, format));
            }
        }
        return new(files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray(),
            directories.OrderBy(path => path, StringComparer.Ordinal).ToArray());
    }
    private static string Resolve(string root, string relative)
    {
        ComicDirectoryIdentity.RequireRelativePath(relative);
        try
        {
            string path = ControlledPathGuard.RequireDescendant(root, Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            ControlledReparseGuard.RejectPath(root, path, includeCandidate: true); return path;
        }
        catch (ControlledPathException error) { throw new ComicException(ComicErrorCode.MemberPathInvalid, error); }
    }
    private sealed record FileEntry(string RelativePath, long Length, DateTime LastWriteUtc, ComicImageFormat? Format);
    private sealed record Inventory(IReadOnlyList<FileEntry> Files, IReadOnlyList<string> Directories);

    private sealed class Session(DirectoryComicSourceReader owner, string root, ComicSourceManifest manifest) : IComicSourceSession
    {
        private readonly SemaphoreSlim _slots = new(owner._limits.MaximumOpenPages, owner._limits.MaximumOpenPages);
        private readonly SemaphoreSlim _io = new(1, 1);
        private readonly CancellationTokenSource _lifetime = new();
        private int _closed;
        public ComicSourceManifest Manifest => manifest;
        public async Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
            ComicContentPage page = manifest.Pages.SingleOrDefault(value => value.PageId == pageId)
                ?? throw new ComicException(ComicErrorCode.PageNotFound);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            await _slots.WaitAsync(linked.Token);
            bool transfer = false, acquired = false;
            try
            {
                await _io.WaitAsync(linked.Token); acquired = true;
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                Inventory current = owner.Scan(root, linked.Token);
                if (!current.Directories.SequenceEqual(manifest.Directories!)
                    || !current.Files.Select(file => (file.RelativePath, file.Length)).SequenceEqual(
                        manifest.DirectoryFiles!.Select(file => (file.RelativePath, file.ContentLength))))
                    throw new ComicException(ComicErrorCode.SourceChanged);
                if (page.ContentLength > owner._limits.MaximumPageBytes)
                    throw new ComicException(ComicErrorCode.ArchiveLimit);
                string path = Resolve(root, page.RelativePath);
                byte[] data = new byte[checked((int)page.ContentLength)];
                await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
                {
                    if (file.Length != page.ContentLength) throw new ComicException(ComicErrorCode.SourceChanged);
                    await file.ReadExactlyAsync(data, linked.Token);
                    if (await file.ReadAsync(new byte[1], linked.Token) != 0) throw new ComicException(ComicErrorCode.SourceChanged);
                }
                linked.Token.ThrowIfCancellationRequested();
                string sha = Convert.ToHexString(SHA256.HashData(data));
                if (sha != page.ContentSha256) throw new ComicException(ComicErrorCode.SourceChanged);
                await CbzImageValidation.ValidateImageAsync(data, page.Format, page.Width, page.Height, owner._images, linked.Token);
                var content = new ComicPageContent(pageId, page.Format, page.Width, page.Height, new ComicDirectoryPageStream(data, _slots));
                transfer = true; return content;
            }
            catch (FileNotFoundException error) { throw new ComicException(ComicErrorCode.SourceChanged, error); }
            catch (DirectoryNotFoundException error) { throw new ComicException(ComicErrorCode.SourceChanged, error); }
            catch (ComicException) { throw; }
            catch (ControlledPathException error) { throw new ComicException(ComicErrorCode.MemberPathInvalid, error); }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            { throw new ComicException(ComicErrorCode.PageCorrupt, error); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { throw new ComicException(ComicErrorCode.SourceUnavailable, error); }
            finally { if (acquired) _io.Release(); if (!transfer) _slots.Release(); }
        }
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _lifetime.Cancel(); await _io.WaitAsync(CancellationToken.None);
            _io.Release(); _lifetime.Dispose();
        }
    }
}
