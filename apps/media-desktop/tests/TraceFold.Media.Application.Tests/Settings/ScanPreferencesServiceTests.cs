using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Settings;

public sealed class ScanPreferencesServiceTests
{
    [Fact]
    public void Refresh_schedule_contract_uses_required_defaults_and_presets()
    {
        Assert.False(RefreshSchedule.Default.AutoScanEnabled);
        Assert.Equal(5, RefreshSchedule.Default.AutoScanIntervalSeconds);
        Assert.False(RefreshSchedule.Default.PageRefreshEnabled);
        Assert.Equal(5, RefreshSchedule.Default.PageRefreshIntervalSeconds);
        Assert.Equal([5, 10, 30, 60], RefreshSchedule.PresetIntervalSeconds);
        Assert.Equal(5, RefreshSchedule.MinimumIntervalSeconds);
        Assert.Equal(300, RefreshSchedule.MaximumIntervalSeconds);
    }

    [Fact]
    public async Task Missing_settings_default_auto_scan_off()
    {
        var service = new ScanPreferencesService(new InMemoryScanPreferencesStore());

        ScanPreferences value = await service.LoadAsync(CancellationToken.None);

        Assert.False(value.AutoScanEnabled);
        Assert.Equal(RefreshSchedule.DefaultIntervalSeconds,
            value.AutoScanIntervalSeconds);
        Assert.False(value.PageRefreshEnabled);
        Assert.Equal(RefreshSchedule.DefaultIntervalSeconds,
            value.PageRefreshIntervalSeconds);
        Assert.Null(value.LastScanAtUtc);
        Assert.Null(value.LastScanSummary);
    }

    [Fact]
    public async Task Enable_is_persisted_without_changing_other_preferences()
    {
        var store = new InMemoryScanPreferencesStore(
            new ScanPreferences(
                new RefreshSchedule(false, 10, false, 30),
                Instant,
                "previous"));
        var notifier = new RefreshScheduleNotifier();
        long versionBefore = notifier.Version;
        var service = new ScanPreferencesService(store, notifier);

        ScanPreferenceResult result = await service.SaveScheduleAsync(
            new RefreshSchedule(true, 60, true, 10),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        ScanPreferences saved = await store.LoadAsync(CancellationToken.None);
        Assert.True(saved.AutoScanEnabled);
        Assert.Equal(60, saved.AutoScanIntervalSeconds);
        Assert.True(saved.PageRefreshEnabled);
        Assert.Equal(10, saved.PageRefreshIntervalSeconds);
        Assert.Equal(Instant, saved.LastScanAtUtc);
        Assert.Equal("previous", saved.LastScanSummary);
        Assert.True(notifier.Version > versionBefore);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(301)]
    public async Task Out_of_range_interval_is_rejected_without_changing_saved_settings(
        int invalidSeconds)
    {
        var initial = new ScanPreferences(
            new RefreshSchedule(false, 5, false, 10),
            Instant,
            "previous");
        var store = new InMemoryScanPreferencesStore(initial);
        var service = new ScanPreferencesService(store);

        ScanPreferenceResult result = await service.SaveScheduleAsync(
            new RefreshSchedule(true, invalidSeconds, true, 10),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("settings.refresh_interval_out_of_range", result.ErrorCode);
        Assert.Equal(initial, await store.LoadAsync(CancellationToken.None));
        Assert.Equal(0, store.SaveCallCount);
    }

    private static readonly DateTimeOffset Instant =
        DateTimeOffset.Parse("2026-08-22T10:00:00Z");

    private sealed class InMemoryScanPreferencesStore(ScanPreferences? value = null)
        : IScanPreferencesStore
    {
        private ScanPreferences _value = value ?? ScanPreferences.Default;

        public int SaveCallCount { get; private set; }

        public Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_value);

        public Task<ScanPreferenceStoreResult> SaveScheduleAsync(
            RefreshSchedule schedule,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            SaveCallCount++;
            _value = _value with { Schedule = schedule };
            return Task.FromResult(new ScanPreferenceStoreResult(
                true,
                _value,
                null));
        }

        public Task SaveLastScanAsync(
            DateTimeOffset completedAtUtc,
            string summary,
            CancellationToken cancellationToken)
        {
            _value = _value with
            {
                LastScanAtUtc = completedAtUtc,
                LastScanSummary = summary
            };
            return Task.CompletedTask;
        }
    }
}
