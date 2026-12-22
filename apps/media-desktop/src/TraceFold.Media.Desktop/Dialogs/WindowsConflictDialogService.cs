using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed class WindowsConflictDialogService(
    WindowContext windowContext,
    IUiStringProvider strings,
    IMediaOperationCoordinator operations)
    : IConflictDialogService
{
    public async Task<ConflictDialogResult?> ShowAsync(
        ConflictCaseDto conflict,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        MainWindow window = windowContext.MainWindow
            ?? throw new InvalidOperationException("Main window is not available.");
        FrameworkElement content = window.Content as FrameworkElement
            ?? throw new InvalidOperationException("Main window content is not available.");
        XamlRoot root = content.XamlRoot
            ?? throw new InvalidOperationException("Main window XAML root is not available.");
        var dialog = new ConflictComparisonDialog(
            conflict,
            strings,
            operations)
        {
            XamlRoot = root
        };
        return await dialog.ShowDecisionAsync(cancellationToken);
    }
}
