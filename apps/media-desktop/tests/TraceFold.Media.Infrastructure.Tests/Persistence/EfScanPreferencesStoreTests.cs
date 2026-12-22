using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class EfScanPreferencesStoreTests
{
    [Fact]
    public async Task Refresh_schedule_migration_preserves_legacy_scan_switch()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAtMigrationAsync(
                "20260826100000_Stage5BNamingPresets");
        await database.InsertStage1SettingsAsync("C:/inbox", "C:/library", "C:/work");
        await database.SetLegacyAutoScanEnabledAsync(true);

        await database.MigrateAsync();

        SavedSettings row = await database.ReadSettingsAsync();
        Assert.True(row.AutoScanEnabled);
        Assert.Equal(RefreshSchedule.DefaultIntervalSeconds, row.AutoScanIntervalSeconds);
        Assert.False(row.PageRefreshEnabled);
        Assert.Equal(RefreshSchedule.DefaultIntervalSeconds, row.PageRefreshIntervalSeconds);
    }

    [Fact]
    public async Task Existing_settings_row_receives_conservative_refresh_defaults()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.InsertStage1SettingsAsync("C:/inbox", "C:/library", "C:/work");

        SavedSettings row = await database.ReadSettingsAsync();

        Assert.False(row.AutoScanEnabled);
        Assert.Equal(RefreshSchedule.DefaultIntervalSeconds, row.AutoScanIntervalSeconds);
        Assert.False(row.PageRefreshEnabled);
        Assert.Equal(RefreshSchedule.DefaultIntervalSeconds, row.PageRefreshIntervalSeconds);
    }

    [Fact]
    public async Task Save_auto_scan_requires_an_existing_directory_row()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfScanPreferencesStore(database.CreateContextFactory());

        ScanPreferenceStoreResult result = await store.SaveScheduleAsync(
            new RefreshSchedule(true, 10, true, 30),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("settings.directories_required", result.ErrorCode);
        Assert.Equal(ScanPreferences.Default, await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Save_auto_scan_preserves_existing_directories()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.InsertStage1SettingsAsync("C:/inbox", "C:/library", "C:/work");
        var store = new EfScanPreferencesStore(database.CreateContextFactory());

        ScanPreferenceStoreResult result = await store.SaveScheduleAsync(
            new RefreshSchedule(true, 10, true, 30),
            CancellationToken.None);

        SavedSettings row = await database.ReadSettingsAsync();
        Assert.True(result.Succeeded);
        Assert.True(row.AutoScanEnabled);
        Assert.Equal(10, row.AutoScanIntervalSeconds);
        Assert.True(row.PageRefreshEnabled);
        Assert.Equal(30, row.PageRefreshIntervalSeconds);
        Assert.Equal("C:/inbox", row.InboxDirectory);
        Assert.Equal("C:/library", row.LibraryDirectory);
        Assert.Equal("C:/work", row.WorkDirectory);
    }

    [Fact]
    public async Task Save_last_scan_round_trips_exact_result_and_preserves_directories()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.InsertStage1SettingsAsync("C:/inbox", "C:/library", "C:/work");
        var store = new EfScanPreferencesStore(database.CreateContextFactory());
        DateTimeOffset completedAtUtc =
            DateTimeOffset.Parse("2026-08-22T10:00:00Z");

        await store.SaveLastScanAsync(
            completedAtUtc,
            "扫描完成：发现 2 个文件，新增 1 项。",
            CancellationToken.None);

        SavedSettings row = await database.ReadSettingsAsync();
        Assert.Equal(completedAtUtc, row.LastScanAtUtc);
        Assert.Equal("扫描完成：发现 2 个文件，新增 1 项。", row.LastScanSummary);
        Assert.Equal("C:/inbox", row.InboxDirectory);
        Assert.Equal("C:/library", row.LibraryDirectory);
        Assert.Equal("C:/work", row.WorkDirectory);
    }
}
