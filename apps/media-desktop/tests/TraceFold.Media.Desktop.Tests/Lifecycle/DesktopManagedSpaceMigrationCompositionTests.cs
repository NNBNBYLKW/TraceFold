using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopManagedSpaceMigrationCompositionTests
{
    [Fact]
    public void Migration_root_uses_an_independent_lifetime_and_review_dispatcher()
    {
        string migrationRoot = File.ReadAllText(
            ProductSource("Lifecycle", "DesktopManagedSpaceMigrationRoot.cs"));
        string migrationPrompt = File.ReadAllText(
            ProductSource(
                "Dialogs",
                "WindowsManagedSpaceMigrationReviewPrompt.cs"));

        Assert.Contains(
            "services.AddMediaApplication();",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "AddMediaManagedSpaceInfrastructure",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "IManagedSpaceRelocationMaintenanceFactory",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsLaunchAdmissionReleaseConfirmed(result, firstFailure)",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (releaseCompleted)",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "Interlocked.CompareExchange(ref _active, 1, 0) != 0",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "space.migration.root.already_running",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "DispatcherQueue dispatcherQueue",
            migrationPrompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "SecondaryButtonText",
            migrationPrompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ => ManagedSpaceMigrationDecision.Unknown",
            migrationPrompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "ConfirmSourceReopenAsync",
            migrationPrompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "ConfirmMaintenanceBeginAsync",
            migrationPrompt,
            StringComparison.Ordinal);
        Assert.Contains(
            "ManagedMigrationMaintenanceBeginDialog",
            migrationPrompt,
            StringComparison.Ordinal);
        int maintenanceStart = migrationPrompt.IndexOf(
            "private async Task<bool> ShowMaintenanceBeginOnAppRootAsync(",
            StringComparison.Ordinal);
        int maintenanceEnd = migrationPrompt.IndexOf(
            "private async Task<bool> ShowSourceReopenOnAppRootAsync(",
            maintenanceStart,
            StringComparison.Ordinal);
        Assert.True(maintenanceStart >= 0);
        Assert.True(maintenanceEnd > maintenanceStart);
        string maintenancePromptSource =
            migrationPrompt[maintenanceStart..maintenanceEnd];
        Assert.Contains(
            "ManagedMigrationMaintenanceBeginCancel",
            maintenancePromptSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "CloseButtonText",
            maintenancePromptSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "DefaultButton = ContentDialogButton.Close",
            maintenancePromptSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "return result == ContentDialogResult.Primary;",
            maintenancePromptSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "ManagedMigrationSourceReopenDialog",
            migrationPrompt,
            StringComparison.Ordinal);
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans");
        IUiStringProvider english =
            UiStringTestData.FromResources("en-US");
        Assert.Equal(
            "开始受管空间维护",
            chinese.Get(UiTextKey.ManagedMigrationMaintenanceBeginTitle));
        Assert.Equal(
            "开始维护",
            chinese.Get(UiTextKey.ManagedMigrationMaintenanceBeginConfirm));
        Assert.Equal(
            "取消",
            chinese.Get(UiTextKey.ManagedMigrationMaintenanceBeginCancel));
        Assert.Equal(
            "未开始维护。",
            chinese.Get(UiTextKey.ManagedMigrationMaintenanceNotStarted));
        Assert.Equal(
            "Start managed-space maintenance",
            english.Get(UiTextKey.ManagedMigrationMaintenanceBeginTitle));
        Assert.Equal(
            "Cancel",
            english.Get(UiTextKey.ManagedMigrationMaintenanceBeginCancel));
        Assert.Equal(
            "Maintenance was not started.",
            english.Get(UiTextKey.ManagedMigrationMaintenanceNotStarted));
        Assert.Equal(
            ManagedSpaceMigrationDecision.Confirm,
            ManagedSpaceMigrationDecisionMapping.Map(
                ContentDialogResult.Primary));
        Assert.Equal(
            ManagedSpaceMigrationDecision.Decline,
            ManagedSpaceMigrationDecisionMapping.Map(
                ContentDialogResult.Secondary));
        Assert.Equal(
            ManagedSpaceMigrationDecision.Unknown,
            ManagedSpaceMigrationDecisionMapping.Map(
                ContentDialogResult.None));
        Assert.True(
            ManagedSpaceMigrationSourceReopenDecision.IsConfirmed(
                ContentDialogResult.Primary));
        Assert.False(
            ManagedSpaceMigrationSourceReopenDecision.IsConfirmed(
                ContentDialogResult.Secondary));
        Assert.False(
            ManagedSpaceMigrationSourceReopenDecision.IsConfirmed(
                ContentDialogResult.None));
        Assert.DoesNotContain(
            "WindowContext",
            migrationPrompt,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Source_close_and_reopen_require_confirmed_old_ownership()
    {
        string app = File.ReadAllText(
            ProductSource("", "App.xaml.cs"));
        string migrationRoot = File.ReadAllText(
            ProductSource("Lifecycle", "DesktopManagedSpaceMigrationRoot.cs"));

        Assert.Contains(
            "CloseWindowAndWaitAsync(sourceWindow)",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "DispatcherShutdownMode.OnExplicitShutdown",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "_pendingSourceHostToClose",
            app,
            StringComparison.Ordinal);
        int eligibilityStart = migrationRoot.IndexOf(
            "private bool IsSourceReopenEligible(",
            StringComparison.Ordinal);
        Assert.True(eligibilityStart >= 0);
        string eligibilityGuard =
            migrationRoot[eligibilityStart..];
        foreach (string guard in new[]
        {
            "result.Outcome == ManagedSpaceMigrationOutcome.Declined",
            "receipt.Ownership == ManagedSpaceMaintenanceOwnership.Old",
            "receipt.SourceHostClosed == true",
            "receipt.MaintenanceReleased == true",
            "receipt.JournalFinalized == true",
            "receipt.MigrationId == review.MigrationId",
            "review.SpaceId == sourceContext.SpaceId",
            "receipt.SpaceId == sourceContext.SpaceId",
            "review.SourceRoot.Identity",
            "review.SourceRoot.CanonicalPath",
            "review.SourceDescriptorSha256"
        })
        {
            Assert.Contains(
                guard,
                eligibilityGuard,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "RootClaimOperation.OpenExistingSpace",
            migrationRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "_activateSourceHost",
            migrationRoot,
            StringComparison.Ordinal);
        int reopenConfirmation = migrationRoot.IndexOf(
            "ConfirmSourceReopenAsync",
            StringComparison.Ordinal);
        int sourceAcquire = migrationRoot.IndexOf(
            "rootClaims.AcquireAsync",
            StringComparison.Ordinal);
        Assert.True(reopenConfirmation >= 0);
        Assert.True(sourceAcquire > reopenConfirmation);
    }

    [Fact]
    public void Recovery_root_is_independent_of_an_admitted_source_host()
    {
        string recoveryRoot = File.ReadAllText(
            ProductSource(
                "Lifecycle",
                "DesktopManagedSpaceMigrationRecoveryRoot.cs"));
        string recoveryServices = File.ReadAllText(
            ProductSource(
                "Lifecycle",
                "DesktopManagedSpaceMigrationRecoveryServices.cs"));
        string recoveryDiscovery = File.ReadAllText(
            ProductSource(
                "Lifecycle",
                "DesktopManagedSpaceMigrationRecoveryDiscovery.cs"));
        string app = File.ReadAllText(
            ProductSource("", "App.xaml.cs"));

        Assert.DoesNotContain(
            "AcquireAsync",
            recoveryRoot,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "AcquireAsync",
            recoveryDiscovery,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "AddMediaManagedSpaceInfrastructure",
            recoveryRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "DesktopManagedSpaceMigrationRecoveryServices.Add(",
            recoveryRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "AddMediaManagedSpaceRelocationInfrastructure(",
            recoveryServices,
            StringComparison.Ordinal);
        Assert.Contains(
            "IManagedSpaceMigrationRecoveryHost",
            recoveryRoot,
            StringComparison.Ordinal);
        Assert.Contains(
            "new DesktopManagedSpaceMigrationRecoveryRoot(",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "_recoveryRoot?.IsRunning == true",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (deferUnconfirmedHostToCaller)",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (firstFailure is null && targetRoot is not null)",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "_pendingMigrationTargetShutdown",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "targetShutdown.StopAsync(",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "DesktopExitDeferredUnconfirmedHostClose",
            app,
            StringComparison.Ordinal);
        int closeStart = app.IndexOf(
            "private async Task CloseUnconfirmedTargetHostAsync(",
            StringComparison.Ordinal);
        int closeEnd = app.IndexOf(
            "private Task CloseUnconfirmedRecoveredHostAsync(",
            StringComparison.Ordinal);
        Assert.True(closeStart >= 0);
        Assert.True(closeEnd > closeStart);
        string closePath = app[closeStart..closeEnd];
        Assert.Contains(
            "targetShutdown.StopAsync(",
            closePath,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "DesktopHostStopper",
            closePath,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (_recoveryCandidates is not null)",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "RunRecoveryStartupAsync(appDispatcher);",
            app,
            StringComparison.Ordinal);
        int recoveryBranch = app.IndexOf(
            "if (_recoveryCandidates is not null)",
            StringComparison.Ordinal);
        int normalHostBuild = app.IndexOf(
            "_host = _managedSpaceLaunch is not null",
            StringComparison.Ordinal);
        Assert.True(recoveryBranch >= 0);
        Assert.True(normalHostBuild > recoveryBranch);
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
