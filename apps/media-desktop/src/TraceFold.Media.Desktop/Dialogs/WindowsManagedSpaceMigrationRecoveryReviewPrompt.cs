using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Dialogs;

internal static class ManagedSpaceRecoveryDecisionMapping
{
    public static ManagedSpaceMigrationRecoveryDecision Map(
        ContentDialogResult result,
        ManagedSpaceMaintenanceOwnership ownership,
        bool targetAvailable,
        bool sourceHostClosed,
        bool publicationUnknown)
    {
        if (result == ContentDialogResult.Primary
            && targetAvailable
            && ownership is
                ManagedSpaceMaintenanceOwnership.Old
                or ManagedSpaceMaintenanceOwnership.New
            && !publicationUnknown)
        {
            return ManagedSpaceMigrationRecoveryDecision.ResumeTarget;
        }
        if (result == ContentDialogResult.Secondary
            && ownership == ManagedSpaceMaintenanceOwnership.Old
            && sourceHostClosed
            && !publicationUnknown)
        {
            return ManagedSpaceMigrationRecoveryDecision.ReopenSource;
        }
        return ManagedSpaceMigrationRecoveryDecision.Unknown;
    }
}

public sealed class WindowsManagedSpaceMigrationRecoveryReviewPrompt(
    DispatcherQueue dispatcherQueue,
    IUiStringProvider strings) : IManagedSpaceMigrationRecoveryReviewPrompt
{
    public Task<ManagedSpaceMigrationRecoveryDecision> ReviewAsync(
        ManagedSpaceMigrationRecoveryReview review,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        cancellationToken.ThrowIfCancellationRequested();
        var completion =
            new TaskCompletionSource<ManagedSpaceMigrationRecoveryDecision>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(
                    await ShowOnAppRootAsync(
                        review,
                        cancellationToken));
            }
            catch (OperationCanceledException exception)
            {
                _ = exception;
                completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }))
        {
            completion.TrySetException(
                new InvalidOperationException(
                    "The App-root recovery dispatcher is unavailable."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    private async Task<ManagedSpaceMigrationRecoveryDecision>
        ShowOnAppRootAsync(
            ManagedSpaceMigrationRecoveryReview review,
            CancellationToken cancellationToken)
    {
        var facts = new TextBlock
        {
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            IsTextSelectionEnabled = true,
            Text = ReviewFacts(review),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(
            facts,
            "ManagedMigrationRecoveryReviewFacts");
        AutomationProperties.SetName(
            facts,
            strings.Get(
                UiTextKey.ManagedMigrationRecoveryReviewFactsName));
        var warning = new TextBlock
        {
            Text = strings.Get(
                UiTextKey.ManagedMigrationRecoveryReviewWarning),
            TextWrapping = TextWrapping.Wrap
        };
        var content = new StackPanel
        {
            MinWidth = 560,
            Spacing = 10
        };
        content.Children.Add(warning);
        content.Children.Add(new ScrollViewer
        {
            MaxHeight = 420,
            Content = facts,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var root = new Grid
        {
            MinWidth = 560,
            MinHeight = 360
        };
        var window = new Window
        {
            Title = strings.Get(
                UiTextKey.ManagedMigrationRecoveryReviewTitle),
            Content = root
        };
        var loaded = new TaskCompletionSource<XamlRoot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        root.Loaded += (_, _) =>
        {
            if (root.XamlRoot is XamlRoot xamlRoot)
                loaded.TrySetResult(xamlRoot);
        };
        window.Activate();

        bool publicationKnown = !review.PublicationUnknown;
        bool ownershipKnown = review.Ownership is
            ManagedSpaceMaintenanceOwnership.Old
            or ManagedSpaceMaintenanceOwnership.New;
        bool targetAvailable =
            review.Binding is not null
            && review.TargetContext is not null
            && ownershipKnown
            && publicationKnown;
        bool sourceReopenAllowed =
            review.Ownership == ManagedSpaceMaintenanceOwnership.Old
            && review.SourceContext is not null
            && review.SourceHostClosed == true
            && publicationKnown;
        var dialog = new ContentDialog
        {
            XamlRoot = await loaded.Task.WaitAsync(cancellationToken),
            Title = strings.Get(
                UiTextKey.ManagedMigrationRecoveryReviewTitle),
            Content = content,
            PrimaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationRecoveryResumeTarget),
            SecondaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationRecoveryReopenSource),
            CloseButtonText = strings.Get(
                UiTextKey.ManagedMigrationRecoveryLeavePending),
            IsPrimaryButtonEnabled = targetAvailable,
            IsSecondaryButtonEnabled = sourceReopenAllowed,
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "ManagedMigrationRecoveryReviewDialog");
        using CancellationTokenRegistration registration =
            cancellationToken.Register(() =>
                dialog.DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        dialog.Hide();
                    }
                    catch
                    {
                        window.Close();
                    }
                }));
        try
        {
            ContentDialogResult result = await dialog.ShowAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return ManagedSpaceRecoveryDecisionMapping.Map(
                result,
                review.Ownership,
                targetAvailable,
                sourceReopenAllowed,
                review.PublicationUnknown);
        }
        finally
        {
            window.Close();
        }
    }

    private string ReviewFacts(
        ManagedSpaceMigrationRecoveryReview review)
    {
        string unknown =
            strings.Get(UiTextKey.ManagedMigrationUnknownValue);
        SpaceId? spaceId = review.SourceContext?.SpaceId
            ?? review.TargetContext?.SpaceId
            ?? review.Binding?.SpaceId;
        RootIdentitySnapshot? sourceRoot =
            review.SourceContext?.DataRoot
            ?? review.Binding?.SourceRoot;
        RootIdentitySnapshot? targetRoot =
            review.TargetContext?.DataRoot
            ?? review.Binding?.TargetRoot;
        var lines = new List<string>
        {
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewIdFormat),
                review.MigrationId),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewSpaceIdFormat),
                spaceId?.ToString() ?? unknown),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewSourceRootFormat),
                sourceRoot?.CanonicalPath ?? unknown),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewTargetRootFormat),
                targetRoot?.CanonicalPath ?? unknown),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationRecoveryOwnershipFormat),
                review.Ownership),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationRecoveryCheckpointFormat),
                review.Checkpoint),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationRecoveryEpochFormat),
                review.RecoveryEpoch),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationRecoverySourceHostClosedFormat),
                YesNo(review.SourceHostClosed)),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationRecoveryPublicationUnknownFormat),
                YesNo(review.PublicationUnknown))
        };
        if (review.Binding is ManagedSpaceMigrationReview binding)
        {
            lines.InsertRange(
                lines.Count - 2,
                [
                    string.Format(
                        CultureInfo.InvariantCulture,
                        strings.Get(
                            UiTextKey.ManagedMigrationRecoveryRegistryFormat),
                        binding.RegistryGeneration,
                        binding.RegistrySha256),
                    string.Format(
                        CultureInfo.InvariantCulture,
                        strings.Get(
                            UiTextKey.ManagedMigrationRecoveryInventoryFormat),
                        binding.InventorySha256),
                    string.Format(
                        CultureInfo.InvariantCulture,
                        strings.Get(
                            UiTextKey.ManagedMigrationRecoverySourceDatabaseFormat),
                        binding.SourceDatabaseLength,
                        binding.SourceDatabaseSha256),
                    string.Format(
                        CultureInfo.InvariantCulture,
                        strings.Get(
                            UiTextKey.ManagedMigrationRecoveryTargetDatabaseFormat),
                        binding.TargetDatabaseLength,
                        binding.TargetDatabaseSha256),
                    string.Format(
                        CultureInfo.CurrentCulture,
                        strings.Get(
                            UiTextKey.ManagedMigrationRecoveryMigrationsFormat),
                        binding.AppliedMigrations.Count == 0
                            ? unknown
                            : string.Join(", ", binding.AppliedMigrations))
                ]);
        }
        return string.Join(Environment.NewLine, lines);
    }

    private string YesNo(bool? value) =>
        value is null
            ? strings.Get(UiTextKey.ManagedMigrationUnknownValue)
            : value.Value
                ? strings.Get(UiTextKey.ManagedMigrationYes)
                : strings.Get(UiTextKey.ManagedMigrationNo);
}
