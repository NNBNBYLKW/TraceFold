using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

public sealed class AudioLibrarySessionProviderTests
{
    [Fact]
    public async Task Dispose_retries_same_unadopted_access_after_uncertain_cleanup_failures()
    {
        AudioSpaceBinding binding = Binding();
        var ownerAccess = new FakeAccess(binding);
        var freshAccess = new FakeAccess(binding)
        {
            DisposeFailuresRemaining = 2
        };
        var store = new FakeStore(binding);
        await using var hub = new AudioSessionHub();
        hub.GetOrCreate(
            ownerAccess,
            () => new FakePlayer(),
            out bool ownerTransferred,
            store);
        Assert.True(ownerTransferred);
        var provider = new AudioLibrarySessionProvider(
            new Lazy<IAudioSourceAccessFactory>(
                () => new FakeSourceFactory(freshAccess)),
            new Lazy<IAudioQueueProgressStoreFactory>(
                () => new FakeStoreFactory(store)),
            new Lazy<AudioSessionHub>(() => hub),
            new ImmediateDispatcher());

        AudioException firstFailure = await Assert.ThrowsAsync<AudioException>(
            () => provider.GetOrCreateAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(AudioErrorCode.ReleaseUnknown, firstFailure.Code);
        Assert.Equal(1, freshAccess.DisposeAttempts);
        Assert.False(freshAccess.Disposed);

        AudioException firstDispose = await Assert.ThrowsAsync<AudioException>(
            async () => await provider.DisposeAsync());
        Assert.Equal(AudioErrorCode.ReleaseUnknown, firstDispose.Code);
        Assert.Equal(2, freshAccess.DisposeAttempts);
        Assert.False(freshAccess.Disposed);

        await provider.DisposeAsync();

        Assert.Equal(3, freshAccess.DisposeAttempts);
        Assert.True(freshAccess.Disposed);
        await provider.DisposeAsync();
        Assert.Equal(3, freshAccess.DisposeAttempts);
        Assert.False(ownerAccess.Disposed);
    }

    private static AudioSpaceBinding Binding() => new(
        WriterSessionReference.ForLegacy(
            new LegacyOwnerInstanceId(Guid.NewGuid()),
            Guid.NewGuid(),
            Guid.NewGuid()),
        new RootIdentity(1, "00000000000000000000000000000001"),
        Path.Combine(AppContext.BaseDirectory, "audio.db"),
        Path.Combine(AppContext.BaseDirectory, "audio-library"));

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }

    private sealed class FakeSourceFactory(IAudioSourceAccess access)
        : IAudioSourceAccessFactory
    {
        public Task<IAudioSourceAccess> CreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(access);
        }
    }

    private sealed class FakeStoreFactory(IAudioQueueProgressStore store)
        : IAudioQueueProgressStoreFactory
    {
        public Task<IAudioQueueProgressStore> CreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(store);
        }
    }

    private sealed class FakeStore(AudioSpaceBinding binding)
        : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding { get; } = binding;

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<AudioStoredSession?>(null);
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1));
        }
    }

    private sealed class FakeAccess(AudioSpaceBinding binding)
        : IAudioSourceAccess, IAsyncDisposable
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public int DisposeFailuresRemaining { get; set; }
        public int DisposeAttempts { get; private set; }
        public bool Disposed { get; private set; }

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            DisposeAttempts++;
            if (DisposeFailuresRemaining > 0)
            {
                DisposeFailuresRemaining--;
                throw new IOException("audio.fake_dispose_failure");
            }
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakePlayer : IAudioPlaybackAdapter
    {
        public event Action<AudioPlaybackObservation>? PlaybackChanged
        {
            add { }
            remove { }
        }

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StopAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
