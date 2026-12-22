using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class AppSettingsRow
{
    public int Id { get; set; } = 1;

    public required string InboxDirectory { get; set; }

    public required string LibraryDirectory { get; set; }

    public required string WorkDirectory { get; set; }

    public bool AutoScanEnabled { get; set; }

    public int AutoScanIntervalSeconds { get; set; } =
        RefreshSchedule.DefaultIntervalSeconds;

    public bool PageRefreshEnabled { get; set; }

    public int PageRefreshIntervalSeconds { get; set; } =
        RefreshSchedule.DefaultIntervalSeconds;

    public DateTimeOffset? LastScanAtUtc { get; set; }

    public string? LastScanSummary { get; set; }

    public string LibrarySortField { get; set; } = "created_at";

    public bool LibrarySortDescending { get; set; } = true;

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
