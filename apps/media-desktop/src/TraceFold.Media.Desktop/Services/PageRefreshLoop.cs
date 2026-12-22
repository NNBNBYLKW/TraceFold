using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Desktop.Services;

public interface IPageRefreshLoop
{
    void Start(Func<CancellationToken, Task> refreshAsync);

    Task StopAsync();
}

public sealed class PageRefreshLoop(
    IScanPreferencesService preferences,
    IRefreshScheduleNotifier scheduleNotifier,
    IDebounceScheduler delay,
    ILogger<PageRefreshLoop>? logger = null) : IPageRefreshLoop
{
    private readonly object _sync = new();
    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    public void Start(Func<CancellationToken, Task> refreshAsync)
    {
        ArgumentNullException.ThrowIfNull(refreshAsync);
        lock (_sync)
        {
            if (_loop is { IsCompleted: false })
            {
                return;
            }

            _cancellation?.Dispose();
            _cancellation = new CancellationTokenSource();
            _loop = RunAsync(refreshAsync, _cancellation.Token);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cancellation;
        Task? loop;
        lock (_sync)
        {
            cancellation = _cancellation;
            loop = _loop;
        }

        if (cancellation is null || loop is null)
        {
            return;
        }

        cancellation.Cancel();
        try
        {
            if (loop is not null)
            {
                await loop;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            logger?.LogError(error, "PageAutomaticRefreshStopFailed");
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_loop, loop))
                {
                    _cancellation = null;
                    _loop = null;
                }
            }

            cancellation.Dispose();
        }
    }

    private async Task RunAsync(
        Func<CancellationToken, Task> refreshAsync,
        CancellationToken cancellationToken)
    {
        int consecutiveFailures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                long observedVersion = scheduleNotifier.Version;
                ScanPreferences current =
                    await preferences.LoadAsync(cancellationToken);
                if (!current.PageRefreshEnabled)
                {
                    consecutiveFailures = 0;
                }

                TimeSpan interval = consecutiveFailures == 0
                    ? current.Schedule.PageRefreshInterval
                    : BackoffDelay(
                        current.Schedule.PageRefreshInterval,
                        consecutiveFailures);
                bool refreshDue = await WaitForNextRefreshAsync(
                    current,
                    observedVersion,
                    interval,
                    cancellationToken);
                if (!refreshDue)
                {
                    continue;
                }

                try
                {
                    await refreshAsync(cancellationToken);
                    consecutiveFailures = 0;
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    consecutiveFailures = Math.Min(consecutiveFailures + 1, 6);
                    logger?.LogError(error, "PageAutomaticRefreshFailed");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                consecutiveFailures = Math.Min(consecutiveFailures + 1, 6);
                logger?.LogError(error, "PageAutomaticRefreshMonitorFailed");
                await delay.DelayAsync(
                    BackoffDelay(
                        TimeSpan.FromSeconds(
                            RefreshSchedule.DefaultIntervalSeconds),
                        consecutiveFailures),
                    cancellationToken);
            }
        }
    }

    private async Task<bool> WaitForNextRefreshAsync(
        ScanPreferences current,
        long observedVersion,
        TimeSpan interval,
        CancellationToken cancellationToken)
    {
        if (!current.PageRefreshEnabled)
        {
            await scheduleNotifier.WaitForChangeAsync(
                observedVersion,
                cancellationToken);
            return false;
        }

        using var roundCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task due = delay.DelayAsync(
            interval,
            roundCancellation.Token);
        Task settingsChanged = scheduleNotifier.WaitForChangeAsync(
            observedVersion,
            roundCancellation.Token);
        Task completed = await Task.WhenAny(due, settingsChanged);

        roundCancellation.Cancel();
        if (cancellationToken.IsCancellationRequested)
        {
            await IgnoreCancellationAsync(due);
            await IgnoreCancellationAsync(settingsChanged);
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (ReferenceEquals(completed, settingsChanged))
        {
            await IgnoreCancellationAsync(due);
            return false;
        }

        await IgnoreCancellationAsync(settingsChanged);
        return true;
    }

    private static TimeSpan BackoffDelay(
        TimeSpan configuredInterval,
        int consecutiveFailures)
    {
        double multiplier = Math.Pow(
            2,
            Math.Min(Math.Max(consecutiveFailures - 1, 0), 6));
        double seconds = Math.Min(
            RefreshSchedule.MaximumIntervalSeconds,
            Math.Max(
                configuredInterval.TotalSeconds,
                RefreshSchedule.MinimumIntervalSeconds)
            * multiplier);
        return TimeSpan.FromSeconds(seconds);
    }

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }
}
