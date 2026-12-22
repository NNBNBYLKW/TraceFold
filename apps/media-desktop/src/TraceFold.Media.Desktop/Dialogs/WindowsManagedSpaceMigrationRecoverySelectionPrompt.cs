using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Dialogs;

/// <summary>
/// Startup-only selector for registered recovery summaries. It does not start a
/// recovery until all fresh admission and review checks have succeeded.
/// </summary>
public sealed class WindowsManagedSpaceMigrationRecoverySelectionPrompt(
    DispatcherQueue dispatcherQueue,
    IUiStringProvider strings)
{
    public Task<ManagedSpaceRelocationRecoverySummary?> SelectAsync(
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary> candidates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            throw new ArgumentException(
                "At least one recovery summary is required.",
                nameof(candidates));
        }
        cancellationToken.ThrowIfCancellationRequested();

        var completion =
            new TaskCompletionSource<
                ManagedSpaceRelocationRecoverySummary?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(
                    await ShowOnAppRootAsync(
                        candidates,
                        cancellationToken));
            }
            catch (OperationCanceledException)
            {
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
                    "The App-root recovery selector dispatcher is unavailable."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    private async Task<ManagedSpaceRelocationRecoverySummary?>
        ShowOnAppRootAsync(
            IReadOnlyList<ManagedSpaceRelocationRecoverySummary> summaries,
            CancellationToken cancellationToken)
    {
        ManagedSpaceMigrationRecoveryCandidateViewModel[] candidates =
            summaries
                .Select(summary => new
                    ManagedSpaceMigrationRecoveryCandidateViewModel(
                        summary,
                        strings))
                .ToArray();
        var list = new ListView
        {
            ItemsSource = candidates,
            DisplayMemberPath =
                nameof(ManagedSpaceMigrationRecoveryCandidateViewModel.Title),
            MinHeight = 160,
            MaxHeight = 260
        };
        AutomationProperties.SetAutomationId(
            list,
            "ManagedSpaceRecoveryStartupCandidates");
        var facts = new TextBlock
        {
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(
            facts,
            "ManagedSpaceRecoveryStartupFacts");

        var content = new StackPanel
        {
            MinWidth = 620,
            Spacing = 10
        };
        content.Children.Add(new TextBlock
        {
            Text = strings.Get(
                UiTextKey.ManagedMigrationRecoveryDescription),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = strings.Get(
                UiTextKey.ManagedMigrationRecoveryReviewWarning),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(list);
        content.Children.Add(new ScrollViewer
        {
            MaxHeight = 260,
            Content = facts,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var root = new Grid
        {
            MinWidth = 620,
            MinHeight = 420
        };
        var window = new Window
        {
            Title = strings.Get(
                UiTextKey.ManagedMigrationRecoveryHeading),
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
                UiTextKey.ManagedMigrationRecoveryHeading),
            Content = content,
            PrimaryButtonText = strings.Get(
                UiTextKey.ManagedMigrationRecoveryResume),
            CloseButtonText = strings.Get(
                UiTextKey.ManagedMigrationRecoveryLeavePending),
            IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Primary
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "ManagedSpaceRecoveryStartupDialog");

        void UpdateSelection()
        {
            ManagedSpaceMigrationRecoveryCandidateViewModel? selected =
                list.SelectedItem as
                    ManagedSpaceMigrationRecoveryCandidateViewModel;
            facts.Text = selected?.FactsText ?? string.Empty;
            dialog.IsPrimaryButtonEnabled =
                selected?.CanSelect == true;
        }

        list.SelectionChanged += (_, _) => UpdateSelection();
        list.SelectedItem =
            candidates.FirstOrDefault(candidate => candidate.CanSelect)
            ?? candidates[0];
        UpdateSelection();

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
            if (result != ContentDialogResult.Primary
                || list.SelectedItem is not
                    ManagedSpaceMigrationRecoveryCandidateViewModel
                    selected)
            {
                return null;
            }

            ManagedSpaceMigrationRecoveryRequest request =
                selected.Request;
            return summaries.First(summary =>
                summary.MigrationId == request.MigrationId
                && summary.SelectedMaintenanceEpoch
                    == request.MaintenanceEpoch
                && StringComparer.OrdinalIgnoreCase.Equals(
                    summary.RegistryRawSha256,
                    request.RegistrySha256));
        }
        finally
        {
            window.Close();
        }
    }
}
