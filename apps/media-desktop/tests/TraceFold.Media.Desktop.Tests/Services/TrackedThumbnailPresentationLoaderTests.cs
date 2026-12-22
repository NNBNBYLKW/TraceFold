using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Services;
using Windows.Storage.Streams;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class TrackedThumbnailPresentationLoaderTests
{
    [Fact]
    public async Task Lifecycle_use_spans_decode_and_is_released_after_stream_close()
    {
        string? path = null;
        Task<ImageSource?>? load = null;
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? primary = null;
        try
        {
            path = Path.GetTempFileName();
            string ownedPath = path;
            await File.WriteAllBytesAsync(
                ownedPath,
                [0x89, 0x50, 0x4E, 0x47],
                TestContext.Current.CancellationToken);
            var owner = new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                Guid.Parse("12121212-1212-1212-1212-121212121212"));
            bool exclusiveOpenSucceeded = false;
            Exception? exclusiveOpenFailure = null;
            var readUse = new RecordingReadUse(
                owner.Id,
                () =>
                {
                    try
                    {
                        using (var probe = new FileStream(
                            ownedPath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.None))
                        {
                            _ = probe;
                        }
                        exclusiveOpenSucceeded = true;
                    }
                    catch (Exception exception)
                    {
                        exclusiveOpenFailure = exception;
                    }
                });
            var operationLease = new RecordingOperationLease();
            var operations = new RecordingOperationCoordinator(
                operationLease);
            var resolver = new MediaPreviewResolver(
                new FixedPreviewPathStore(
                    owner.Id,
                    ownedPath,
                    "thumbnails/image.png"));
            var loader = new TrackedThumbnailPresentationLoader(
                resolver,
                operations,
                (assetId, cancellationToken) =>
                {
                    Assert.Equal(owner.Id, assetId);
                    cancellationToken.ThrowIfCancellationRequested();
                    return ValueTask.FromResult<ILibraryLifecycleReadUse>(
                        readUse);
                },
                async (_, _) =>
                {
                    started.TrySetResult();
                    await release.Task.WaitAsync(
                        TestContext.Current.CancellationToken);
                    return null;
                });

            load = loader.LoadAsync(
                owner,
                TestContext.Current.CancellationToken);
            await started.Task.WaitAsync(
                TestContext.Current.CancellationToken);

            Assert.False(readUse.Disposed);
            Assert.False(operationLease.Disposed);

            release.TrySetResult();
            Assert.Null(await load.WaitAsync(
                TestContext.Current.CancellationToken));

            Assert.True(readUse.Disposed);
            Assert.True(operationLease.Disposed);
            Assert.True(
                exclusiveOpenSucceeded,
                exclusiveOpenFailure?.ToString());
            Assert.Null(exclusiveOpenFailure);
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            release.TrySetResult();
            Exception? cleanup = null;
            if (load is not null)
            {
                try
                {
                    await load;
                }
                catch (Exception exception)
                {
                    if (primary is null)
                    {
                        cleanup = exception;
                    }
                }
            }
            if (path is not null)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception)
                {
                    cleanup = cleanup is null
                        ? exception
                        : new AggregateException(
                            cleanup,
                            exception);
                }
            }

            ThrowTestFailure(primary, cleanup);
        }
    }

    [Fact]
    public async Task Unknown_stream_close_retains_owned_resources_until_retry_succeeds()
    {
        string? path = null;
        Task<ImageSource?>? load = null;
        TrackedThumbnailPresentationLoader? loader = null;
        Exception? primary = null;
        try
        {
            path = Path.GetTempFileName();
            await File.WriteAllBytesAsync(
                path,
                [0x89, 0x50, 0x4E, 0x47],
                TestContext.Current.CancellationToken);
            var owner = new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                Guid.Parse("78787878-7878-7878-7878-787878787878"));
            var readUse = new RecordingReadUse(owner.Id);
            var operationLease = new RecordingOperationLease();
            var resolver = new MediaPreviewResolver(
                new FixedPreviewPathStore(
                    owner.Id,
                    path,
                    "thumbnails/image.png"));
            int closeCalls = 0;
            loader = new TrackedThumbnailPresentationLoader(
                resolver,
                new RecordingOperationCoordinator(operationLease),
                (_, _) => ValueTask.FromResult<ILibraryLifecycleReadUse>(
                    readUse),
                (_, _) => Task.FromResult<ImageSource?>(null),
                (IRandomAccessStream? stream, FileStream? file) =>
                {
                    if (Interlocked.Increment(ref closeCalls) == 1)
                    {
                        return new IOException(
                            "simulated unknown stream close");
                    }

                    stream!.Dispose();
                    file!.Dispose();
                    return null;
                });

            load = loader.LoadAsync(
                owner,
                TestContext.Current.CancellationToken);
            InvalidOperationException failure =
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => load);

            Assert.Equal(
                "thumbnail.resource_close_unknown",
                failure.Message);
            Assert.False(readUse.Disposed);
            Assert.False(operationLease.Disposed);

            await loader.DisposeAsync();

            Assert.True(readUse.Disposed);
            Assert.True(operationLease.Disposed);
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            Exception? cleanup = null;
            if (load is not null)
            {
                try
                {
                    await load;
                }
                catch (Exception)
                {
                    // The expected close-unknown fault is inspected in the
                    // test body; cleanup must still drain the same task.
                }
            }
            if (loader is not null)
            {
                try
                {
                    await loader.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanup = exception;
                }
            }
            if (path is not null)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception)
                {
                    cleanup = cleanup is null
                        ? exception
                        : new AggregateException(
                            cleanup,
                            exception);
                }
            }

            ThrowTestFailure(primary, cleanup);
        }
    }

    [Fact]
    public async Task Inbox_thumbnail_keeps_its_original_path_without_asset_lifecycle_gate()
    {
        string? path = null;
        Task<ImageSource?>? load = null;
        Exception? primary = null;
        try
        {
            path = Path.GetTempFileName();
            await File.WriteAllBytesAsync(
                path,
                [0x89, 0x50, 0x4E, 0x47],
                TestContext.Current.CancellationToken);
            var owner = new MetadataOwner(
                MetadataOwnerKind.InboxItem,
                Guid.Parse("32323232-3232-3232-3232-323232323232"));
            var operationLease = new RecordingOperationLease();
            int lifecycleAcquireCalls = 0;
            var loader = new TrackedThumbnailPresentationLoader(
                new MediaPreviewResolver(
                    new FixedPreviewPathStore(
                        owner.Id,
                        path,
                        "inbox/preview.png")),
                new RecordingOperationCoordinator(operationLease),
                (_, _) =>
                {
                    lifecycleAcquireCalls++;
                    return ValueTask.FromException<ILibraryLifecycleReadUse>(
                        new InvalidOperationException(
                            "Inbox thumbnails must not acquire an asset gate."));
                },
                (_, _) => Task.FromResult<ImageSource?>(null));

            load = loader.LoadAsync(
                owner,
                TestContext.Current.CancellationToken);

            Assert.Null(await load);
            Assert.Equal(0, lifecycleAcquireCalls);
            Assert.True(operationLease.Disposed);
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            Exception? cleanup = null;
            if (load is not null)
            {
                try
                {
                    await load;
                }
                catch (Exception exception)
                {
                    if (primary is null)
                    {
                        cleanup = exception;
                    }
                }
            }
            if (path is not null)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception)
                {
                    cleanup = cleanup is null
                        ? exception
                        : new AggregateException(
                            cleanup,
                            exception);
                }
            }

            ThrowTestFailure(primary, cleanup);
        }
    }

    [Fact]
    public async Task Operation_release_failure_does_not_release_lifecycle_use()
    {
        string? path = null;
        Task<ImageSource?>? load = null;
        TrackedThumbnailPresentationLoader? loader = null;
        Exception? primary = null;
        try
        {
            path = Path.GetTempFileName();
            await File.WriteAllBytesAsync(
                path,
                [0x89, 0x50, 0x4E, 0x47],
                TestContext.Current.CancellationToken);
            var owner = new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                Guid.Parse("90909090-9090-9090-9090-909090909090"));
            var readUse = new RecordingReadUse(owner.Id);
            var operationLease = new RecordingOperationLease
            {
                FailuresRemaining = 1
            };
            loader = new TrackedThumbnailPresentationLoader(
                new MediaPreviewResolver(
                    new FixedPreviewPathStore(
                        owner.Id,
                        path,
                        "thumbnails/image.png")),
                new RecordingOperationCoordinator(operationLease),
                (_, _) => ValueTask.FromResult<ILibraryLifecycleReadUse>(
                    readUse),
                (_, _) => Task.FromResult<ImageSource?>(null));

            load = loader.LoadAsync(
                owner,
                TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() => load);

            Assert.False(readUse.Disposed);
            Assert.False(operationLease.Disposed);

            await loader.DisposeAsync();

            Assert.True(readUse.Disposed);
            Assert.True(operationLease.Disposed);
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            Exception? cleanup = null;
            if (load is not null)
            {
                try
                {
                    await load;
                }
                catch (Exception)
                {
                    // The first release failure is inspected in the test body.
                }
            }
            if (loader is not null)
            {
                try
                {
                    await loader.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanup = exception;
                }
            }
            if (path is not null)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception)
                {
                    cleanup = cleanup is null
                        ? exception
                        : new AggregateException(
                            cleanup,
                            exception);
                }
            }

            ThrowTestFailure(primary, cleanup);
        }
    }

    private static void ThrowTestFailure(
        Exception? primary,
        Exception? cleanup)
    {
        if (primary is not null && cleanup is not null)
        {
            throw new AggregateException(primary, cleanup);
        }

        Exception? failure = primary ?? cleanup;
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class FixedPreviewPathStore(
        Guid assetId,
        string fullPath,
        string relativePath) : IPreviewPathStore
    {
        public Task<PreviewPathRecord?> FindAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<PreviewPathRecord?>(
                owner.Id == assetId
                    ? new PreviewPathRecord(
                        MediaKind.Image,
                        fullPath,
                        assetId,
                        relativePath)
                    : null);
        }
    }

    private sealed class RecordingReadUse(
        Guid assetId,
        Action? onDispose = null)
        : ILibraryLifecycleReadUse
    {
        public bool Disposed { get; private set; }

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(
                Guid.Parse("34343434-3434-3434-3434-343434343434")),
            Guid.Parse("56565656-5656-5656-5656-565656565656"));

        public Guid? AssetId { get; } = assetId;

        public string? NormalizedRelativePath { get; } =
            "thumbnails/image.png";

        public RootIdentitySnapshot DataRoot => null!;

        public RootIdentitySnapshot? LibraryRoot => null;

        public string DatabasePath => @"T:\fixture\library.db";

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
        }

        public ValueTask DisposeAsync()
        {
            onDispose?.Invoke();
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingOperationCoordinator(
        RecordingOperationLease lease) : IMediaOperationCoordinator
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            lease.CancellationToken = cancellationToken;
            return lease;
        }

        public Task StopAcceptingAndDrainAsync(
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class RecordingOperationLease : IMediaOperationLease
    {
        public CancellationToken CancellationToken { get; set; }

        public int FailuresRemaining { get; set; }

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new IOException(
                    "simulated operation dispose failure");
            }

            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
