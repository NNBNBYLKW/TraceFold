using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Dialogs;

public interface IComicReaderBookmarkDeleteConfirmationService
{
    Task<bool> ConfirmAsync(
        ComicReaderBookmarkDeletePrompt prompt,
        XamlRoot xamlRoot,
        IUiStringProvider strings,
        CancellationToken cancellationToken);
}

public sealed class ComicReaderBookmarkDeleteConfirmationService
    : IComicReaderBookmarkDeleteConfirmationService
{
    public async Task<bool> ConfirmAsync(
        ComicReaderBookmarkDeletePrompt prompt,
        XamlRoot xamlRoot,
        IUiStringProvider strings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(strings);
        cancellationToken.ThrowIfCancellationRequested();

        var message = new TextBlock
        {
            Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey
                        .ComicReaderBookmarkDeleteConfirmationFormat),
                prompt.BookmarkLabel,
                prompt.PageNumber,
                prompt.PageCount,
                prompt.VolumeDisplayName),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(
            message,
            "ComicReaderBookmarkDeleteConfirmationMessage");
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = strings.Get(
                UiTextKey.ComicReaderBookmarkDeleteTitle),
            Content = message,
            PrimaryButtonText = strings.Get(
                UiTextKey.ComicReaderBookmarkDeleteConfirm),
            CloseButtonText = strings.Get(UiTextKey.CommonCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "ComicReaderBookmarkDeleteConfirmDialog");
        AutomationProperties.SetName(
            dialog,
            strings.Get(
                UiTextKey.ComicReaderBookmarkDeleteDialogName));
        int opened = 0;
        int closed = 0;
        var dispatcherQueue = dialog.DispatcherQueue;
        var closeGate = new BookmarkDeleteDialogCloseGate(
            () => Volatile.Read(ref opened) != 0
                && Volatile.Read(ref closed) == 0,
            () => dialog.Visibility == Visibility.Visible,
            () => dispatcherQueue?.HasThreadAccess == true,
            callback => dispatcherQueue?.TryEnqueue(
                () => callback()) == true,
            dialog.Hide);
        dialog.Opened += (_, _) =>
        {
            Volatile.Write(ref opened, 1);
            if (cancellationToken.IsCancellationRequested)
                closeGate.TryRequestHide();
        };
        dialog.Closed += (_, _) =>
            Volatile.Write(ref closed, 1);
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () => closeGate.TryRequestHide());
        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        finally
        {
            Volatile.Write(ref closed, 1);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary;
    }
}
