using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Desktop.Services;

public interface IPreviewReadLeaseCancellation
{
    CancellationToken CancellationToken { get; }
}

/// <summary>
/// Keeps ordinary media preview lookup and its file-existence check inside the
/// same drainable operation used by maintenance and shutdown.
/// </summary>
public sealed class TrackedMediaPreviewResolver
    : IMediaPreviewResolver, IAsyncDisposable
{
    private readonly IMediaPreviewResolver _inner;
    private readonly Func<CancellationToken, IMediaOperationLease>
        _beginOperation;
    private readonly Func<Guid, CancellationToken,
        ValueTask<ILibraryLifecycleReadUse>>? _acquireReadUse;
    private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration?
        _lifecycleProducer;
    private readonly object _pendingCleanupSync = new();
    private readonly List<PreviewLeaseCleanup> _pendingCleanups = [];

    public TrackedMediaPreviewResolver(
        IMediaPreviewResolver inner,
        IMediaOperationCoordinator operations,
        LibraryLifecycleContentUseRegistry? lifecycleContentUses = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        ArgumentNullException.ThrowIfNull(operations);
        _beginOperation = operations.Begin;
        LibraryLifecycleContentUseRegistry.ProducerRegistration? producer =
            lifecycleContentUses?.RegisterProducer(
            LibraryLifecycleContentProducer.Preview,
            this);
        _lifecycleProducer = producer;
        _acquireReadUse = producer is null
            ? null
            : (assetId, cancellationToken) =>
                AcquireForAssetAsync(
                    producer,
                    assetId,
                    cancellationToken);
    }

    internal TrackedMediaPreviewResolver(
        IMediaPreviewResolver inner,
        Func<CancellationToken, IMediaOperationLease> beginOperation,
        Func<Guid, CancellationToken,
            ValueTask<ILibraryLifecycleReadUse>> acquireReadUse)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _beginOperation = beginOperation
            ?? throw new ArgumentNullException(nameof(beginOperation));
        _acquireReadUse = acquireReadUse
            ?? throw new ArgumentNullException(nameof(acquireReadUse));
    }

    public async Task<PreviewDescriptor> ResolveAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken)
    {
        await using IMediaOperationLease lease =
            _beginOperation(cancellationToken);
        return await _inner.ResolveAsync(
            owner,
            lease.CancellationToken);
    }

    public async Task<IPreviewReadLease> ResolveWithReadUseAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken)
    {
        return await ResolveWithReadUseCoreAsync(
            owner,
            _inner.ResolveAsync,
            requireEBook: false,
            cancellationToken);
    }

    public async Task<IPreviewReadLease> ResolveForEBookReaderAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken)
    {
        if (_inner is not IEBookReaderPreviewDescriptorResolver readerInner)
        {
            throw new PreviewUnsupportedException(
                "preview.ebook_reader_channel_unavailable");
        }

        return await ResolveWithReadUseCoreAsync(
            owner,
            readerInner.ResolveEBookReaderAsync,
            requireEBook: true,
            cancellationToken);
    }

    private async Task<IPreviewReadLease> ResolveWithReadUseCoreAsync(
        MetadataOwner owner,
        Func<MetadataOwner, CancellationToken, Task<PreviewDescriptor>>
            resolveDescriptor,
        bool requireEBook,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(resolveDescriptor);
        Func<Guid, CancellationToken,
            ValueTask<ILibraryLifecycleReadUse>> acquireReadUse =
            _acquireReadUse
            ?? throw new PreviewNotRegisteredException();
        ILibraryLifecycleReadUse readUse = await acquireReadUse(
            owner.Id,
            cancellationToken);

        IMediaOperationLease? mediaLease = null;
        try
        {
            readUse.EnsureActive();
            mediaLease = _beginOperation(cancellationToken);
            PreviewDescriptor descriptor = await resolveDescriptor(
                owner,
                mediaLease.CancellationToken);
            if (requireEBook
                && descriptor.MediaKind != MediaKind.EBook)
            {
                throw new PreviewUnsupportedException(
                    "preview.ebook_kind_required");
            }
            readUse.EnsureActive();
            if (descriptor.AssetId != owner.Id
                || !StringComparer.Ordinal.Equals(
                    descriptor.NormalizedRelativePath,
                    readUse.NormalizedRelativePath))
            {
                throw new InvalidOperationException(
                    "preview.lifecycle_binding_mismatch");
            }
            return new PreviewReadLease(
                descriptor,
                readUse,
                mediaLease);
        }
        catch (Exception primary)
        {
            var cleanup = new PreviewLeaseCleanup(
                readUse,
                mediaLease);
            Exception? cleanupFailure;
            try
            {
                await cleanup.DisposeAsync();
                cleanupFailure = null;
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
                RetainPendingCleanup(cleanup);
            }

            if (cleanupFailure is not null)
            {
                throw new AggregateException(
                    primary,
                    cleanupFailure);
            }

            ExceptionDispatchInfo.Capture(primary).Throw();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Exception? cleanupFailure = await RetryPendingCleanupsAsync();
        if (cleanupFailure is not null)
            throw cleanupFailure;

        if (_lifecycleProducer is not null)
        {
            await _lifecycleProducer.DisposeAsync();
        }
    }

    internal int PendingCleanupCount
    {
        get
        {
            lock (_pendingCleanupSync)
                return _pendingCleanups.Count;
        }
    }

    private static async ValueTask<ILibraryLifecycleReadUse>
        AcquireForAssetAsync(
            LibraryLifecycleContentUseRegistry.ProducerRegistration producer,
            Guid assetId,
            CancellationToken cancellationToken)
    {
        ILibraryLifecycleReadUse readUse =
            await producer.AcquireForAssetAsync(
                assetId,
                cancellationToken);
        return readUse;
    }

    private void RetainPendingCleanup(PreviewLeaseCleanup cleanup)
    {
        lock (_pendingCleanupSync)
            _pendingCleanups.Add(cleanup);
    }

    private async Task<Exception?> RetryPendingCleanupsAsync()
    {
        PreviewLeaseCleanup[] pending;
        lock (_pendingCleanupSync)
            pending = _pendingCleanups.ToArray();
        if (pending.Length == 0)
            return null;

        var failures = new List<Exception>();
        foreach (PreviewLeaseCleanup cleanup in pending)
        {
            try
            {
                await cleanup.DisposeAsync();
                lock (_pendingCleanupSync)
                    _pendingCleanups.Remove(cleanup);
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        return failures.Count switch
        {
            0 => null,
            1 => failures[0],
            _ => new AggregateException(failures)
        };
    }

    private sealed class PreviewLeaseCleanup(
        ILibraryLifecycleReadUse readUse,
        IMediaOperationLease? mediaLease) : IAsyncDisposable
    {
        private readonly SemaphoreSlim _close = new(1, 1);
        private bool _mediaReleased;
        private bool _readUseReleased;

        public async ValueTask DisposeAsync()
        {
            await _close.WaitAsync();
            try
            {
                if (_readUseReleased)
                    return;

                if (!_mediaReleased && mediaLease is not null)
                {
                    await mediaLease.DisposeAsync();
                    _mediaReleased = true;
                }

                await readUse.DisposeAsync();
                _readUseReleased = true;
            }
            finally
            {
                _close.Release();
            }
        }
    }

    internal sealed class PreviewReadLease(
        PreviewDescriptor descriptor,
        ILibraryLifecycleReadUse readUse,
        IMediaOperationLease mediaLease)
        : IPreviewReadLease, IPreviewReadLeaseCancellation
    {
        private int _disposed;

        public PreviewDescriptor Descriptor { get; } = descriptor;

        public ILibraryLifecycleReadUse ReadUse { get; } = readUse;

        public CancellationToken CancellationToken =>
            mediaLease.CancellationToken;

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
            mediaLease.CancellationToken.ThrowIfCancellationRequested();
            ReadUse.EnsureActive();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.CompareExchange(
                    ref _disposed,
                    1,
                    0) != 0)
            {
                return;
            }

            try
            {
                await mediaLease.DisposeAsync();
            }
            catch (Exception)
            {
                Volatile.Write(ref _disposed, 0);
                throw;
            }

            try
            {
                await ReadUse.DisposeAsync();
            }
            catch (Exception)
            {
                Volatile.Write(ref _disposed, 0);
                throw;
            }
        }
    }
}
