using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

internal static class ManagedSpaceMigrationDecisionMapping
{
    public static ManagedSpaceMigrationDecision Map(
        ContentDialogResult result) =>
        result switch
        {
            ContentDialogResult.Primary =>
                ManagedSpaceMigrationDecision.Confirm,
            ContentDialogResult.Secondary =>
                ManagedSpaceMigrationDecision.Decline,
            _ => ManagedSpaceMigrationDecision.Unknown
        };
}

internal static class ManagedSpaceMigrationSourceReopenDecision
{
    public static bool IsConfirmed(ContentDialogResult result) =>
        result == ContentDialogResult.Primary;
}

public sealed class WindowsManagedSpaceMigrationReviewPrompt(
    DispatcherQueue dispatcherQueue,
    IUiStringProvider strings) : IManagedSpaceMigrationReviewPrompt
{
    public Task<bool> ConfirmMaintenanceBeginAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(
                    await ShowMaintenanceBeginOnAppRootAsync(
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
                    "The App-root maintenance dispatcher is unavailable."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    public Task<ManagedSpaceMigrationDecision> ReviewAsync(
        ManagedSpaceMigrationReview review,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        cancellationToken.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<ManagedSpaceMigrationDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(
                    await ShowOnAppRootAsync(review, cancellationToken));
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
                    "The App-root maintenance dispatcher is unavailable."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    public Task<bool> ConfirmSourceReopenAsync(
        ManagedSpaceMigrationReview review,
        ManagedSpaceMigrationReceipt receipt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.MigrationId != review.MigrationId
            || receipt.SpaceId != review.SpaceId)
        {
            throw new InvalidOperationException(
                "space.migration.source_reopen_receipt_mismatch");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(
                    await ShowSourceReopenOnAppRootAsync(
                        review,
                        receipt,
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
                    "The App-root maintenance dispatcher is unavailable."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    private async Task<ManagedSpaceMigrationDecision> ShowOnAppRootAsync(
        ManagedSpaceMigrationReview review,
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
            "ManagedMigrationReviewFacts");
        AutomationProperties.SetName(
            facts,
            strings.Get(UiTextKey.ManagedMigrationReviewFactsName));

        var warning = new TextBlock
        {
            Text = strings.Get(UiTextKey.ManagedMigrationReviewWarning),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetName(
            warning,
            strings.Get(UiTextKey.ManagedMigrationReviewWarning));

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

        var root = new Grid();
        var window = new Window
        {
            Title = strings.Get(UiTextKey.ManagedMigrationReviewTitle),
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

        var dialog = new ContentDialog
        {
            XamlRoot = await loaded.Task.WaitAsync(cancellationToken),
            Title = strings.Get(UiTextKey.ManagedMigrationReviewTitle),
            Content = content,
            PrimaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationReviewConfirm),
            SecondaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationReviewDecline),
            DefaultButton = ContentDialogButton.Secondary
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "ManagedMigrationReviewDialog");
        AutomationProperties.SetName(
            dialog,
            strings.Get(UiTextKey.ManagedMigrationReviewDialogName));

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
            return ManagedSpaceMigrationDecisionMapping.Map(result);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<bool> ShowMaintenanceBeginOnAppRootAsync(
        CancellationToken cancellationToken)
    {
        var message = new TextBlock
        {
            Text = strings.Get(
                UiTextKey.ManagedMigrationMaintenanceBeginMessage),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetName(
            message,
            strings.Get(
                UiTextKey.ManagedMigrationMaintenanceBeginMessageName));
        var root = new Grid
        {
            MinWidth = 520,
            MinHeight = 220
        };
        var window = new Window
        {
            Title = strings.Get(
                UiTextKey.ManagedMigrationMaintenanceBeginTitle),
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
        var dialog = new ContentDialog
        {
            XamlRoot = await loaded.Task.WaitAsync(cancellationToken),
            Title = strings.Get(
                UiTextKey.ManagedMigrationMaintenanceBeginTitle),
            Content = message,
            PrimaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationMaintenanceBeginConfirm),
            CloseButtonText = strings.Get(
                UiTextKey.ManagedMigrationMaintenanceBeginCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "ManagedMigrationMaintenanceBeginDialog");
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
            return result == ContentDialogResult.Primary;
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<bool> ShowSourceReopenOnAppRootAsync(
        ManagedSpaceMigrationReview review,
        ManagedSpaceMigrationReceipt receipt,
        CancellationToken cancellationToken)
    {
        var message = new TextBlock
        {
            Text = string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.ManagedMigrationSourceReopenMessage),
                review.MigrationId,
                review.SpaceId,
                review.SourceRoot.CanonicalPath),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetName(
            message,
            strings.Get(
                UiTextKey.ManagedMigrationSourceReopenMessageName));

        var root = new Grid
        {
            MinWidth = 520,
            MinHeight = 220
        };
        var window = new Window
        {
            Title = strings.Get(
                UiTextKey.ManagedMigrationSourceReopenTitle),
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

        var dialog = new ContentDialog
        {
            XamlRoot = await loaded.Task.WaitAsync(cancellationToken),
            Title = strings.Get(
                UiTextKey.ManagedMigrationSourceReopenTitle),
            Content = message,
            PrimaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationSourceReopenConfirm),
            CloseButtonText = strings.Get(
                UiTextKey.ManagedMigrationSourceReopenCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "ManagedMigrationSourceReopenDialog");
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
            return ManagedSpaceMigrationSourceReopenDecision.IsConfirmed(
                result);
        }
        finally
        {
            window.Close();
        }
    }

    private string ReviewFacts(ManagedSpaceMigrationReview review)
    {
        string unknown =
            strings.Get(UiTextKey.ManagedMigrationUnknownValue);
        string noMigrations =
            strings.Get(UiTextKey.ManagedMigrationNoMigrations);
        string migrations = review.AppliedMigrations.Count == 0
            ? noMigrations
            : string.Join(", ", review.AppliedMigrations);
        return string.Join(
            Environment.NewLine,
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewIdFormat),
                review.MigrationId),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewSpaceIdFormat),
                review.SpaceId),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewSourceRootFormat),
                review.SourceRoot.CanonicalPath),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewTargetRootFormat),
                review.TargetRoot.CanonicalPath),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewSourceIdentityFormat),
                review.SourceRoot.Identity.VolumeSerialNumber,
                review.SourceRoot.Identity.FileId,
                review.SourceRoot.AncestryVerified
                    ? strings.Get(UiTextKey.ManagedMigrationYes)
                    : strings.Get(UiTextKey.ManagedMigrationNo)),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewTargetIdentityFormat),
                review.TargetRoot.Identity.VolumeSerialNumber,
                review.TargetRoot.Identity.FileId,
                review.TargetRoot.AncestryVerified
                    ? strings.Get(UiTextKey.ManagedMigrationYes)
                    : strings.Get(UiTextKey.ManagedMigrationNo)),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(
                    UiTextKey.ManagedMigrationReviewDescriptorFormat),
                review.SourceDescriptorSha256,
                review.TargetDescriptorSha256),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewRegistryFormat),
                review.RegistryGeneration,
                review.RegistrySha256),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewInventoryFormat),
                review.InventorySha256),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(
                    UiTextKey.ManagedMigrationReviewSourceDatabaseFormat),
                review.SourceDatabaseLength,
                review.SourceDatabaseSha256),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(
                    UiTextKey.ManagedMigrationReviewTargetDatabaseFormat),
                review.TargetDatabaseLength,
                review.TargetDatabaseSha256),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewMigrationsFormat),
                migrations),
            string.Format(
                CultureInfo.InvariantCulture,
                strings.Get(
                    UiTextKey.ManagedMigrationReviewMaintenanceEpochFormat),
                review.MaintenanceEpoch),
            string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ManagedMigrationReviewUnknownNote),
                unknown));
    }

}
