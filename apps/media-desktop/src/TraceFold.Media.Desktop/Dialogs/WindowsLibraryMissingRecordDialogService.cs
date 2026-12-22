using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed class WindowsLibraryMissingRecordDialogService(
    WindowContext windowContext,
    IUiStringProvider strings) : ILibraryMissingRecordDialogService
{
    public async Task<bool> ConfirmRemovalAsync(
        LibraryMissingRecordDto record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        cancellationToken.ThrowIfCancellationRequested();

        var content = new StackPanel
        {
            MinWidth = 420,
            Spacing = 10
        };
        var warning = new TextBlock
        {
            Text = strings.Get(UiTextKey.LibraryMissingRemoveWarning),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(warning, "LibraryMissingRemoveConfirmationMessage");
        AutomationProperties.SetName(
            warning,
            strings.Get(UiTextKey.LibraryMissingRemoveWarningName));
        content.Children.Add(warning);
        content.Children.Add(new TextBlock
        {
            Text = $"{record.DisplayName}\n{record.ActualFilename}\n{record.RelativePath}",
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            XamlRoot = ResolveXamlRoot(),
            Title = strings.Get(UiTextKey.LibraryMissingRemoveTitle),
            Content = content,
            PrimaryButtonText = strings.Get(
                UiTextKey.LibraryMissingRemovePrimary),
            CloseButtonText = strings.Get(UiTextKey.CommonCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(dialog, "LibraryMissingRemoveConfirmDialog");
        AutomationProperties.SetName(
            dialog,
            strings.Get(UiTextKey.LibraryMissingRemoveDialogName));
        using CancellationTokenRegistration registration =
            cancellationToken.Register(() => dialog.DispatcherQueue.TryEnqueue(
                dialog.Hide));
        ContentDialogResult result = await dialog.ShowAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmReassociationAsync(
        LibraryMissingReassociationProposal proposal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        cancellationToken.ThrowIfCancellationRequested();

        var content = new StackPanel
        {
            MinWidth = 460,
            Spacing = 10
        };
        var warning = new TextBlock
        {
            Text = strings.Get(
                UiTextKey.LibraryMissingReassociateWarning),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(
            warning,
            "LibraryMissingReassociateConfirmationMessage");
        AutomationProperties.SetName(
            warning,
            strings.Get(
                UiTextKey.LibraryMissingReassociateDialogName));
        content.Children.Add(warning);
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.LibraryMissingReassociateProposalFormat),
                proposal.ExpectedRelativePath,
                proposal.TargetRelativePath),
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            XamlRoot = ResolveXamlRoot(),
            Title = strings.Get(
                UiTextKey.LibraryMissingReassociateTitle),
            Content = content,
            PrimaryButtonText = strings.Get(
                UiTextKey.LibraryMissingReassociatePrimary),
            CloseButtonText = strings.Get(UiTextKey.CommonCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "LibraryMissingReassociateConfirmDialog");
        AutomationProperties.SetName(
            dialog,
            strings.Get(
                UiTextKey.LibraryMissingReassociateDialogName));
        using CancellationTokenRegistration registration =
            cancellationToken.Register(() =>
                dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        ContentDialogResult result = await dialog.ShowAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary;
    }

    private XamlRoot ResolveXamlRoot()
    {
        MainWindow window = windowContext.MainWindow
            ?? throw new InvalidOperationException("Main window is not available.");
        FrameworkElement content = window.Content as FrameworkElement
            ?? throw new InvalidOperationException(
                "Main window content is not available.");
        return content.XamlRoot
            ?? throw new InvalidOperationException(
                "Main window XAML root is not available.");
    }
}
