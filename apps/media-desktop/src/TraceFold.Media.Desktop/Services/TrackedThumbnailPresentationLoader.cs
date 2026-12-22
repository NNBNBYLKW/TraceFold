using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using Windows.Storage.Streams;

namespace TraceFold.Media.Desktop.Services;

/// <summary>
/// Opens and decodes a card thumbnail while the same operation lease used by
/// previews and writes remains active. Callers switch the visible ImageSource
/// only after this method returns. The lifecycle read use covers the file open,
/// awaited BitmapImage decode and explicit stream/file close; per Microsoft's
/// SetSourceAsync contract/sample, the decoded image does not retain that source
/// stream. A successful close releases the use, while an unknown close retains
/// the lifecycle and operation blockers rather than pretending completion.
/// </summary>
public interface IThumbnailPresentationLoader
{
    Task<ImageSource?> LoadAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken);
}

public interface IThumbnailPresentationShutdown
{
    void ClearThumbnailPresentations();
}

public sealed class TrackedThumbnailPresentationLoader
    : IThumbnailPresentationLoader, IAsyncDisposable
{
    private readonly MediaPreviewResolver _inner;
    private readonly IMediaOperationCoordinator _operations;
    private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration?
        _lifecycleProducer;
    private readonly Func<Guid, CancellationToken,
        ValueTask<ILibraryLifecycleReadUse>>? _acquireLifecycleUse;
    private readonly Func<FileStream, IRandomAccessStream,
        Task<ImageSource?>> _decode;
    private readonly Func<IRandomAccessStream?, FileStream?, Exception?>
        _closeResources;
    private readonly object _unknownCloseSync = new();
    private readonly List<UnknownThumbnailClose> _unknownCloses = [];

    public TrackedThumbnailPresentationLoader(
        MediaPreviewResolver inner,
        IMediaOperationCoordinator operations,
        LibraryLifecycleContentUseRegistry? lifecycleContentUses = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _operations = operations
            ?? throw new ArgumentNullException(nameof(operations));
        _decode = DecodeAsync;
        _closeResources = CloseResources;
        LibraryLifecycleContentUseRegistry.ProducerRegistration? producer =
            lifecycleContentUses?.RegisterProducer(
            LibraryLifecycleContentProducer.Thumbnail,
            this);
        _lifecycleProducer = producer;
        _acquireLifecycleUse = producer is null
            ? null
            : async (assetId, cancellationToken) =>
                await producer.AcquireForAssetAsync(
                    assetId,
                    cancellationToken);
    }

    internal TrackedThumbnailPresentationLoader(
        MediaPreviewResolver inner,
        IMediaOperationCoordinator operations,
        Func<Guid, CancellationToken, ValueTask<ILibraryLifecycleReadUse>>?
            acquireLifecycleUse,
        Func<FileStream, IRandomAccessStream, Task<ImageSource?>> decode,
        Func<IRandomAccessStream?, FileStream?, Exception?>? closeResources =
            null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _operations = operations
            ?? throw new ArgumentNullException(nameof(operations));
        _acquireLifecycleUse = acquireLifecycleUse;
        _decode = decode ?? throw new ArgumentNullException(nameof(decode));
        _closeResources = closeResources ?? CloseResources;
    }

    public async Task<ImageSource?> LoadAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken)
    {
        ILibraryLifecycleReadUse? lifecycleUse = null;
        IMediaOperationLease? operationLease = null;
        FileStream? file = null;
        IRandomAccessStream? stream = null;
        ImageSource? image = null;
        Exception? primary = null;
        try
        {
            bool isMediaAsset =
                owner.Kind == MetadataOwnerKind.MediaAsset;
            if (isMediaAsset && _acquireLifecycleUse is not null)
            {
                lifecycleUse = await _acquireLifecycleUse(
                    owner.Id,
                    cancellationToken);
                lifecycleUse.EnsureActive();
            }

            operationLease = _operations.Begin(cancellationToken);
            PreviewDescriptor descriptor = await _inner.ResolveAsync(
                owner,
                operationLease.CancellationToken);
            operationLease.CancellationToken.ThrowIfCancellationRequested();
            if (isMediaAsset
                && lifecycleUse is not null
                && (descriptor.AssetId != owner.Id
                    || !StringComparer.Ordinal.Equals(
                        descriptor.NormalizedRelativePath,
                        lifecycleUse.NormalizedRelativePath)))
            {
                throw new InvalidOperationException(
                    "thumbnail.lifecycle_binding_mismatch");
            }

            lifecycleUse?.EnsureActive();
            if (descriptor.Exists)
            {
                file = new FileStream(
                    descriptor.TrustedFullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                stream = file.AsRandomAccessStream();
                image = await _decode(file, stream);
                operationLease.CancellationToken.ThrowIfCancellationRequested();
                lifecycleUse?.EnsureActive();
            }
        }
        catch (Exception exception)
        {
            primary = exception;
        }

        Exception? closeFailure = _closeResources(stream, file);
        if (closeFailure is null)
        {
            stream = null;
            file = null;
        }
        if (closeFailure is not null)
        {
            RetainUnknownClose(
                stream,
                file,
                operationLease,
                lifecycleUse,
                closeFailure);
            if (primary is not null)
            {
                throw new AggregateException(
                    primary,
                    closeFailure);
            }
            throw new InvalidOperationException(
                "thumbnail.resource_close_unknown",
                closeFailure);
        }

        Exception? releaseFailure = await ReleaseLeasesAsync(
            operationLease,
            lifecycleUse);
        if (releaseFailure is not null)
        {
            RetainUnknownClose(
                null,
                null,
                operationLease,
                lifecycleUse,
                releaseFailure);
        }
        if (primary is not null)
        {
            if (releaseFailure is not null)
            {
                throw new AggregateException(
                    primary,
                    releaseFailure);
            }
            Rethrow(primary);
        }
        if (releaseFailure is not null)
        {
            throw releaseFailure;
        }

        return image;
    }

    public async ValueTask DisposeAsync()
    {
        Exception? unresolved = await RetryUnknownClosesAsync();
        if (unresolved is not null)
        {
            throw unresolved;
        }

        if (_lifecycleProducer is not null)
        {
            await _lifecycleProducer.DisposeAsync();
        }
    }

    private static async Task<ImageSource?> DecodeAsync(
        FileStream file,
        IRandomAccessStream stream)
    {
        _ = file;
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    private static Exception? CloseResources(
        IRandomAccessStream? stream,
        FileStream? file)
    {
        Exception? firstFailure = null;
        if (stream is not null)
        {
            try
            {
                stream.Dispose();
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }
        if (file is not null)
        {
            try
            {
                file.Dispose();
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        return firstFailure;
    }

    private void RetainUnknownClose(
        IRandomAccessStream? stream,
        FileStream? file,
        IMediaOperationLease? operationLease,
        ILibraryLifecycleReadUse? lifecycleUse,
        Exception failure)
    {
        lock (_unknownCloseSync)
        {
            _unknownCloses.Add(new UnknownThumbnailClose(
                stream,
                file,
                operationLease,
                lifecycleUse,
                failure));
        }
    }

    private async Task<Exception?> RetryUnknownClosesAsync()
    {
        UnknownThumbnailClose[] snapshot;
        lock (_unknownCloseSync)
        {
            snapshot = _unknownCloses.ToArray();
        }

        var failures = new List<Exception>();
        foreach (UnknownThumbnailClose unknown in snapshot)
        {
            Exception? closeFailure = _closeResources(
                unknown.Stream,
                unknown.File);
            if (closeFailure is not null)
            {
                failures.Add(new AggregateException(
                    unknown.Failure,
                    closeFailure));
                continue;
            }

            unknown.Stream = null;
            unknown.File = null;
            Exception? releaseFailure = await ReleaseLeasesAsync(
                unknown.OperationLease,
                unknown.LifecycleUse);
            if (releaseFailure is not null)
            {
                failures.Add(new AggregateException(
                    unknown.Failure,
                    releaseFailure));
                continue;
            }

            unknown.OperationLease = null;
            unknown.LifecycleUse = null;
            lock (_unknownCloseSync)
            {
                _unknownCloses.Remove(unknown);
            }
        }

        return failures.Count == 0
            ? null
            : new AggregateException(
                "thumbnail.unknown_resource_close",
                failures);
    }

    private static async Task<Exception?> ReleaseLeasesAsync(
        IMediaOperationLease? operationLease,
        ILibraryLifecycleReadUse? lifecycleUse)
    {
        Exception? firstFailure = null;
        if (operationLease is not null)
        {
            try
            {
                await operationLease.DisposeAsync();
            }
            catch (Exception exception)
            {
                return exception;
            }
        }
        if (lifecycleUse is not null)
        {
            try
            {
                await lifecycleUse.DisposeAsync();
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        return firstFailure;
    }

    [DoesNotReturn]
    private static void Rethrow(Exception exception) =>
        ExceptionDispatchInfo.Capture(exception).Throw();

    private sealed class UnknownThumbnailClose(
        IRandomAccessStream? stream,
        FileStream? file,
        IMediaOperationLease? operationLease,
        ILibraryLifecycleReadUse? lifecycleUse,
        Exception failure)
    {
        public IRandomAccessStream? Stream { get; set; } = stream;
        public FileStream? File { get; set; } = file;
        public IMediaOperationLease? OperationLease { get; set; } =
            operationLease;
        public ILibraryLifecycleReadUse? LifecycleUse { get; set; } =
            lifecycleUse;
        public Exception Failure { get; } = failure;
    }
}
