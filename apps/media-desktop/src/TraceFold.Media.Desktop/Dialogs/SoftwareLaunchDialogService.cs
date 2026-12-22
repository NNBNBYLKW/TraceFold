using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Dialogs;

/// <summary>
/// Frozen Library-card identity supplied when the user explicitly opens launch
/// choices. It contains no path, root, process or Host capability.
/// </summary>
public sealed record SoftwareLaunchTarget(
    Guid AssetId,
    long MetadataVersion,
    long? LifecycleVersion);

/// <summary>
/// Explicit user selection bound to one existing launch target. It carries
/// only the unchanged target identity, ordinal and safe display label.
/// </summary>
public sealed record SoftwareLaunchEntryBinding(
    SoftwareLaunchTarget Target,
    int Ordinal,
    string SafeLabel);

/// <summary>
/// Frozen display-only snapshot of the Host-bound space captured for one
/// launch confirmation. It is never used as launch authority.
/// </summary>
public sealed record SoftwareLaunchSpaceDisplay(
    string DisplayName,
    string FullSpaceId,
    string AccessibleName,
    string IdAccessibleName,
    bool IsManaged);

/// <summary>
/// Frozen display-only package identity supplied by the selected Library row.
/// It contains only the public display name and registered leaf filename.
/// </summary>
public sealed record SoftwareLaunchPackageDisplay(
    Guid AssetId,
    long MetadataVersion,
    long LifecycleVersion,
    string DisplayName,
    string ActualFilename);

/// <summary>
/// Immutable confirmation card data shown beside the unchanged launch target.
/// The target/version checks reject stale or mismatched display snapshots;
/// actual launch authorization still comes only from the existing service.
/// </summary>
public sealed record SoftwareLaunchPresentationSnapshot(
    SoftwareLaunchSpaceDisplay Space,
    SoftwareLaunchPackageDisplay Package);

internal static class SoftwareLaunchPresentationRules
{
    internal static SoftwareLaunchPresentationSnapshot? Create(
        SoftwareLaunchTarget target,
        SoftwareLaunchPackageDisplay package,
        DesktopSpaceIdentityPresentation? spaceIdentity)
    {
        if (spaceIdentity is null
            || target.AssetId == Guid.Empty
            || target.MetadataVersion < 0
            || target.LifecycleVersion is not > 0)
        {
            return null;
        }

        var snapshot = new SoftwareLaunchPresentationSnapshot(
            new SoftwareLaunchSpaceDisplay(
                spaceIdentity.DisplayName,
                spaceIdentity.FullSpaceId,
                spaceIdentity.AccessibleName,
                spaceIdentity.IdAccessibleName,
                spaceIdentity.IsManaged),
            package);
        return MatchesTarget(snapshot, target) ? snapshot : null;
    }

    internal static bool MatchesTarget(
        SoftwareLaunchPresentationSnapshot? snapshot,
        SoftwareLaunchTarget target)
    {
        if (snapshot?.Space is not { } space
            || snapshot.Package is not { } package
            || target.AssetId == Guid.Empty
            || target.MetadataVersion < 0
            || target.LifecycleVersion is not > 0)
        {
            return false;
        }

        if (package.AssetId != target.AssetId
            || package.MetadataVersion != target.MetadataVersion
            || package.LifecycleVersion != target.LifecycleVersion.Value
            || !IsValidPackage(package)
            || !IsValidSpace(space))
        {
            return false;
        }

        return true;
    }

    private static bool IsValidPackage(SoftwareLaunchPackageDisplay package)
    {
        string filename = package.ActualFilename;
        return !string.IsNullOrWhiteSpace(package.DisplayName)
            && package.DisplayName.IndexOf('\0') < 0
            && !string.IsNullOrWhiteSpace(filename)
            && !Path.IsPathRooted(filename)
            && !Path.IsPathFullyQualified(filename)
            && filename.IndexOf('/') < 0
            && filename.IndexOf('\\') < 0
            && filename.IndexOf(':') < 0
            && !filename.Any(char.IsControl)
            && !string.Equals(filename, ".", StringComparison.Ordinal)
            && !string.Equals(filename, "..", StringComparison.Ordinal);
    }

    private static bool IsValidSpace(SoftwareLaunchSpaceDisplay space)
    {
        if (string.IsNullOrWhiteSpace(space.DisplayName)
            || string.IsNullOrWhiteSpace(space.FullSpaceId)
            || string.IsNullOrWhiteSpace(space.AccessibleName)
            || string.IsNullOrWhiteSpace(space.IdAccessibleName)
            || space.DisplayName.IndexOf('\0') >= 0
            || space.FullSpaceId.IndexOf('\0') >= 0)
        {
            return false;
        }

        return !space.IsManaged
            || Guid.TryParseExact(space.FullSpaceId, "D", out _);
    }
}

