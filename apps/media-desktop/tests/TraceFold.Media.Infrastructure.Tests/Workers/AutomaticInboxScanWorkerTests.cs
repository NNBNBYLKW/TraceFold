using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Workers;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Workers;

public sealed class AutomaticInboxScanWorkerTests
{
    [Fact]
    public async Task RunCycleAsync_scans_only_when_enabled()
    {
        var scanner = new RecordingScanner();
        var preferences = new MutablePreferences(autoScanEnabled: false);
        var worker = new AutomaticInboxScanWorker(
            scanner,
            preferences,
            new RefreshScheduleNotifier(),
            TimeProvider.System,
            NullLogger<AutomaticInboxScanWorker>.Instance);

        await worker.RunCycleAsync(CancellationToken.None);
        preferences.AutoScanEnabled = true;
        await worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(1, scanner.CallCount);
        Assert.Equal(ScanTrigger.Automatic, scanner.LastTrigger);
    }

    [Fact]
    public async Task Settings_change_rearms_the_cycle_without_scanning_immediately()
    {
        var scanner = new RecordingScanner();
        var preferences = new MutablePreferences(autoScanEnabled: true);
        var notifier = new RefreshScheduleNotifier();
        var timeProvider = new ControlledTimeProvider();
        using var worker = new AutomaticInboxScanWorker(
            scanner,
            preferences,
            notifier,
            timeProvider,
            NullLogger<AutomaticInboxScanWorker>.Instance);
        await worker.StartAsync(TestContext.Current.CancellationToken);

        ControlledTimer first = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(5), first.DueTime);

