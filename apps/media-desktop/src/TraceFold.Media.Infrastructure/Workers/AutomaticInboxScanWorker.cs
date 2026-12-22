using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Startup;

namespace TraceFold.Media.Infrastructure.Workers;

public sealed class AutomaticInboxScanWorker(
    IInboxScanner scanner,
    IScanPreferencesService preferences,
    IRefreshScheduleNotifier scheduleNotifier,
    TimeProvider timeProvider,
    ILogger<AutomaticInboxScanWorker> logger,
    IMediaRuntimeGate? runtimeGate = null) : BackgroundService
{
    public async Task<ScanResult?> RunCycleAsync(CancellationToken cancellationToken)
    {
        ScanPreferences current = await preferences.LoadAsync(cancellationToken);
        return await RunCycleAsync(current, cancellationToken);
    }

    private async Task<ScanResult?> RunCycleAsync(
        ScanPreferences current,
        CancellationToken cancellationToken)
    {
        if (current.AutoScanEnabled)
        {
            return await scanner.ScanAsync(ScanTrigger.Automatic, cancellationToken);
        }

        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (runtimeGate is not null)
        {
            await runtimeGate.WaitUntilReadyAsync(stoppingToken);
        }

        int consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                long observedVersion = scheduleNotifier.Version;
                ScanPreferences current =
                    await preferences.LoadAsync(stoppingToken);
                bool scanDue = await WaitForNextCycleAsync(
                    current,
                    observedVersion,
                    stoppingToken);
                if (scanDue)
                {
                    ScanResult? result = await RunCycleAsync(
                        current,
                        stoppingToken);
                    if (result?.Outcome == ScanOutcome.Failed)
                    {
                        consecutiveFailures = Math.Min(consecutiveFailures + 1, 5);
                        await Task.Delay(
                            FailureRetryDelay(consecutiveFailures),
                            timeProvider,
                            stoppingToken);
                    }
                    else
                    {
                        consecutiveFailures = 0;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                consecutiveFailures = Math.Min(consecutiveFailures + 1, 5);
                logger.LogError(error, "AutomaticInboxScanCycleFailed");
                await Task.Delay(
                    FailureRetryDelay(consecutiveFailures),
                    timeProvider,
                    stoppingToken);
            }
        }
    }

    private async Task<bool> WaitForNextCycleAsync(
        ScanPreferences preferencesSnapshot,
        long observedVersion,
        CancellationToken cancellationToken)
    {
        if (!preferencesSnapshot.AutoScanEnabled)
        {
            await scheduleNotifier.WaitForChangeAsync(
                observedVersion,
                cancellationToken);
            return false;
        }

        using var roundCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task due = Task.Delay(
            preferencesSnapshot.Schedule.AutoScanInterval,
            timeProvider,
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

    private static TimeSpan FailureRetryDelay(int consecutiveFailures) =>
        TimeSpan.FromSeconds(consecutiveFailures switch
        {
            <= 1 => 5,
            2 => 10,
            3 => 30,
            _ => 60
        });
}
