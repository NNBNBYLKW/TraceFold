using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Dialogs;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopManagedSpaceMigrationRecoveryPresentationTests
{
    [Theory]
    [InlineData(
        ContentDialogResult.Primary,
        ManagedSpaceMaintenanceOwnership.Old,
        true,
        false,
        ManagedSpaceMigrationRecoveryDecision.ResumeTarget)]
    [InlineData(
        ContentDialogResult.Secondary,
        ManagedSpaceMaintenanceOwnership.Old,
        true,
        false,
        ManagedSpaceMigrationRecoveryDecision.ReopenSource)]
    [InlineData(
        ContentDialogResult.Secondary,
        ManagedSpaceMaintenanceOwnership.Old,
        false,
        false,
        ManagedSpaceMigrationRecoveryDecision.Unknown)]
    [InlineData(
        ContentDialogResult.Secondary,
        ManagedSpaceMaintenanceOwnership.Old,
        true,
        true,
        ManagedSpaceMigrationRecoveryDecision.Unknown)]
    [InlineData(
        ContentDialogResult.Secondary,
        ManagedSpaceMaintenanceOwnership.New,
        true,
        false,
        ManagedSpaceMigrationRecoveryDecision.Unknown)]
    [InlineData(
        ContentDialogResult.None,
        ManagedSpaceMaintenanceOwnership.Old,
        true,
        false,
        ManagedSpaceMigrationRecoveryDecision.Unknown)]
    public void Recovery_decision_requires_fresh_valid_facts(
        ContentDialogResult result,
        ManagedSpaceMaintenanceOwnership ownership,
        bool sourceHostClosed,
        bool publicationUnknown,
        ManagedSpaceMigrationRecoveryDecision expected)
    {
        bool targetAvailable =
            ownership is
                ManagedSpaceMaintenanceOwnership.Old
                or ManagedSpaceMaintenanceOwnership.New
            && !publicationUnknown;

        Assert.Equal(
            expected,
            ManagedSpaceRecoveryDecisionMapping.Map(
                result,
                ownership,
                targetAvailable,
                sourceHostClosed,
                publicationUnknown));
    }

    [Fact]
    public void Recovery_ui_uses_the_app_root_dispatcher_and_catalog_selector()
    {
        string prompt = File.ReadAllText(
            ProductSource(
                "Dialogs",
                "WindowsManagedSpaceMigrationRecoveryReviewPrompt.cs"));
        string page = File.ReadAllText(
            ProductSource("Pages", "SettingsPage.xaml"));
        string startup = File.ReadAllText(
            ProductSource(
                "Dialogs",
                "WindowsManagedSpaceMigrationRecoverySelectionPrompt.cs"));

        Assert.Contains(
            "DispatcherQueue dispatcherQueue",
            prompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsSecondaryButtonEnabled = sourceReopenAllowed",
            prompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "review.TargetContext is not null",
            prompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "review.SourceContext is not null",
            prompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"ManagedSpaceRecoveryCandidates\"",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "Recovery.RefreshCommand",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "Recovery.RecoverCommand",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "ManagedSpaceRecoveryStartupCandidates",
            startup,
            StringComparison.Ordinal);
        Assert.Contains(
            "ManagedSpaceRecoveryStartupDialog",
            startup,
            StringComparison.Ordinal);
        Assert.Contains(
            "selected?.CanSelect == true",
            startup,
            StringComparison.Ordinal);
    }

    private static string ProductSource(
        string directory,
        string fileName)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(
                current.FullName,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop",
                directory,
                fileName);
            if (File.Exists(candidate))
                return candidate;
            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Desktop source is missing: {directory}/{fileName}");
    }
}