        preferences.AutoScanIntervalSeconds = 30;
        notifier.Publish();
        ControlledTimer rearmed = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(30), rearmed.DueTime);
        Assert.Equal(0, scanner.CallCount);
        rearmed.Release();
        await WaitUntilAsync(
            () => scanner.CallCount == 1,
            TestContext.Current.CancellationToken);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Slow_scan_finishes_before_the_rearmed_cycle_starts()
    {
        var releaseScan = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new RecordingScanner
        {
            BeforeResult = _ => releaseScan.Task
        };
        var preferences = new MutablePreferences(autoScanEnabled: true);
        var notifier = new RefreshScheduleNotifier();
        var timeProvider = new ControlledTimeProvider();
        using var worker = new AutomaticInboxScanWorker(
            scanner,
            preferences,
            notifier,
            timeProvider,
            NullLogger<AutomaticInboxScanWorker>.Instance);
        await worker.StartAsync(TestContext.Current.CancellationToken);

        ControlledTimer first = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        first.Release();
        await WaitUntilAsync(
            () => scanner.CallCount == 1,
            TestContext.Current.CancellationToken);

        preferences.AutoScanIntervalSeconds = 10;
        notifier.Publish();
        Assert.Equal(1, scanner.CallCount);

        releaseScan.TrySetResult();
        ControlledTimer rearmed = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(10), rearmed.DueTime);
        Assert.Equal(1, scanner.CallCount);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Disable_interrupts_the_pending_cycle_without_scanning()
    {
        var scanner = new RecordingScanner();
        var preferences = new MutablePreferences(autoScanEnabled: true);
        var notifier = new RefreshScheduleNotifier();
        var timeProvider = new ControlledTimeProvider();
        using var worker = new AutomaticInboxScanWorker(
            scanner,
            preferences,
            notifier,
            timeProvider,
            NullLogger<AutomaticInboxScanWorker>.Instance);
        await worker.StartAsync(TestContext.Current.CancellationToken);
        await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);

        preferences.AutoScanEnabled = false;
        notifier.Publish();
        await preferences.SecondLoad.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, scanner.CallCount);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Failed_scans_back_off_then_success_restores_the_schedule()
    {
        var scanner = new RecordingScanner(
            ScanOutcome.Failed,
            ScanOutcome.Failed,
            ScanOutcome.Completed);
        var preferences = new MutablePreferences(
            autoScanEnabled: true,
            intervalSeconds: 10);
        var timeProvider = new ControlledTimeProvider();
        using var worker = new AutomaticInboxScanWorker(
            scanner,
            preferences,
            new RefreshScheduleNotifier(),
            timeProvider,
            NullLogger<AutomaticInboxScanWorker>.Instance);
        await worker.StartAsync(TestContext.Current.CancellationToken);

        ControlledTimer schedule = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(10), schedule.DueTime);
        schedule.Release();
        await WaitUntilAsync(
            () => scanner.CallCount == 1,
            TestContext.Current.CancellationToken);

        ControlledTimer firstFailure = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(5), firstFailure.DueTime);
        firstFailure.Release();

        ControlledTimer secondSchedule = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(10), secondSchedule.DueTime);
        secondSchedule.Release();
        await WaitUntilAsync(
            () => scanner.CallCount == 2,
            TestContext.Current.CancellationToken);

        ControlledTimer secondFailure = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(10), secondFailure.DueTime);
        secondFailure.Release();

        ControlledTimer successfulSchedule =
            await timeProvider.WaitForNextTimerAsync(
                TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(10), successfulSchedule.DueTime);
        successfulSchedule.Release();
        await WaitUntilAsync(
            () => scanner.CallCount == 3,
            TestContext.Current.CancellationToken);

        ControlledTimer afterSuccess = await timeProvider.WaitForNextTimerAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(10), afterSuccess.DueTime);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10, cancellationToken);
        }

        throw new TimeoutException("The expected worker state was not reached.");
    }

    private sealed class RecordingScanner(params ScanOutcome[] outcomes)
        : IInboxScanner
    {
        private int callCount;

        public int CallCount { get; private set; }

        public ScanTrigger? LastTrigger { get; private set; }

        public Func<int, Task>? BeforeResult { get; init; }

        public async Task<ScanResult> ScanAsync(
            ScanTrigger trigger,
            CancellationToken cancellationToken)
        {
            int call = Interlocked.Increment(ref callCount);
            CallCount = call;
            LastTrigger = trigger;
            if (BeforeResult is not null)
            {
                await BeforeResult(call);
            }

            ScanOutcome outcome = outcomes.Length == 0
                ? ScanOutcome.Completed
                : outcomes[Math.Min(call - 1, outcomes.Length - 1)];
            return new ScanResult(
                outcome,
                0,
                0,
                0,
                DateTimeOffset.UtcNow,
                string.Empty);
        }
    }

    private sealed class MutablePreferences(
        bool autoScanEnabled,
        int intervalSeconds = 5)
        : IScanPreferencesService
    {
        private readonly TaskCompletionSource _secondLoad =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _autoScanEnabled = autoScanEnabled ? 1 : 0;
        private int _intervalSeconds = intervalSeconds;
        private int _loadCount;

        public bool AutoScanEnabled
        {
            get => Volatile.Read(ref _autoScanEnabled) != 0;
            set => Volatile.Write(ref _autoScanEnabled, value ? 1 : 0);
        }

        public int AutoScanIntervalSeconds
        {
            get => Volatile.Read(ref _intervalSeconds);
            set => Volatile.Write(ref _intervalSeconds, value);
        }

        public Task SecondLoad => _secondLoad.Task;

        public Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            if (Interlocked.Increment(ref _loadCount) >= 2)
            {
                _secondLoad.TrySetResult();
            }

            return Task.FromResult(new ScanPreferences(
                new RefreshSchedule(
                    AutoScanEnabled,
                    AutoScanIntervalSeconds,
                    false,
                    5),
                null,
                null));
        }

        public Task<ScanPreferenceResult> SaveScheduleAsync(
            RefreshSchedule schedule,
            CancellationToken cancellationToken)
        {
            AutoScanEnabled = schedule.AutoScanEnabled;
            return Task.FromResult(new ScanPreferenceResult(
                true,
                new ScanPreferences(schedule, null, null),
                null));
        }
    }

    private sealed class ControlledTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly Queue<ControlledTimer> _pending = new();
        private readonly SemaphoreSlim _available = new(0);

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = new ControlledTimer(callback, state, dueTime);
            lock (_sync)
            {
                _pending.Enqueue(timer);
            }

            _available.Release();
            return timer;
        }

        public async Task<ControlledTimer> WaitForNextTimerAsync(
            CancellationToken cancellationToken)
        {
            while (true)
            {
                await _available.WaitAsync(cancellationToken);
                ControlledTimer timer;
                lock (_sync)
                {
                    timer = _pending.Dequeue();
                }

                if (!timer.IsDisposed)
                {
                    return timer;
                }
            }
        }
    }

    private sealed class ControlledTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime) : ITimer
    {
        private readonly object _sync = new();
        private bool _disposed;

        public TimeSpan DueTime { get; } = dueTime;

        public bool IsDisposed
        {
            get
            {
                lock (_sync)
                {
                    return _disposed;
                }
            }
        }

        public void Release()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            callback(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _ = dueTime;
            _ = period;
            return !IsDisposed;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
