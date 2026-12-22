using TraceFold.Media.Application.Settings;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class PageRefreshLoopTests
{
    [Fact]
    public async Task Disabled_page_check_waits_for_settings_and_does_not_refresh_immediately()
    {
        var preferences = new MutableScanPreferencesService(ScanPreferences.Default);
        var notifier = new RefreshScheduleNotifier();
        var delay = new ControlledDelayScheduler();
        var loop = new PageRefreshLoop(preferences, notifier, delay);
        var callbackCompleted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int refreshCount = 0;
        loop.Start(_ =>
        {
            refreshCount++;
            callbackCompleted.TrySetResult();
            return Task.CompletedTask;
        });

        await preferences.FirstLoad.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        Assert.Equal(0, delay.CallCount);
        Assert.Equal(0, refreshCount);

        preferences.Current = preferences.Current with
        {
            Schedule = new RefreshSchedule(false, 5, true, 30)
        };
        notifier.Publish();
        ControlledDelay pendingDelay = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(30, pendingDelay.Duration.TotalSeconds);
        Assert.Equal(0, refreshCount);
        pendingDelay.Release();
        await callbackCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await loop.StopAsync();
    }

    [Fact]
    public async Task Settings_change_cancels_the_pending_delay_before_rearming()
    {
        var preferences = new MutableScanPreferencesService(
            new ScanPreferences(
                new RefreshSchedule(false, 5, true, 60),
                null,
                null));
        var notifier = new RefreshScheduleNotifier();
        var delay = new ControlledDelayScheduler();
        var loop = new PageRefreshLoop(preferences, notifier, delay);
        int refreshCount = 0;
        loop.Start(_ =>
        {
            refreshCount++;
            return Task.CompletedTask;
        });
        ControlledDelay first = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(60, first.Duration.TotalSeconds);

        preferences.Current = preferences.Current with
        {
            Schedule = new RefreshSchedule(false, 5, true, 10)
        };
        notifier.Publish();
        ControlledDelay second = await delay.WaitForNextDelayAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
        Assert.Equal(10, second.Duration.TotalSeconds);
        Assert.Equal(0, refreshCount);
        await loop.StopAsync();
    }

    [Fact]
    public async Task Successful_refresh_resets_failure_backoff_to_configured_interval()
    {
        var preferences = new MutableScanPreferencesService(
            new ScanPreferences(
                new RefreshSchedule(false, 5, true, 5),
                null,
                null));
        var notifier = new RefreshScheduleNotifier();
        var delay = new ControlledDelayScheduler();
        var loop = new PageRefreshLoop(preferences, notifier, delay);
        int attempts = 0;
        loop.Start(_ =>
        {
            attempts++;
            return attempts <= 2
                ? Task.FromException(
                    new InvalidOperationException("transient test failure"))
                : Task.CompletedTask;
        });

        ControlledDelay first = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(5, first.Duration.TotalSeconds);
        first.Release();

        ControlledDelay second = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(5, second.Duration.TotalSeconds);
        second.Release();

        ControlledDelay failedBackoff = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(10, failedBackoff.Duration.TotalSeconds);
        failedBackoff.Release();

        ControlledDelay afterSuccess = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(5, afterSuccess.Duration.TotalSeconds);
        await loop.StopAsync();

        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task Concurrent_stop_waits_for_the_same_callback_and_blocks_a_second_loop()
    {
        var preferences = new MutableScanPreferencesService(
            new ScanPreferences(
                new RefreshSchedule(false, 5, true, 5),
                null,
                null));
        var notifier = new RefreshScheduleNotifier();
        var delay = new ControlledDelayScheduler();
        var loop = new PageRefreshLoop(preferences, notifier, delay);
        var callbackStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int firstCallbackCount = 0;
        int secondCallbackCount = 0;
        var secondCallbackCompleted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        loop.Start(async _ =>
        {
            firstCallbackCount++;
            callbackStarted.TrySetResult();
            await releaseCallback.Task;
        });
        ControlledDelay first = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        first.Release();
        await callbackStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Task firstStop = loop.StopAsync();
        Task secondStop = loop.StopAsync();
        loop.Start(_ =>
        {
            secondCallbackCount++;
            return Task.CompletedTask;
        });
        Assert.False(firstStop.IsCompleted);
        Assert.False(secondStop.IsCompleted);
        Assert.Equal(1, delay.CallCount);
        Assert.Equal(1, firstCallbackCount);
        Assert.Equal(0, secondCallbackCount);

        releaseCallback.TrySetResult();
        await Task.WhenAll(firstStop, secondStop).WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        loop.Start(_ =>
        {
            secondCallbackCount++;
            secondCallbackCompleted.TrySetResult();
            return Task.CompletedTask;
        });
        ControlledDelay second = await delay.WaitForNextDelayAsync(
            TestContext.Current.CancellationToken);
        second.Release();
        await secondCallbackCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await loop.StopAsync();

        Assert.Equal(1, firstCallbackCount);
        Assert.Equal(1, secondCallbackCount);
    }

    private sealed class MutableScanPreferencesService(ScanPreferences current)
        : IScanPreferencesService
    {
        private readonly TaskCompletionSource _firstLoad =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ScanPreferences Current { get; set; } = current;

        public Task FirstLoad => _firstLoad.Task;

        public Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            _firstLoad.TrySetResult();
            return Task.FromResult(Current);
        }

        public Task<ScanPreferenceResult> SaveScheduleAsync(
            RefreshSchedule schedule,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            Current = Current with { Schedule = schedule };
            return Task.FromResult(new ScanPreferenceResult(true, Current, null));
        }
    }

    private sealed class ControlledDelayScheduler : IDebounceScheduler
    {
        private readonly object _sync = new();
        private readonly Queue<ControlledDelay> _pending = new();
        private readonly SemaphoreSlim _available = new(0);

        public int CallCount { get; private set; }

        public async Task<ControlledDelay> WaitForNextDelayAsync(
            CancellationToken cancellationToken)
        {
            await _available.WaitAsync(cancellationToken);
            lock (_sync)
            {
                return _pending.Dequeue();
            }
        }

        public async Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            var pending = new ControlledDelay(delay);
            lock (_sync)
            {
                CallCount++;
                _pending.Enqueue(pending);
            }

            _available.Release();
            using CancellationTokenRegistration registration =
                cancellationToken.Register(pending.Cancel);
            try
            {
                await pending.Completion;
            }
            finally
            {
                registration.Dispose();
            }
        }
    }

    public sealed class ControlledDelay(TimeSpan duration)
    {
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TimeSpan Duration { get; } = duration;

        public Task Completion => _completion.Task;

        public void Release() => _completion.TrySetResult();

        public void Cancel() => _completion.TrySetCanceled();
    }
}
