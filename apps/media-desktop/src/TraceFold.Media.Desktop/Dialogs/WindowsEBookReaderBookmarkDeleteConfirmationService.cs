using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed class WindowsEBookReaderBookmarkDeleteConfirmationService(
    WindowContext windowContext,
    IUiStringProvider strings)
    : IEBookReaderBookmarkDeleteConfirmationService
{
    public async Task<bool> ConfirmAsync(
        EBookReaderBookmarkDeletePrompt prompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        cancellationToken.ThrowIfCancellationRequested();

        var message = new TextBlock
        {
            Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.EBookReaderBookmarkDeleteConfirmationFormat),
                prompt.BookmarkLabel,
                prompt.BookTitle,
                prompt.PositionText),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(
            message,
            "EBookReaderBookmarkDeleteConfirmationMessage");
        AutomationProperties.SetName(
            message,
            strings.Get(
                UiTextKey.EBookReaderBookmarkDeleteDialogName));

        var content = new StackPanel
        {
            MinWidth = 420,
            Spacing = 10
        };
        content.Children.Add(message);
        content.Children.Add(new TextBlock
        {
            Text = prompt.BookTitle,
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            XamlRoot = ResolveXamlRoot(),
            Title = strings.Get(
                UiTextKey.EBookReaderBookmarkDeleteTitle),
            Content = content,
            PrimaryButtonText = strings.Get(
                UiTextKey.EBookReaderBookmarkDeleteConfirm),
            CloseButtonText = strings.Get(UiTextKey.CommonCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            "EBookReaderBookmarkDeleteConfirmDialog");
        AutomationProperties.SetName(
            dialog,
            strings.Get(
                UiTextKey.EBookReaderBookmarkDeleteDialogName));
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
        dialog.Closed += (_, _) => Volatile.Write(ref closed, 1);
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

internal sealed class BookmarkDeleteDialogCloseGate(
    Func<bool> isLifecycleOpen,
    Func<bool> isUiOpen,
    Func<bool> hasThreadAccess,
    Func<Action, bool> enqueue,
    Action hide)
{
    private int _hideRequested;

    public bool TryRequestHide()
    {
        if (!isLifecycleOpen()
            || Interlocked.Exchange(ref _hideRequested, 1) != 0)
        {
            return false;
        }

        bool hideCalled = false;

        void HideIfCurrent()
        {
            Interlocked.Exchange(ref _hideRequested, 0);
            if (!isLifecycleOpen() || !isUiOpen())
                return;
            hideCalled = true;
            try
            {
                hide();
            }
            catch (InvalidOperationException)
            {
            }
            catch (COMException)
            {
            }
        }

        if (hasThreadAccess())
        {
            HideIfCurrent();
            return hideCalled;
        }

        bool queued;
        try
        {
            queued = enqueue(HideIfCurrent);
        }
        catch
        {
            Interlocked.Exchange(ref _hideRequested, 0);
            return false;
        }
        if (!queued)
            Interlocked.Exchange(ref _hideRequested, 0);
        return queued;
    }
}
