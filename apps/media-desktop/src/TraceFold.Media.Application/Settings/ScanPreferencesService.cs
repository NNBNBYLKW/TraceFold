namespace TraceFold.Media.Application.Settings;

public sealed class ScanPreferencesService(
    IScanPreferencesStore store,
    IRefreshScheduleNotifier? scheduleNotifier = null) : IScanPreferencesService
{
    public Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken) =>
        store.LoadAsync(cancellationToken);

    public async Task<ScanPreferenceResult> SaveScheduleAsync(
        RefreshSchedule schedule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (!schedule.HasValidIntervals)
        {
            ScanPreferences current = await store.LoadAsync(cancellationToken);
            return new ScanPreferenceResult(
                false,
                current,
                "settings.refresh_interval_out_of_range");
        }

        ScanPreferenceStoreResult result =
            await store.SaveScheduleAsync(schedule, cancellationToken);
        if (result.Succeeded)
        {
            scheduleNotifier?.Publish();
        }

        return new ScanPreferenceResult(
            result.Succeeded,
            result.Preferences,
            result.ErrorCode);
    }
}
