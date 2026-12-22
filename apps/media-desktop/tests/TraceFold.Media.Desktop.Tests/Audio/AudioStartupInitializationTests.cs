using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

public sealed class AudioStartupInitializationTests
{
    [Theory]
    [InlineData(StartupState.Initializing)]
    [InlineData(StartupState.SetupRequired)]
    [InlineData(StartupState.Failed)]
    public async Task Non_ready_startup_does_not_initialize_audio(
        StartupState state)
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(state, "not ready", []));
        var admission = new AudioStartupAdmission();
        int audioInitializations = 0;

        await AudioStartupInitialization.InitializeWhenReadyAsync(
            startup,
            admission,
            _ =>
            {
                audioInitializations++;
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(1, startup.InitializeCallCount);
        Assert.Equal(0, audioInitializations);
    }

    [Fact]
    public async Task Ready_startup_initializes_audio_once()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var admission = new AudioStartupAdmission();
        int audioInitializations = 0;

        await AudioStartupInitialization.InitializeWhenReadyAsync(
            startup,
            admission,
            token =>
            {
                audioInitializations++;
                token.Register(() =>
                    throw new InvalidOperationException(
                        "audio.admission_cancel_callback_failed"));
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(1, startup.InitializeCallCount);
        Assert.Equal(1, audioInitializations);
        Exception? cancellationFailure = admission.BeginClosing();
        Assert.IsType<AggregateException>(cancellationFailure);
        await AudioStartupInitialization.InitializeWhenReadyAsync(
            startup,
            admission,
            _ =>
            {
                audioInitializations++;
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(1, audioInitializations);
    }

    [Fact]
    public async Task Closing_while_startup_is_pending_prevents_audio_resolution()
    {
        var startup = new DeferredStartupCoordinator();
        var admission = new AudioStartupAdmission();
        int audioInitializations = 0;
        Task initialization = AudioStartupInitialization.InitializeWhenReadyAsync(
            startup,
            admission,
            _ =>
            {
                audioInitializations++;
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);
        await startup.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        admission.BeginClosing();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        startup.Complete();
        await initialization.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, audioInitializations);
    }

    private sealed class DeferredStartupCoordinator : IStartupCoordinator
    {
        private readonly TaskCompletionSource _completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public StartupStatus Current { get; private set; } = new(
            StartupState.Initializing,
            "initializing",
            []);

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler<StartupStatus>? StatusChanged;

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await _completion.Task.WaitAsync(cancellationToken);
        }

        public void Publish(StartupStatus status)
        {
            Current = status;
            StatusChanged?.Invoke(this, status);
        }

        public void Complete() => _completion.TrySetResult();
    }
}
