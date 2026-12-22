using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class TrackedMediaPreviewResolverTests
{
    [Fact]
    public async Task Drain_waits_until_preview_and_file_check_finish()
    {
        var inner = new DeferredPreviewResolver();
        var operations = new MediaOperationCoordinator();
        var resolver = new TrackedMediaPreviewResolver(
            inner,
            operations);

        Task<PreviewDescriptor> preview = resolver.ResolveAsync(
            Owner(),
            TestContext.Current.CancellationToken);
        await inner.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task drain = operations.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);

        Assert.False(drain.IsCompleted);
        Assert.Equal(1, inner.CallCount);

        inner.Release.TrySetResult(
            new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true));
        PreviewDescriptor result = await preview.WaitAsync(
            TestContext.Current.CancellationToken);
        await drain.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Exists);
    }

    [Fact]
    public async Task Drain_cancels_preview_and_waits_for_handler_to_exit()
    {
        var inner = new CancellationObservingPreviewResolver();
        var operations = new MediaOperationCoordinator();
        var resolver = new TrackedMediaPreviewResolver(
            inner,
            operations);

        Task<PreviewDescriptor> preview = resolver.ResolveAsync(
            Owner(),
            CancellationToken.None);
        await inner.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task drain = operations.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => preview.WaitAsync(TestContext.Current.CancellationToken));
        await drain.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(inner.Canceled.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Closed_admission_rejects_preview_without_calling_inner()
    {
        var inner = new DeferredPreviewResolver();
        var operations = new MediaOperationCoordinator();
        var resolver = new TrackedMediaPreviewResolver(
            inner,
            operations);
        await operations.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<MediaOperationRejectedException>(
            () => resolver.ResolveAsync(
                Owner(),
                TestContext.Current.CancellationToken));

        Assert.Equal(0, inner.CallCount);
    }

    [Fact]
    public async Task Preview_failure_releases_the_drain_lease()
    {
        var operations = new MediaOperationCoordinator();
        var resolver = new TrackedMediaPreviewResolver(
            new ThrowingPreviewResolver(),
            operations);

        await Assert.ThrowsAsync<IOException>(
            () => resolver.ResolveAsync(
                Owner(),
                TestContext.Current.CancellationToken));

        await operations.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Held_read_use_does_not_fall_back_to_an_unbound_legacy_preview()
    {
        var resolver = new TrackedMediaPreviewResolver(
            new FixedPreviewResolver(),
            new MediaOperationCoordinator());

        await Assert.ThrowsAsync<PreviewNotRegisteredException>(
            () => resolver.ResolveWithReadUseAsync(
                Owner(),
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Held_read_use_survives_media_operation_release_failure()
    {
        var assetId = Guid.NewGuid();
        var readUse = new RecordingReadUse(assetId);
        var mediaLease = new FailingOperationLease
        {
            FailuresRemaining = 1
        };
        var lease = new TrackedMediaPreviewResolver.PreviewReadLease(
            new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true,
                assetId,
                "fixture/preview.png"),
            readUse,
            mediaLease);

        await Assert.ThrowsAsync<IOException>(
            () => lease.DisposeAsync().AsTask());

        Assert.Equal(0, readUse.DisposeAttempts);
        Assert.Equal(1, mediaLease.DisposeAttempts);

        await lease.DisposeAsync();

        Assert.Equal(1, readUse.DisposeAttempts);
        Assert.Equal(2, mediaLease.DisposeAttempts);
    }

    [Fact]
    public async Task Failed_lookup_retains_failed_media_cleanup_for_resolver_dispose_retry()
    {
        var assetId = Guid.NewGuid();
        var readUse = new RecordingReadUse(assetId);
        var mediaLease = new FailingOperationLease
        {
            FailuresRemaining = 1
        };
        var resolver = new TrackedMediaPreviewResolver(
            new ThrowingPreviewResolver(),
            _ => mediaLease,
            (_, _) =>
                ValueTask.FromResult<ILibraryLifecycleReadUse>(readUse));

        await Assert.ThrowsAsync<AggregateException>(
            () => resolver.ResolveWithReadUseAsync(
                Owner(),
                TestContext.Current.CancellationToken));

        Assert.Equal(1, mediaLease.DisposeAttempts);
        Assert.Equal(0, readUse.DisposeAttempts);
        Assert.Equal(1, resolver.PendingCleanupCount);

        await resolver.DisposeAsync();

        Assert.Equal(2, mediaLease.DisposeAttempts);
        Assert.Equal(1, readUse.DisposeAttempts);
        Assert.Equal(0, resolver.PendingCleanupCount);
    }

    [Fact]
    public async Task Failed_lookup_retains_failed_read_use_cleanup_for_resolver_dispose_retry()
    {
        var assetId = Guid.NewGuid();
        var readUse = new RecordingReadUse(assetId)
        {
            FailuresRemaining = 1
        };
        var mediaLease = new FailingOperationLease();
        var resolver = new TrackedMediaPreviewResolver(
            new ThrowingPreviewResolver(),
            _ => mediaLease,
            (_, _) =>
                ValueTask.FromResult<ILibraryLifecycleReadUse>(readUse));

        await Assert.ThrowsAsync<AggregateException>(
            () => resolver.ResolveWithReadUseAsync(
                Owner(),
                TestContext.Current.CancellationToken));

        Assert.Equal(1, mediaLease.DisposeAttempts);
        Assert.Equal(1, readUse.DisposeAttempts);
        Assert.Equal(1, resolver.PendingCleanupCount);

        await resolver.DisposeAsync();

        Assert.Equal(1, mediaLease.DisposeAttempts);
        Assert.Equal(2, readUse.DisposeAttempts);
        Assert.Equal(0, resolver.PendingCleanupCount);
    }

    private static MetadataOwner Owner() =>
        new(MetadataOwnerKind.MediaAsset, Guid.NewGuid());

    private sealed class DeferredPreviewResolver : IMediaPreviewResolver
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<PreviewDescriptor> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount { get; private set; }

        public async Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            _ = cancellationToken;
            CallCount++;
            Started.TrySetResult();
            return await Release.Task;
        }
    }

    private sealed class CancellationObservingPreviewResolver
        : IMediaPreviewResolver
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            Started.TrySetResult();
            try
            {
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
                throw new InvalidOperationException(
                    "Preview cancellation was not observed.");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                Canceled.TrySetResult();
                throw;
            }
        }
    }

    private sealed class ThrowingPreviewResolver : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException<PreviewDescriptor>(
                new IOException("preview failed"));
        }
    }

    private sealed class FixedPreviewResolver : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true));
        }
    }

    private sealed class RecordingReadUse(Guid assetId)
        : ILibraryLifecycleReadUse
    {
        public int DisposeAttempts { get; private set; }

        public int FailuresRemaining { get; set; }

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(
                Guid.Parse("41414141-4141-4141-4141-414141414141")),
            Guid.Parse("42424242-4242-4242-4242-424242424242"));

        public Guid? AssetId { get; } = assetId;

        public string? NormalizedRelativePath { get; } =
            "fixture/preview.png";

        public RootIdentitySnapshot DataRoot => null!;

        public RootIdentitySnapshot? LibraryRoot => null;

        public string DatabasePath => @"T:\fixture\library.db";

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                DisposeAttempts != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            DisposeAttempts++;
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new IOException(
                    "simulated lifecycle read-use release failure");
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingOperationLease : IMediaOperationLease
    {
        public CancellationToken CancellationToken { get; } =
            CancellationToken.None;

        public int FailuresRemaining { get; set; }

        public int DisposeAttempts { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeAttempts++;
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new IOException(
                    "simulated media lease release failure");
            }
            return ValueTask.CompletedTask;
        }
    }
}
