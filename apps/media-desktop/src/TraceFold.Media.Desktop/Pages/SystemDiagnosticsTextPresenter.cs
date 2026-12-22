using System.Globalization;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed class SystemDiagnosticsTextPresenter(
    IUiStringProvider strings)
{
    private readonly IUiStringProvider _strings = strings;

    public string Title(SystemDiagnosticItem item) =>
        GetOrGeneric(
            "DiagnosticsItemTitle." + item.Id,
            "DiagnosticsUnknownItemTitleFormat",
            item.Id);

    public string Conclusion(SystemDiagnosticItem item) =>
        GetOrGeneric(
            item.ErrorCode is null
                ? "DiagnosticsItemConclusion." + item.Id
                : "DiagnosticsError." + item.ErrorCode + ".Conclusion",
            item.Severity == SystemDiagnosticSeverity.Healthy
                ? "DiagnosticsGenericHealthyConclusion"
                : "DiagnosticsGenericIssueConclusion");

    public string? Impact(SystemDiagnosticItem item) =>
        item.ErrorCode is null
            ? null
            : GetOrGeneric(
                "DiagnosticsError." + item.ErrorCode + ".Impact",
                "DiagnosticsGenericIssueImpact");

    public string? Guidance(SystemDiagnosticItem item) =>
        item.ErrorCode is null
            ? null
            : GetOrGeneric(
                "DiagnosticsError." + item.ErrorCode + ".Guidance",
                "DiagnosticsGenericIssueGuidance");

    public string FactLabel(SystemDiagnosticItem item, SystemDiagnosticFact fact)
    {
        string[] toolSegments = fact.Key.Split('.');
        if (toolSegments.Length == 3
            && StringComparer.Ordinal.Equals(toolSegments[0], "tools")
            && toolSegments[2] is "available" or "path" or "version")
        {
            string tool = toolSegments[1].ToUpperInvariant();
            string toolKey = toolSegments[2] switch
            {
                "available" => "DiagnosticsFact.ToolAvailable",
                "path" => "DiagnosticsFact.ToolPath",
                _ => "DiagnosticsFact.ToolVersion"
            };
            return GetOrGeneric(
                toolKey,
                "DiagnosticsUnknownFactLabelFormat",
                tool);
        }

        string? suffix = fact.Key switch
        {
            "database.can_open" => "DatabaseCanOpen",
            "database.migration_count" => "DatabaseMigrationCount",
            "database.available_migration_count" =>
                "DatabaseAvailableMigrationCount",
            "database.migrations_match" => "DatabaseMigrationsMatch",
            "database.quick_check" => "DatabaseQuickCheck",
            "database.path" => "DatabasePath",
            "background.processing.queued" => "BackgroundQueued",
            "background.processing.running" => "BackgroundRunning",
            "background.processing.interrupted" => "BackgroundInterrupted",
            "background.processing.failed" => "BackgroundFailed",
            "background.ingest.recovery_pending" => "BackgroundRecoveryPending",
            "runtime.product_version" => "RuntimeProductVersion",
            "runtime.file_version" => "RuntimeFileVersion",
            "runtime.informational_version" => "RuntimeInformationalVersion",
            "runtime.os" => "RuntimeOs",
            "runtime.framework" => "RuntimeFramework",
            "runtime.app_data_root" => "RuntimeAppDataRoot",
            "runtime.logs.path" => "RuntimeLogsPath",
            "runtime.logs.exists" => "RuntimeLogsExists",
            "runtime.logs.writable" => "RuntimeLogsWritable",
            "runtime.stage_checkpoint" => "RuntimeStageCheckpoint",
            "runtime.source_commit" => "RuntimeSourceCommit",
            _ => FolderFactSuffix(fact.Key)
        };
        if (suffix is not null)
        {
            return GetOrGeneric(
                "DiagnosticsFact." + suffix,
                "DiagnosticsUnknownFactLabelFormat",
                fact.Key);
        }
        return GetOrGeneric(
            string.Empty,
            "DiagnosticsUnknownFactLabelFormat",
            fact.Key);
    }

    public string ActionLabel(
        SystemDiagnosticItem item,
        SystemDiagnosticAction action)
    {
        _ = item;
        return GetOrGeneric(
            "DiagnosticsAction." + action.Kind,
            "DiagnosticsUnknownActionLabelFormat",
            action.Kind.ToString());
    }

    private string? FolderFactSuffix(string key)
    {
        if (key.StartsWith("folders.", StringComparison.Ordinal))
        {
            int separator = key.LastIndexOf('.');
            if (separator >= 0 && separator + 1 < key.Length)
            {
                return key[(separator + 1)..] switch
                {
                    "logical_name" => "FolderLogicalName",
                    "path" => "FolderPath",
                    "exists" => "FolderExists",
                    "writable" => "FolderWritable",
                    "total_bytes" => "FolderTotalBytes",
                    "available_bytes" => "FolderAvailableBytes",
                    "volume_root" => "FolderVolumeRoot",
                    _ => null
                };
            }
        }
        return null;
    }

    private string GetOrGeneric(
        string key,
        string fallbackKey,
        params object[] values)
    {
        string text;
        if (!string.IsNullOrEmpty(key))
        {
            try
            {
                text = _strings.Get(key);
                return values.Length == 0
                    ? text
                    : string.Format(
                        CultureInfo.CurrentCulture,
                        text,
                        values);
            }
            catch (KeyNotFoundException)
            {
            }
        }

        text = _strings.Get(fallbackKey);
        return values.Length == 0
            ? text
            : string.Format(
                CultureInfo.CurrentCulture,
                text,
                values);
    }
}
