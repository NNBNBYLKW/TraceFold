namespace TraceFold.Media.Application.Settings;

public sealed record ScanPreferenceStoreResult(
    bool Succeeded,
    ScanPreferences Preferences,
    string? ErrorCode);

public sealed record ScanPreferenceResult(
    bool Succeeded,
    ScanPreferences Preferences,
    string? ErrorCode);

public interface IScanPreferencesStore
{
    Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken);

    Task<ScanPreferenceStoreResult> SaveScheduleAsync(
        RefreshSchedule schedule,
        CancellationToken cancellationToken);

    Task SaveLastScanAsync(
        DateTimeOffset completedAtUtc,
        string summary,
        CancellationToken cancellationToken);
}

public interface IScanPreferencesService
{
    Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken);

    Task<ScanPreferenceResult> SaveScheduleAsync(
        RefreshSchedule schedule,
        CancellationToken cancellationToken);
}
