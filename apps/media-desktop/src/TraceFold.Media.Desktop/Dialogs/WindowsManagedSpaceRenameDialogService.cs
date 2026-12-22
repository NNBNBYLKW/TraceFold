using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed class WindowsManagedSpaceRenameDialogService(
    WindowContext windowContext,
    IUiStringProvider strings)
    : IManagedSpaceRenameDialogService
{
    public async Task<string?> PromptDisplayNameAsync(
        ManagedSpaceRenameNameRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var input = new TextBox
        {
            Header = strings.Get(
                UiTextKey.DataSpacesRenameNewNameLabel),
            PlaceholderText = strings.Get(
                UiTextKey.DataSpacesRenameNewNamePlaceholder),
            MaxLength = 128,
            Text = string.Empty
        };
        AutomationProperties.SetAutomationId(
            input,
            "ManagedSpaceRenameDisplayName");
        AutomationProperties.SetName(
            input,
            strings.Get(
                UiTextKey.DataSpacesRenameNewNameLabel));
        var validation = new TextBlock
        {
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Microsoft.UI.Colors.Firebrick),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetAutomationId(
            validation,
            "ManagedSpaceRenameValidation");
        var content = new StackPanel
        {
            Spacing = 10
        };
        content.Children.Add(new TextBlock
        {
            Text = strings.Get(
                UiTextKey.DataSpacesRenamePromptDescription),
            TextWrapping = TextWrapping.Wrap
        });
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameCurrentHostLabel),
            request.CurrentSpaceName
                + Environment.NewLine
                + request.CurrentSpaceId);
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameTargetLabel),
            request.TargetDisplayName
                + Environment.NewLine
                + request.TargetSpaceId
                + Environment.NewLine
                + request.TargetRoot);
        content.Children.Add(input);
        content.Children.Add(validation);

        var dialog = CreateDialog(
            strings.Get(UiTextKey.DataSpacesRenameDialogTitle),
            content,
            strings.Get(UiTextKey.DataSpacesRenameReviewButton),
            "ManagedSpaceRenameDialog");
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string candidate = input.Text.Trim();
            if (string.IsNullOrWhiteSpace(candidate)
                || candidate != input.Text
                || candidate.Length > 128
                || candidate.Any(char.IsControl))
            {
                args.Cancel = true;
                validation.Text = strings.Get(
                    UiTextKey.DataSpacesRenameNameInvalid);
                validation.Visibility = Visibility.Visible;
            }
        };
        ContentDialogResult result =
            await ShowWithCancellationAsync(
                dialog,
                cancellationToken);
        return result == ContentDialogResult.Primary
            ? input.Text.Trim()
            : null;
    }

    public async Task<bool> ConfirmRenameAsync(
        ManagedSpaceRenamePreview preview,
        string currentSpaceName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preview);
        cancellationToken.ThrowIfCancellationRequested();
        if (!preview.CanApply)
        {
            throw new InvalidOperationException(
                preview.ReasonCode);
        }
        var content = new StackPanel
        {
            Spacing = 10
        };
        content.Children.Add(new TextBlock
        {
            Text = strings.Get(
                UiTextKey.DataSpacesRenameConfirmationWarning),
            TextWrapping = TextWrapping.Wrap
        });
        AddRenameFacts(
            content,
            currentSpaceName,
            preview.CurrentSpaceId,
            preview.TargetSpaceId,
            preview.OldDisplayName,
            preview.NewDisplayName,
            preview.CanonicalRoot,
            preview.OldDescriptorSha256,
            preview.NewDescriptorSha256,
            preview.OperationId);
        var dialog = CreateDialog(
            strings.Get(
                UiTextKey.DataSpacesRenameConfirmationTitle),
            content,
            strings.Get(UiTextKey.DataSpacesRenameConfirmButton),
            "ManagedSpaceRenameConfirmationDialog");
        ContentDialogResult result =
            await ShowWithCancellationAsync(
                dialog,
                cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmRecoveryAsync(
        ManagedSpaceRenameRecoveryPreview preview,
        string currentSpaceName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preview);
        cancellationToken.ThrowIfCancellationRequested();
        if (!preview.CanRecover)
        {
            throw new InvalidOperationException(
                preview.StateCode);
        }
        var content = new StackPanel
        {
            Spacing = 10
        };
        content.Children.Add(new TextBlock
        {
            Text = strings.Get(
                UiTextKey.DataSpacesRenameRecoveryWarning),
            TextWrapping = TextWrapping.Wrap
        });
        AddRenameFacts(
            content,
            currentSpaceName,
            preview.CurrentSpaceId,
            preview.TargetSpaceId,
            preview.OldDisplayName,
            preview.NewDisplayName,
            preview.CanonicalRoot,
            preview.OldDescriptorSha256,
            preview.NewDescriptorSha256,
            preview.OperationId);
        AddFact(
            content,
            strings.Get(
                UiTextKey.DataSpacesRenameRecoveryStateLabel),
            preview.StateCode);
        AddFact(
            content,
            strings.Get(
                UiTextKey.DataSpacesRenameRecoveryIntentShaLabel),
            preview.IntentSha256);
        var dialog = CreateDialog(
            strings.Get(
                UiTextKey.DataSpacesRenameRecoveryDialogTitle),
            content,
            strings.Get(
                UiTextKey.DataSpacesRenameRecoveryConfirmButton),
            "ManagedSpaceRenameRecoveryDialog");
        ContentDialogResult result =
            await ShowWithCancellationAsync(
                dialog,
                cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary;
    }

    private void AddRenameFacts(
        StackPanel content,
        string currentSpaceName,
        SpaceId currentSpaceId,
        SpaceId targetSpaceId,
        string oldName,
        string newName,
        string root,
        string oldDigest,
        string newDigest,
        Guid operationId)
    {
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameCurrentHostLabel),
            currentSpaceName
                + Environment.NewLine
                + currentSpaceId);
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameTargetLabel),
            targetSpaceId
                + Environment.NewLine
                + root);
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameFromToLabel),
            oldName
                + Environment.NewLine
                + "→ "
                + newName);
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameOldDigestLabel),
            oldDigest);
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameNewDigestLabel),
            newDigest);
        AddFact(
            content,
            strings.Get(UiTextKey.DataSpacesRenameOperationIdLabel),
            operationId.ToString("D"));
    }

    private static void AddFact(
        StackPanel content,
        string label,
        string value)
    {
        var valueBlock = new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(
                "Consolas"),
            FontSize = 12
        };
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontWeight =
                Microsoft.UI.Text.FontWeights.SemiBold
        });
        content.Children.Add(valueBlock);
    }

    private ContentDialog CreateDialog(
        string title,
        UIElement content,
        string primaryButtonText,
        string automationId)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = ResolveXamlRoot(),
            Title = title,
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 560,
                HorizontalScrollBarVisibility =
                    ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility =
                    ScrollBarVisibility.Auto
            },
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = strings.Get(
                UiTextKey.CommonCancel),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(
            dialog,
            automationId);
        AutomationProperties.SetName(dialog, title);
        return dialog;
    }

    private static async Task<ContentDialogResult>
        ShowWithCancellationAsync(
            ContentDialog dialog,
            CancellationToken cancellationToken)
    {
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
            {
                closeGate.TryRequestHide();
            }
        };
        dialog.Closed += (_, _) =>
            Volatile.Write(ref closed, 1);
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () => closeGate.TryRequestHide());
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            Volatile.Write(ref closed, 1);
        }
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
