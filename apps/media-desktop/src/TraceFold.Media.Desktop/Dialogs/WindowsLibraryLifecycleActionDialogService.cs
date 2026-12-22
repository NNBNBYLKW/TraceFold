using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed class WindowsLibraryLifecycleActionDialogService(
    WindowContext windowContext,
    IUiStringProvider strings,
    DesktopSpaceIdentityPresentation space) : ILibraryLifecycleActionDialogService
{
    public async Task<bool> ConfirmAsync(
        LibraryLifecyclePreview preview,
        string displayName,
        string actualFilename,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(actualFilename);
        cancellationToken.ThrowIfCancellationRequested();
        LibraryLifecycleAction action = preview.Request.Action;
        if (!space.MatchesSpace(preview.Binding.Scope.SpaceId))
        {
            throw new InvalidOperationException(strings.Get(UiTextKey.LibraryLifecycleBindingChanged));
        }
        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action));
        }

        var warning = new TextBlock
        {
            Text = strings.Get(WarningKey(action)),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(
            warning,
            "LibraryLifecycleActionConfirmationMessage");
        AutomationProperties.SetName(
            warning,
            strings.Get(WarningKey(action)));
        var content = new StackPanel
        {
            MinWidth = 420,
            Spacing = 10
        };
        content.Children.Add(warning);
        content.Children.Add(new TextBlock
        {
            Text = space.AccessibleName,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.LibraryLifecycleAssetIdentityFormat),
                displayName, actualFilename, preview.Binding.AssetId),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });

        var dialog = new ContentDialog
        {
            XamlRoot = ResolveXamlRoot(),
            Title = strings.Get(TitleKey(action)),
            Content = content,
            PrimaryButtonText = strings.Get(PrimaryKey(action)),
            CloseButtonText = strings.Get(UiTextKey.CommonCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "LibraryLifecycleActionConfirmDialog");
        AutomationProperties.SetName(
            dialog,
            strings.Get(TitleKey(action)));
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () => dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        ContentDialogResult result = await dialog.ShowAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary;
    }

    private static string TitleKey(LibraryLifecycleAction action) =>
        action switch
        {
            LibraryLifecycleAction.Archive =>
                UiTextKey.LibraryArchiveDialogTitle,
            LibraryLifecycleAction.Remove =>
                UiTextKey.LibraryRemoveDialogTitle,
            LibraryLifecycleAction.Restore =>
                UiTextKey.LibraryRestoreDialogTitle,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

    private static string WarningKey(LibraryLifecycleAction action) =>
        action switch
        {
            LibraryLifecycleAction.Archive =>
                UiTextKey.LibraryArchiveDialogWarning,
            LibraryLifecycleAction.Remove =>
                UiTextKey.LibraryRemoveDialogWarning,
            LibraryLifecycleAction.Restore =>
                UiTextKey.LibraryRestoreDialogWarning,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

    private static string PrimaryKey(LibraryLifecycleAction action) =>
        action switch
        {
            LibraryLifecycleAction.Archive =>
                UiTextKey.LibraryArchiveDialogPrimary,
            LibraryLifecycleAction.Remove =>
                UiTextKey.LibraryRemoveDialogPrimary,
            LibraryLifecycleAction.Restore =>
                UiTextKey.LibraryRestoreDialogPrimary,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

    private XamlRoot ResolveXamlRoot()
    {
        MainWindow window = windowContext.MainWindow
            ?? throw new InvalidOperationException(
                "Main window is not available.");
        FrameworkElement content = window.Content as FrameworkElement
            ?? throw new InvalidOperationException(
                "Main window content is not available.");
        return content.XamlRoot
            ?? throw new InvalidOperationException(
                "Main window XAML root is not available.");
    }
}
