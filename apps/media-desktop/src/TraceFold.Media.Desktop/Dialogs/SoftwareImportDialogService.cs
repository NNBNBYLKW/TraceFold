using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed record SoftwareImportDialogResult(
    bool Committed,
    bool CleanupPending,
    bool Cancelled,
    SoftwareImportReceipt? Receipt,
    SoftwareImportException? Failure,
    IAsyncDisposable? RetainedResource,
    string? ErrorCode);

public interface ISoftwareImportDialogService
{
    bool IsAvailable { get; }

    Task<SoftwareImportDialogResult> ShowAsync(
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves the managed-only import service from this Host. It does not create a
/// lease, service, default software root or fallback path on unmanaged hosts.
/// </summary>
public sealed class WindowsSoftwareImportDialogService(
    IServiceProvider services,
    WindowContext windowContext,
    IFilePathPicker filePicker,
    IFolderPicker folderPicker,
    DesktopSpaceIdentityPresentation spaceIdentity)
    : ISoftwareImportDialogService
{
    public const string UnavailableCode =
        "software.import.unmanaged_space_unavailable";

    private ISoftwarePackageImportService? ImportService =>
        services.GetService<ISoftwarePackageImportService>();

    private ISoftwarePackageInspector? Inspector =>
        services.GetService<ISoftwarePackageInspector>();

    public bool IsAvailable =>
        ImportService is not null && Inspector is not null;

    public DesktopSpaceIdentityPresentation SpaceIdentity { get; } =
        spaceIdentity
        ?? throw new ArgumentNullException(nameof(spaceIdentity));

    public async Task<SoftwareImportDialogResult> ShowAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ISoftwarePackageImportService? import = ImportService;
        ISoftwarePackageInspector? inspector = Inspector;
        if (import is null || inspector is null)
        {
            return new(
                Committed: false,
                CleanupPending: false,
                Cancelled: false,
                Receipt: null,
                Failure: null,
                RetainedResource: null,
                ErrorCode: UnavailableCode);
        }

        IHostApplicationLifetime applicationLifetime =
            services.GetRequiredService<IHostApplicationLifetime>();
        MainWindow window = windowContext.MainWindow
            ?? throw new InvalidOperationException(
                "Main window is not available.");
        FrameworkElement content = window.Content as FrameworkElement
            ?? throw new InvalidOperationException(
                "Main window content is not available.");
        XamlRoot root = content.XamlRoot
            ?? throw new InvalidOperationException(
                "Main window XAML root is not available.");
        IUiStringProvider strings =
            services.GetRequiredService<IUiStringProvider>();
        IUiWriteGate? uiWrites = services.GetService<IUiWriteGate>();
        ILogger<SoftwareImportViewModel>? logger =
            services.GetService<ILogger<SoftwareImportViewModel>>();
        var viewModel = new SoftwareImportViewModel(
            import,
            inspector,
            filePicker,
            folderPicker,
            strings,
            uiWrites,
            logger);
        var dialog = new SoftwareImportDialog(
            viewModel,
            SpaceIdentity,
            applicationLifetime.ApplicationStopping)
        {
            XamlRoot = root
        };
        return await dialog.ShowEditorAsync(cancellationToken);
    }
}
