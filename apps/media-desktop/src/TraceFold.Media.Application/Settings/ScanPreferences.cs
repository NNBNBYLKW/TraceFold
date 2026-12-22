namespace TraceFold.Media.Application.Settings;

public sealed record RefreshSchedule(
    bool AutoScanEnabled,
    int AutoScanIntervalSeconds,
    bool PageRefreshEnabled,
    int PageRefreshIntervalSeconds)
{
    public const int DefaultIntervalSeconds = 5;
    public const int MinimumIntervalSeconds = 5;
    public const int MaximumIntervalSeconds = 300;

    public static IReadOnlyList<int> PresetIntervalSeconds { get; } =
        Array.AsReadOnly(new[] { 5, 10, 30, 60 });

    public static RefreshSchedule Default { get; } =
        new(false, DefaultIntervalSeconds, false, DefaultIntervalSeconds);

    public TimeSpan AutoScanInterval => TimeSpan.FromSeconds(AutoScanIntervalSeconds);

    public TimeSpan PageRefreshInterval =>
        TimeSpan.FromSeconds(PageRefreshIntervalSeconds);

    public bool HasValidIntervals =>
        IsValidInterval(AutoScanIntervalSeconds)
        && IsValidInterval(PageRefreshIntervalSeconds);

    public static bool IsValidInterval(int seconds) =>
        seconds is >= MinimumIntervalSeconds and <= MaximumIntervalSeconds;
}

public sealed record ScanPreferences(
    RefreshSchedule Schedule,
    DateTimeOffset? LastScanAtUtc,
    string? LastScanSummary)
{
    public static ScanPreferences Default { get; } =
        new(RefreshSchedule.Default, null, null);

    public bool AutoScanEnabled => Schedule.AutoScanEnabled;

    public int AutoScanIntervalSeconds => Schedule.AutoScanIntervalSeconds;

    public bool PageRefreshEnabled => Schedule.PageRefreshEnabled;

    public int PageRefreshIntervalSeconds => Schedule.PageRefreshIntervalSeconds;
}