public sealed record SoftwareLaunchDialogResult(
    bool Started,
    bool Existing,
    bool Cancelled,
    string? ErrorCode,
    Exception? Failure,
    IReadOnlyList<Exception> FailureHolders,
    IReadOnlyList<SoftwareLaunchAttemptObservation> StartAttempts);

public interface ISoftwareLaunchDialogService
{
    bool IsAvailable { get; }

    Task<SoftwareLaunchDialogResult> ShowAsync(
        SoftwareLaunchTarget target,
        SoftwareLaunchPackageDisplay package,
        CancellationToken cancellationToken);

    Task<SoftwareLaunchDialogResult> ShowEntryReviewAsync(
        SoftwareLaunchEntryBinding binding,
        SoftwareLaunchPackageDisplay package,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves managed-only launch services lazily from this Host. Construction
/// performs no query, start, filesystem or process operation.
/// </summary>
public sealed class WindowsSoftwareLaunchDialogService(
    IServiceProvider services,
    WindowContext windowContext) : ISoftwareLaunchDialogService
{
    public const string UnavailableCode =
        "software.launch.unmanaged_space_unavailable";

    public const string TargetUnavailableCode =
        "software.launch.target_unavailable";

    public const string EntryBindingChangedCode =
        "software.launch.choice_binding_changed";

    public const string PresentationUnavailableCode =
        "software.launch.target_identity_unavailable";

    private ISoftwareLaunchChoiceReader? ChoiceReader =>
        services.GetService<ISoftwareLaunchChoiceReader>();

    private ISoftwareLaunchService? LaunchService =>
        services.GetService<ISoftwareLaunchService>();

    public bool IsAvailable =>
        ChoiceReader is not null && LaunchService is not null;

    public async Task<SoftwareLaunchDialogResult> ShowAsync(
        SoftwareLaunchTarget target,
        SoftwareLaunchPackageDisplay package,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(package);
        return await ShowCoreAsync(
            target,
            package,
            entryBinding: null,
            cancellationToken);
    }

    public async Task<SoftwareLaunchDialogResult> ShowEntryReviewAsync(
        SoftwareLaunchEntryBinding binding,
        SoftwareLaunchPackageDisplay package,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(package);
        SoftwareLaunchTarget target = binding.Target
            ?? throw new ArgumentException(
                "An entry binding requires a launch target.",
                nameof(binding));
        return await ShowCoreAsync(
            target,
            package,
            binding,
            cancellationToken);
    }

    private async Task<SoftwareLaunchDialogResult> ShowCoreAsync(
        SoftwareLaunchTarget target,
        SoftwareLaunchPackageDisplay package,
        SoftwareLaunchEntryBinding? entryBinding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(package);
        cancellationToken.ThrowIfCancellationRequested();
        if (target.AssetId == Guid.Empty
            || target.MetadataVersion < 0
            || target.LifecycleVersion is not > 0)
        {
            return Failed(TargetUnavailableCode);
        }
        if (entryBinding is not null
            && (entryBinding.Target is not { } bindingTarget
                || bindingTarget != target
                || entryBinding.Ordinal < 0
                || string.IsNullOrEmpty(entryBinding.SafeLabel)))
        {
            return Failed(EntryBindingChangedCode);
        }

        ISoftwareLaunchChoiceReader? choiceReader = ChoiceReader;
        ISoftwareLaunchService? launchService = LaunchService;
        if (choiceReader is null || launchService is null)
        {
            return Failed(UnavailableCode);
        }

        DesktopSpaceIdentityPresentation? spaceIdentity =
            services.GetService<DesktopSpaceIdentityPresentation>();
        SoftwareLaunchPresentationSnapshot? presentation =
            SoftwareLaunchPresentationRules.Create(
                target,
                package,
                spaceIdentity);
        if (presentation is null)
        {
            return Failed(PresentationUnavailableCode);
        }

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
        ILogger<SoftwareLaunchDialogViewModel>? logger =
            services.GetService<ILogger<SoftwareLaunchDialogViewModel>>();
        var viewModel = new SoftwareLaunchDialogViewModel(
            choiceReader,
            launchService,
            strings,
            logger,
            presentation);
        var dialog = new SoftwareLaunchDialog(viewModel)
        {
            XamlRoot = root
        };
        return entryBinding is null
            ? await dialog.ShowEditorAsync(target, cancellationToken)
            : await dialog.ShowEntryReviewAsync(
                entryBinding,
                cancellationToken);
    }

    private static SoftwareLaunchDialogResult Failed(string errorCode) =>
        new(
            Started: false,
            Existing: false,
            Cancelled: false,
            ErrorCode: errorCode,
            Failure: null,
            FailureHolders: Array.Empty<Exception>(),
            StartAttempts: Array.Empty<
                SoftwareLaunchAttemptObservation>());
}
