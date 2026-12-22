using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Actual common content consumer for an explicitly published library payload.</summary>
public sealed class LibraryComicContentSource
{
    public ComicLibraryBinding Binding { get; }
    private readonly IComicSourceReader _reader;
    private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration? _producer;
    private readonly Action<IAsyncDisposable> _retainUnknown;
    private readonly Action<IAsyncDisposable> _released;
    public LibraryComicContentSource(ComicLibraryBinding binding, IComicSourceReader reader)
        : this(binding, reader, null, _ => { }, _ => { }) { }
    internal LibraryComicContentSource(ComicLibraryBinding binding, IComicSourceReader reader,
        LibraryLifecycleContentUseRegistry.ProducerRegistration? producer,
        Action<IAsyncDisposable> retainUnknown, Action<IAsyncDisposable> released)
    {
        Binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _producer = producer; _retainUnknown = retainUnknown; _released = released;
    }
    public async Task<IComicSourceSession> OpenAsync(Guid assetId, string libraryRelativePayload,
        ComicSourceManifest manifest, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(manifest);
        if (assetId == Guid.Empty) throw new ComicException(ComicErrorCode.NotFound);
        ILibraryLifecycleReadUse? use = null;
        IComicSourceSession? session = null;
        try
        {
            if (_producer is not null)
            {
                use = await _producer.AcquireForAssetAsync(assetId, cancellationToken);
                use.EnsureActive();
                if (use.AssetId != assetId || use.LibraryRoot is not { AncestryVerified: true } library
                    || !SamePath(library.CanonicalPath, Binding.LibraryRoot) || !SamePath(use.DatabasePath, Binding.DatabasePath)
                    || !StringComparer.OrdinalIgnoreCase.Equals(use.NormalizedRelativePath?.Replace('\\', '/'), libraryRelativePayload.Replace('\\', '/')))
                    throw new ComicException(ComicErrorCode.ContextMismatch);
            }
            string path = LibraryComicPageSource.ResolvePath(Binding, libraryRelativePayload);
            session = await _reader.OpenAsync(new(manifest.Kind, path), manifest, cancellationToken);
            if (use is null) return session; // Standalone component path registers no production producer/readiness.
            use.EnsureActive();
            return HoldSession(session, use, _retainUnknown, _released);
        }
        catch (Exception primary)
        {
            var pending = new PendingOpen(session, use, _released);
            try { await pending.DisposeAsync(); }
            catch (Exception cleanup) { _retainUnknown(pending); primary.Data["comics.read_use_cleanup_failure"] = cleanup; }
            throw;
        }
    }
    private static bool SamePath(string first, string second) => StringComparer.OrdinalIgnoreCase.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)));

    internal void RetainRelatedOwnedResource(IAsyncDisposable resource) => _retainUnknown(resource);
    internal void ReleaseRelatedOwnedResource(IAsyncDisposable resource) => _released(resource);

    internal static IComicSourceSession HoldSession(IComicSourceSession pages, ILibraryLifecycleReadUse use,
        Action<IAsyncDisposable> retainUnknown, Action<IAsyncDisposable> released) => new HeldSession(pages, use, retainUnknown, released);

    private sealed class PendingOpen(IComicSourceSession? pages, ILibraryLifecycleReadUse? use,
        Action<IAsyncDisposable> released) : IAsyncDisposable
    {
        private IComicSourceSession? _pages = pages;
        private ILibraryLifecycleReadUse? _use = use;
        public async ValueTask DisposeAsync()
        {
            if (_pages is not null) { await _pages.DisposeAsync(); _pages = null; }
            if (_use is not null) { await _use.DisposeAsync(); _use = null; }
            released(this);
        }
    }

    private sealed class HeldSession(IComicSourceSession pages, ILibraryLifecycleReadUse use,
        Action<IAsyncDisposable> retainUnknown, Action<IAsyncDisposable> released) : IComicSourceSession
    {
        private readonly object _sync = new();
        private readonly SemaphoreSlim _close = new(1, 1);
        private readonly CancellationTokenSource _lifetime = new();
        private TaskCompletionSource _drained = Completed();
        private readonly HashSet<HeldPageStream> _pages = [];
        private readonly List<ComicPageContent> _failedOpenPages = [];
        private int _pending;
        private bool _closing, _pagesClosed, _useClosed, _done;
        public ComicSourceManifest Manifest => pages.Manifest;
        public async Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_closing, this);
                if (_pending++ == 0) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            ComicPageContent? page = null;
            HeldPageStream? held = null;
            try
            {
                use.EnsureActive();
                page = await pages.OpenPageAsync(pageId, linked.Token);
                held = new(page.Content, this);
                lock (_sync) _pages.Add(held);
                return new(page.PageId, page.Format, page.Width, page.Height, held);
            }
            catch (Exception primary)
            {
                if (held is not null)
                {
                    try { await held.DisposeAsync(); }
                    catch (Exception cleanup) { primary.Data["comics.page_close_failure"] = cleanup; }
                }
                else
                {
                    bool closed = page is null;
                    if (page is not null)
                    {
                        try { await page.DisposeAsync(); closed = true; }
                        catch (Exception cleanup)
                        {
                            lock (_sync) _failedOpenPages.Add(page);
                            primary.Data["comics.page_close_failure"] = cleanup; Unknown(cleanup);
                        }
                    }
                    if (closed) EndPage();
                }
                throw;
            }
        }
        private void EndPage(HeldPageStream? page = null)
        {
            lock (_sync)
            {
                if (page is not null && !_pages.Remove(page)) return;
                if (--_pending == 0) _drained.TrySetResult();
            }
        }
        private void Unknown(Exception error)
        {
            lock (_sync) { _drained.TrySetException(error); _ = _drained.Task.Exception; }
            retainUnknown(this);
        }
        public async ValueTask DisposeAsync()
        {
            await _close.WaitAsync(CancellationToken.None);
            try
            {
                if (_done) return;
                lock (_sync) _closing = true;
                Exception? cancellationFailure = null;
                try { _lifetime.Cancel(); } catch (Exception error) { cancellationFailure = error; }
                try
                {
                    ComicPageContent[] failed;
                    HeldPageStream[] requested;
                    lock (_sync) { failed = _failedOpenPages.ToArray(); requested = _pages.Where(page => page.CloseRequested).ToArray(); }
                    foreach (ComicPageContent page in failed)
                    {
                        await page.DisposeAsync();
                        lock (_sync) _failedOpenPages.Remove(page);
                        EndPage();
                    }
                    // Only retry pages whose borrower already requested close.
                    // Other live pages must be returned by their real consumer.
                    foreach (HeldPageStream page in requested) await page.DisposeAsync();
                    Task pending;
                    lock (_sync) pending = _pending == 0 ? Task.CompletedTask : _drained.Task;
                    await pending;
                    if (!_pagesClosed) { await pages.DisposeAsync(); _pagesClosed = true; }
                    if (!_useClosed) { await use.DisposeAsync(); _useClosed = true; }
                }
                catch { retainUnknown(this); throw; }
                _done = true; _lifetime.Dispose(); released(this);
                if (cancellationFailure is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancellationFailure).Throw();
            }
            finally { _close.Release(); }
        }
        private static TaskCompletionSource Completed()
        { var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); result.SetResult(); return result; }

        private sealed class HeldPageStream(Stream inner, HeldSession owner) : Stream
        {
            private readonly SemaphoreSlim _io = new(1, 1);
            private int _closing;
            private bool _closed;
            internal bool CloseRequested => Volatile.Read(ref _closing) != 0;
            public override bool CanRead => Volatile.Read(ref _closing) == 0;
            public override bool CanSeek => CanRead && inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length { get { _io.Wait(); try { Check(); return inner.Length; } finally { _io.Release(); } } }
            public override long Position { get { _io.Wait(); try { Check(); return inner.Position; } finally { _io.Release(); } }
                set { _io.Wait(); try { Check(); inner.Position = value; } finally { _io.Release(); } } }
            private void Check() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing) != 0, this);
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> buffer)
            { _io.Wait(); try { Check(); return inner.Read(buffer); } finally { _io.Release(); } }
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            { await _io.WaitAsync(cancellationToken); try { Check(); return await inner.ReadAsync(buffer, cancellationToken); } finally { _io.Release(); } }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
                ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
            public override long Seek(long offset, SeekOrigin origin)
            { _io.Wait(); try { Check(); return inner.Seek(offset, origin); } finally { _io.Release(); } }
            public override void Flush() { Check(); }
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                if (!disposing) return;
                Interlocked.Exchange(ref _closing, 1); _io.Wait();
                try
                {
                    if (_closed) return;
                    try { inner.Dispose(); }
                    catch (Exception error) { owner.Unknown(error); throw; }
                    _closed = true; owner.EndPage(this);
                }
                finally { _io.Release(); }
                base.Dispose(disposing);
            }
            public override async ValueTask DisposeAsync()
            {
                Interlocked.Exchange(ref _closing, 1); await _io.WaitAsync(CancellationToken.None);
                try
                {
                    if (_closed) return;
                    try { await inner.DisposeAsync(); }
                    catch (Exception error) { owner.Unknown(error); throw; }
                    _closed = true; owner.EndPage(this);
                }
                finally { _io.Release(); }
            }
        }
    }
}
