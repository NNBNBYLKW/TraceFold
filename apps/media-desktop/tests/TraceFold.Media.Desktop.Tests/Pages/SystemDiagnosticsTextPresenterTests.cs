using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class SystemDiagnosticsTextPresenterTests
{
    [Fact]
    public void Known_item_text_is_selected_by_stable_ids_and_preserves_values()
    {
        var presenter = new SystemDiagnosticsTextPresenter(Strings());
        SystemDiagnosticFact fact = SystemDiagnosticFact.Create(
            "database.can_open",
            "backend label",
            "backend value",
            SystemDiagnosticFactSensitivity.Shareable,
            0);
        SystemDiagnosticAction action = SystemDiagnosticAction.Create(
            SystemDiagnosticActionKind.CopyErrorCode,
            SystemDiagnosticActionTarget.None,
            "backend action");
        SystemDiagnosticItem item = SystemDiagnosticItem.Create(
            "database.sqlite",
            SystemDiagnosticCategory.Database,
            SystemDiagnosticSeverity.Unavailable,
            0,
            "backend title",
            "backend conclusion",
            "backend impact",
            "backend guidance",
            "diagnostics.database.migration_mismatch",
            [fact],
            [action]);

        Assert.Equal("SQLite database", presenter.Title(item));
        Assert.Equal(
            "Database version differs from this program",
            presenter.Conclusion(item));
        Assert.Equal(
            "Database-dependent file management is unavailable to avoid incorrect reads or writes.",
            presenter.Impact(item));
        Assert.Equal(
            "Close TraceFold and use a release that matches this database; diagnostics never migrates it.",
            presenter.Guidance(item));
        Assert.Equal("Can open", presenter.FactLabel(item, fact));
        Assert.Equal("Copy error code", presenter.ActionLabel(item, action));
        Assert.Equal("backend value", fact.Value);
    }

    [Fact]
    public void Unknown_item_uses_a_stable_generic_projection()
    {
        var presenter = new SystemDiagnosticsTextPresenter(Strings());
        SystemDiagnosticItem item = SystemDiagnosticItem.Create(
            "future.item",
            SystemDiagnosticCategory.RuntimeAndLogs,
            SystemDiagnosticSeverity.Attention,
            0,
            "后端标题",
            "后端结论",
            "后端影响",
            "后端指导",
            "diagnostics.future.problem",
            [],
            []);

        Assert.Equal(
            "Diagnostic item: future.item",
            presenter.Title(item));
        Assert.Equal(
            "The diagnostic check reported a problem.",
            presenter.Conclusion(item));
        Assert.Equal(
            "The related TraceFold feature may be unavailable.",
            presenter.Impact(item));
        Assert.Equal(
            "Check the stable error code and local logs, then run diagnostics again.",
            presenter.Guidance(item));
    }

    private static IUiStringProvider Strings() =>
        new InMemoryUiStringProvider(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DiagnosticsUnknownItemTitleFormat"] = "Diagnostic item: {0}",
                ["DiagnosticsGenericHealthyConclusion"] =
                    "Diagnostic check completed successfully.",
                ["DiagnosticsGenericIssueConclusion"] =
                    "The diagnostic check reported a problem.",
                ["DiagnosticsGenericIssueImpact"] =
                    "The related TraceFold feature may be unavailable.",
                ["DiagnosticsGenericIssueGuidance"] =
                    "Check the stable error code and local logs, then run diagnostics again.",
                ["DiagnosticsUnknownFactLabelFormat"] =
                    "Diagnostic detail ({0})",
                ["DiagnosticsUnknownActionLabelFormat"] =
                    "Diagnostic action ({0})",
                ["DiagnosticsItemTitle.database.sqlite"] = "SQLite database",
                ["DiagnosticsError.diagnostics.database.migration_mismatch.Conclusion"] =
                    "Database version differs from this program",
                ["DiagnosticsError.diagnostics.database.migration_mismatch.Impact"] =
                    "Database-dependent file management is unavailable to avoid incorrect reads or writes.",
                ["DiagnosticsError.diagnostics.database.migration_mismatch.Guidance"] =
                    "Close TraceFold and use a release that matches this database; diagnostics never migrates it.",
                ["DiagnosticsFact.DatabaseCanOpen"] = "Can open",
                ["DiagnosticsAction.CopyErrorCode"] = "Copy error code"
            });
}
