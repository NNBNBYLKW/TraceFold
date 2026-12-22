using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class InboxStartupGateTests
{
    [Fact]
    public async Task Initializing_waits_for_background_ready_signal()
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        using var gate = new InboxStartupGate(
            startup,
            TestContext.Current.CancellationToken);

        Assert.False(gate.Completion.IsCompleted);
        Assert.Equal(1, startup.SubscriptionCount);

        await Task.Run(
            () => startup.Publish(StartupState.Ready),
            TestContext.Current.CancellationToken);
        InboxStartupGateOutcome outcome =
            await gate.Completion.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(InboxStartupGateOutcome.Ready, outcome);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Theory]
    [InlineData(StartupState.SetupRequired)]
    [InlineData(StartupState.Failed)]
    public async Task Current_terminal_startup_completes_typed_signal(
        StartupState state)
    {
        var startup = new TestStartupCoordinator(state);
        using var gate = new InboxStartupGate(
            startup,
            TestContext.Current.CancellationToken);

        InboxStartupGateOutcome outcome =
            await gate.Completion.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ExpectedOutcome(state), outcome);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Theory]
    [InlineData(StartupState.SetupRequired)]
    [InlineData(StartupState.Failed)]
    public async Task Terminal_transition_stops_wait_with_typed_signal(
        StartupState state)
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        using var gate = new InboxStartupGate(
            startup,
            TestContext.Current.CancellationToken);

        startup.Publish(state);
        InboxStartupGateOutcome outcome =
            await gate.Completion.WaitAsync(TestContext.Current.CancellationToken);
        startup.Publish(StartupState.Ready);

        Assert.Equal(ExpectedOutcome(state), outcome);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Fact]
    public async Task Current_ready_completes_once()
    {
        var startup = new TestStartupCoordinator(StartupState.Ready);
        using var gate = new InboxStartupGate(
            startup,
            TestContext.Current.CancellationToken);

        InboxStartupGateOutcome outcome =
            await gate.Completion.WaitAsync(TestContext.Current.CancellationToken);
        startup.Publish(StartupState.Ready);

        Assert.Equal(InboxStartupGateOutcome.Ready, outcome);
        Assert.Equal(0, startup.SubscriptionCount);
    }

    [Fact]
    public async Task Ready_during_subscription_is_not_missed_or_duplicated()
    {
        var startup = new TestStartupCoordinator(
            StartupState.Initializing,
            publishReadyOnSubscribe: true);
        using var gate = new InboxStartupGate(
            startup,
            TestContext.Current.CancellationToken);

        InboxStartupGateOutcome outcome =
            await gate.Completion.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(InboxStartupGateOutcome.Ready, outcome);
        Assert.Equal(0, startup.SubscriptionCount);
    }

    [Fact]
    public async Task Cancellation_unsubscribes_and_rejects_late_ready()
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        using var cancellation = new CancellationTokenSource();
        using var gate = new InboxStartupGate(
            startup,
            cancellation.Token);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => gate.Completion);
        startup.Publish(StartupState.Ready);

        Assert.Equal(0, startup.SubscriptionCount);
        Assert.False(gate.Completion.IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("load")]
    [InlineData("start")]
    public async Task Page_open_failure_is_retryable_only_through_a_fresh_ready_sequence(string failAt)
    {
        var startup = new TestStartupCoordinator(StartupState.Ready);
        var token = TestContext.Current.CancellationToken;
        var events = new List<string>();
        bool fail = true;
        void Step(string name)
        {
            events.Add(name);
            if (fail && name == failAt)
                throw new IOException("private-space-name");
        }
        InboxPageStartupSequence Create() => new(
            startup, token, () => true,
            _ => { Step("stop"); return Task.CompletedTask; },
            _ => { Step("load"); return Task.CompletedTask; },
            () => Step("start"));

        using (var attempt = Create())
            Assert.False(await attempt.RunAsync());
        Assert.Equal(failAt, events[^1]);
        Assert.Equal(0, startup.SubscriptionCount);

        fail = false;
        events.Clear();
        using (var retry = Create())
            Assert.True(await retry.RunAsync());
        Assert.Equal(["stop", "load", "start"], events);
        Assert.Equal(0, startup.InitializeCallCount);
        Assert.Equal(0, startup.SubscriptionCount);
    }

    [Theory]
    [InlineData("stop", StartupState.Failed)]
    [InlineData("load", StartupState.SetupRequired)]
    [InlineData("load", StartupState.Initializing)]
    public async Task Page_open_cannot_use_previous_ready_after_an_await(string step, StartupState changed)
    {
        var startup = new TestStartupCoordinator(StartupState.Ready);
        var token = TestContext.Current.CancellationToken;
        var release = NewCompletion();
        int loads = 0;
        int starts = 0;
        using var sequence = new InboxPageStartupSequence(
            startup, token, () => true,
            _ => step == "stop" ? release.Task : Task.CompletedTask,
            _ => { loads++; return release.Task; },
            () => starts++);

        Task<bool> open = sequence.RunAsync();
        await Task.Run(() => startup.Publish(changed), token);
        release.TrySetResult();
        Assert.False(await open.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.Equal(step == "stop" ? 0 : 1, loads);
        Assert.Equal(0, starts);
        Assert.Equal(0, startup.SubscriptionCount);
    }

    [Fact]
    public async Task Page_open_late_failure_after_unload_does_not_escape_or_refresh()
    {
        var startup = new TestStartupCoordinator(StartupState.Ready);
        var release = NewCompletion();
        using var cancellation = new CancellationTokenSource();
        int starts = 0;
        using var sequence = new InboxPageStartupSequence(
            startup, cancellation.Token, () => true,
            _ => Task.CompletedTask, _ => release.Task, () => starts++);

        Task<bool> opening = sequence.RunAsync();
        cancellation.Cancel();
        sequence.Dispose();
        release.TrySetException(new IOException("private-space-name"));
        Assert.False(await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(0, starts);
        Assert.Equal(0, startup.SubscriptionCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_or_disposed_attempt_cannot_load_or_start_twice(bool dispose)
    {
        var startup = new TestStartupCoordinator(StartupState.Ready);
        var token = TestContext.Current.CancellationToken;
        var release = NewCompletion();
        int loads = 0;
        int starts = 0;
        using var attempt = new InboxPageStartupSequence(
            startup, token, () => true, _ => Task.CompletedTask,
            _ => { loads++; return release.Task; }, () => starts++);

        Task<bool> opening = attempt.RunAsync();
        Assert.False(await attempt.RunAsync().WaitAsync(TimeSpan.FromSeconds(5), token));
        if (dispose)
            attempt.Dispose();
        release.TrySetResult();
        Assert.Equal(!dispose, await opening.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.False(await attempt.RunAsync());
        Assert.Equal(1, loads);
        Assert.Equal(dispose ? 0 : 1, starts);
        Assert.Equal(0, startup.SubscriptionCount);
    }

    [Fact]
    public async Task Ready_after_stop_loads_and_refreshes_once()
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        var stopStarted = NewCompletion();
        var stopRelease = NewCompletion();
        int loads = 0;
        int refreshes = 0;
        using var sequence = new InboxPageStartupSequence(
            startup,
            TestContext.Current.CancellationToken,
            () => true,
            _ =>
            {
                stopStarted.TrySetResult();
                return stopRelease.Task;
            },
            _ =>
            {
                loads++;
                return Task.CompletedTask;
            },
            () => refreshes++);

        Task run = sequence.RunAsync();
        await stopStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        await Task.Run(
            () => startup.Publish(StartupState.Ready),
            TestContext.Current.CancellationToken);
        stopRelease.TrySetResult();
        await run.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, loads);
        Assert.Equal(1, refreshes);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Theory]
    [InlineData(StartupState.SetupRequired)]
    [InlineData(StartupState.Failed)]
    public async Task Terminal_signal_after_stop_does_not_load(
        StartupState state)
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        int loads = 0;
        int refreshes = 0;
        using var sequence = new InboxPageStartupSequence(
            startup,
            TestContext.Current.CancellationToken,
            () => true,
            _ => Task.CompletedTask,
            _ =>
            {
                loads++;
                return Task.CompletedTask;
            },
            () => refreshes++);

        Task run = sequence.RunAsync();
        await Task.Run(
            () => startup.Publish(state),
            TestContext.Current.CancellationToken);
        await run.WaitAsync(TestContext.Current.CancellationToken);
        startup.Publish(StartupState.Ready);

        Assert.Equal(0, loads);
        Assert.Equal(0, refreshes);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Fact]
    public async Task Stop_await_unload_blocks_background_ready_and_unsubscribes()
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        using var cancellation = new CancellationTokenSource();
        var stopStarted = NewCompletion();
        var stopRelease = NewCompletion();
        bool current = true;
        int loads = 0;
        int refreshes = 0;
        using var sequence = new InboxPageStartupSequence(
            startup,
            cancellation.Token,
            () => current,
            _ =>
            {
                stopStarted.TrySetResult();
                return stopRelease.Task;
            },
            _ =>
            {
                loads++;
                return Task.CompletedTask;
            },
            () => refreshes++);

        Task run = sequence.RunAsync();
        await stopStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        await Task.Run(
            () => startup.Publish(StartupState.Ready),
            TestContext.Current.CancellationToken);
        current = false;
        cancellation.Cancel();
        sequence.Dispose();
        startup.Publish(StartupState.Ready);
        stopRelease.TrySetResult();
        await run.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, loads);
        Assert.Equal(0, refreshes);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Fact]
    public async Task Reload_during_previous_stop_leaves_only_new_lifetime_active()
    {
        var startup = new TestStartupCoordinator(StartupState.Initializing);
        using var oldCancellation = new CancellationTokenSource();
        using var newCancellation = new CancellationTokenSource();
        var oldStopStarted = NewCompletion();
        var oldStopRelease = NewCompletion();
        var newStopStarted = NewCompletion();
        var newStopRelease = NewCompletion();
        bool oldCurrent = true;
        bool newCurrent = true;
        int loads = 0;
        int refreshes = 0;
        using var oldSequence = new InboxPageStartupSequence(
            startup,
            oldCancellation.Token,
            () => oldCurrent,
            _ =>
            {
                oldStopStarted.TrySetResult();
                return oldStopRelease.Task;
            },
            _ =>
            {
                loads++;
                return Task.CompletedTask;
            },
            () => refreshes++);
        using var newSequence = new InboxPageStartupSequence(
            startup,
            newCancellation.Token,
            () => newCurrent,
            _ =>
            {
                newStopStarted.TrySetResult();
                return newStopRelease.Task;
            },
            _ =>
            {
                loads++;
                return Task.CompletedTask;
            },
            () => refreshes++);

        Task oldRun = oldSequence.RunAsync();
        await oldStopStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        oldCurrent = false;
        oldCancellation.Cancel();
        oldSequence.Dispose();

        Task newRun = newSequence.RunAsync();
        await newStopStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        await Task.Run(
            () => startup.Publish(StartupState.Ready),
            TestContext.Current.CancellationToken);

        oldStopRelease.TrySetResult();
        newStopRelease.TrySetResult();
        await Task.WhenAll(oldRun, newRun).WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, loads);
        Assert.Equal(1, refreshes);
        Assert.Equal(0, startup.SubscriptionCount);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    private static InboxStartupGateOutcome ExpectedOutcome(
        StartupState state) =>
        state switch
        {
            StartupState.SetupRequired =>
                InboxStartupGateOutcome.SetupRequired,
            StartupState.Failed => InboxStartupGateOutcome.Failed,
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };

    private static TaskCompletionSource NewCompletion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class TestStartupCoordinator(
        StartupState initialState,
        bool publishReadyOnSubscribe = false) : IStartupCoordinator
    {
        private EventHandler<StartupStatus>? _statusChanged;
        private int _publishedReadyOnSubscribe;

        public StartupStatus Current { get; private set; } = Status(initialState);

        public int SubscriptionCount { get; private set; }

        public int InitializeCallCount { get; private set; }

        public event EventHandler<StartupStatus>? StatusChanged
        {
            add
            {
                _statusChanged += value;
                SubscriptionCount++;
                if (publishReadyOnSubscribe
                    && Interlocked.Exchange(
                        ref _publishedReadyOnSubscribe,
                        1) == 0)
                {
                    Current = Status(StartupState.Ready);
                    _statusChanged?.Invoke(this, Current);
                }
            }
            remove
            {
                _statusChanged -= value;
                SubscriptionCount--;
            }
        }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            InitializeCallCount++;
            return Task.CompletedTask;
        }

        public void Publish(StartupState state)
        {
            Current = Status(state);
            _statusChanged?.Invoke(this, Current);
        }

        private static StartupStatus Status(StartupState state) =>
            new(state, state.ToString(), []);
    }
}
