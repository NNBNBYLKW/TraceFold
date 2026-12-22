using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Comics;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>BCL read-only CBZ reader. Constructors perform no IO and never extract members.</summary>
public sealed class CbzArchiveReader : ICbzArchiveReader
{
    private readonly CbzReadLimits _limits;
    public CbzArchiveReader(CbzReadLimits? limits = null)
    { _limits = limits ?? new CbzReadLimits(); _limits.Validate(); }

    public async Task<ComicArchiveManifest> IndexAsync(string fullPath, string expectedSourceSha256,
        long expectedLength, CancellationToken cancellationToken)
    {
        await using IComicPageSession session = await OpenCoreAsync(fullPath,
            expectedSourceSha256, expectedLength, null, cancellationToken);
        return session.Manifest;
    }

    public Task<IComicPageSession> OpenAsync(string fullPath, ComicArchiveManifest expectedManifest,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedManifest);
        return OpenCoreAsync(fullPath, expectedManifest.SourceSha256, expectedManifest.SourceLength,
            expectedManifest, cancellationToken);
    }

    private async Task<IComicPageSession> OpenCoreAsync(string path, string expectedSha, long expectedLength,
        ComicArchiveManifest? expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string sha = ComicArchiveManifest.RequireSha256(expectedSha);
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".cbz", StringComparison.OrdinalIgnoreCase))
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        if (expectedLength < 22 || expectedLength > _limits.MaximumArchiveBytes)
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        FileStream? file = null;
        ZipArchive? archive = null;
        try
        {
            // Held for the session. On Windows FileShare.Read denies replacement,
            // deletion and writers while pages are addressed by this manifest.
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.RandomAccess);
            if (file.Length != expectedLength) throw new ComicException(ComicErrorCode.SourceChanged);
            byte[] actualSha = await SHA256.HashDataAsync(file, token);
            if (!StringComparer.Ordinal.Equals(Convert.ToHexString(actualSha), sha))
                throw new ComicException(ComicErrorCode.SourceChanged);
            IReadOnlyList<CbzZipMember> members = await CbzZipPreflight.ReadAsync(file, _limits, token);
            file.Position = 0;
            archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true, new UTF8Encoding(false, true));
            if (archive.Entries.Count != members.Count) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            var pages = new List<ComicPageManifest>();
            var pageTimes = new Dictionary<Guid, ComicSourceTimeFacts>();
            var headers = new CbzHeaderBudget(_limits);
            for (int index = 0; index < members.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                ZipArchiveEntry entry = archive.Entries[index];
                CbzZipMember member = members[index];
                if (entry.FullName != member.Name || entry.Length != member.Length
                    || entry.CompressedLength != member.CompressedLength || entry.Crc32 != member.Crc32)
                    throw new ComicException(ComicErrorCode.ArchiveInvalid);
                if (entry.FullName.EndsWith('/')) continue;
                string extension = Path.GetExtension(entry.FullName).ToLowerInvariant();
                ComicImageFormat? format = extension switch
                { ".png" => ComicImageFormat.Png, ".jpg" or ".jpeg" => ComicImageFormat.Jpeg, _ => null };
                if (format is null)
                {
                    if (extension is ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff" or ".avif")
                        throw new ComicException(ComicErrorCode.PageUnsupported);
                    continue; // Non-image metadata remains unopened and unexecuted.
                }
                if (entry.Length > _limits.MaximumPageBytes) throw new ComicException(ComicErrorCode.ArchiveLimit);
                if (entry.Length < (format == ComicImageFormat.Png ? 33 : 4)) throw new ComicException(ComicErrorCode.PageCorrupt);
                (int width, int height) dimensions;
                try
                {
                    using Stream image = entry.Open();
                    CbzReadLimits headerLimits = _limits with
                    { MaximumPageHeaderBytes = (int)Math.Min(_limits.MaximumPageHeaderBytes, entry.Length) };
                    dimensions = await CbzImageValidation.HeaderAsync(image, format.Value, headerLimits, headers, token);
                }
                catch (ComicException) { throw; }
                catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
                { throw new ComicException(ComicErrorCode.PageCorrupt, error); }
                Guid pageId = ComicPageIdentity.Create(sha, index, entry.FullName);
                pages.Add(new(pageId, index, pages.Count,
                    entry.FullName, format.Value, entry.Length, entry.CompressedLength, entry.Crc32,
                    dimensions.width, dimensions.height));
                pageTimes.Add(pageId, ComicSourceTimeFacts.FromZipDos((ushort)(member.DosLastWrite >> 16),
                    (ushort)(member.DosLastWrite & ushort.MaxValue)));
            }
            if (pages.Count == 0) throw new ComicException(ComicErrorCode.PageUnsupported);
            var manifest = new ComicArchiveManifest(sha, expectedLength, pages, pageTimes);
            if (expected is not null && !manifest.Pages.SequenceEqual(expected.Pages))
                throw new ComicException(ComicErrorCode.SourceChanged);
            return new Session(file, archive, manifest, _limits);
        }
        catch (Exception error)
        {
            try { archive?.Dispose(); }
            catch (Exception cleanup) { error.Data["comics.archive_cleanup_failure"] = cleanup; }
            try { if (file is not null) await file.DisposeAsync(); }
            catch (Exception cleanup) { error.Data["comics.file_cleanup_failure"] = cleanup; }
            if (error is OperationCanceledException or ComicException) throw;
            if (error is FileNotFoundException or DirectoryNotFoundException)
                throw new ComicException(ComicErrorCode.SourceMissing, error);
            if (error is InvalidDataException or EndOfStreamException or ArgumentException or NotSupportedException or OverflowException)
                throw new ComicException(ComicErrorCode.ArchiveInvalid, error);
            if (error is IOException or UnauthorizedAccessException)
                throw new ComicException(ComicErrorCode.SourceUnavailable, error);
            throw;
        }
    }

    private sealed class Session(FileStream file, ZipArchive archive, ComicArchiveManifest manifest,
        CbzReadLimits limits) : IComicPageSession
    {
        private readonly SemaphoreSlim _io = new(1, 1);
        private readonly SemaphoreSlim _slots = new(limits.MaximumOpenPages, limits.MaximumOpenPages);
        private readonly CancellationTokenSource _lifetime = new();
        private int _closed;
        public ComicArchiveManifest Manifest => manifest;
        public async Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
            ComicPageManifest page = manifest.Pages.SingleOrDefault(value => value.PageId == pageId)
                ?? throw new ComicException(ComicErrorCode.PageNotFound);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            await _slots.WaitAsync(linked.Token);
            bool transferred = false, acquired = false;
            try
            {
                await _io.WaitAsync(linked.Token); acquired = true;
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
                byte[] bytes = new byte[checked((int)page.Length)];
                try
                {
                    using Stream input = archive.Entries[page.EntryIndex].Open();
                    await input.ReadExactlyAsync(bytes, linked.Token);
                    byte[] overflow = new byte[1];
                    if (await input.ReadAsync(overflow, linked.Token) != 0)
                        throw new ComicException(ComicErrorCode.PageCorrupt);
                    await CbzImageValidation.ValidateAsync(bytes, page, limits, linked.Token);
                }
                catch (ComicException) { throw; }
                catch (Exception error) when (error is IOException or InvalidDataException)
                { throw new ComicException(ComicErrorCode.PageCorrupt, error); }
                var result = new ComicPageContent(page.PageId, page.Format, page.Width, page.Height,
                    new PageStream(bytes, _slots));
                transferred = true;
                return result;
            }
            finally
            {
                if (acquired) _io.Release();
                if (!transferred) _slots.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _lifetime.Cancel();
            await _io.WaitAsync(CancellationToken.None);
            Exception? failure = null;
            try { archive.Dispose(); }
            catch (Exception error) { failure = error; }
            try { await file.DisposeAsync(); }
            catch (Exception error)
            {
                if (failure is null) failure = error;
                else failure.Data["comics.file_cleanup_failure"] = error;
            }
            finally { _io.Release(); _lifetime.Dispose(); }
            // Slot semaphores stay usable until any outstanding memory page has
            // released its permit. No OS wait handles are requested from them.
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class PageStream(byte[] bytes, SemaphoreSlim slots) : Stream
    {
        private byte[]? _bytes = bytes;
        private int _position;
        private byte[] Buffer => _bytes ?? throw new ObjectDisposedException(nameof(PageStream));
        public override bool CanRead => _bytes is not null;
        public override bool CanSeek => CanRead;
        public override bool CanWrite => false;
        public override long Length => Buffer.Length;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            byte[] source = Buffer;
            int count = Math.Min(buffer.Length, source.Length - _position);
            source.AsSpan(_position, count).CopyTo(buffer); _position += count; return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); return ValueTask.FromResult(Read(buffer.Span)); }
        public override long Seek(long offset, SeekOrigin origin)
        {
            long position = checked((origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => _position,
                SeekOrigin.End => Buffer.Length, _ => throw new ArgumentOutOfRangeException(nameof(origin)) }) + offset);
            if (position < 0 || position > Buffer.Length) throw new IOException("comics.page_seek_out_of_range");
            _position = (int)position; return position;
        }
        public override void Flush() { _ = Buffer; }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _bytes, null) is not null) slots.Release();
            base.Dispose(disposing);
        }
        public override ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
