using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Services;

public sealed record DesktopSpaceIdentity(SpaceContext? ManagedContext);

public interface IFilePathPicker
{
    Task<string?> PickFileAsync(
        string title,
        IReadOnlyList<string> extensions,
        CancellationToken cancellationToken);
}

public sealed class WindowsFilePathPicker(
    WindowContext windowContext,
    ILogger<WindowsFilePathPicker> logger) : IFilePathPicker
{
    public async Task<string?> PickFileAsync(
        string title,
        IReadOnlyList<string> extensions,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(extensions);
        if (extensions.Count == 0)
        {
            throw new ArgumentException(
                "At least one file extension is required.",
                nameof(extensions));
        }

        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation =
                Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            CommitButtonText = title,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.List
        };
        foreach (string extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            windowContext.GetWindowHandle());
        logger.LogInformation("DataSpacesFilePickerOpened");
        try
        {
            Windows.Storage.StorageFile? file =
                await picker.PickSingleFileAsync().AsTask(cancellationToken);
            logger.LogInformation(
                "DataSpacesFilePickerCompleted HasSelection={HasSelection} HasPhysicalPath={HasPhysicalPath}",
                file is not null,
                !string.IsNullOrWhiteSpace(file?.Path));
            return file?.Path;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "DataSpacesFilePickerFailed");
            throw;
        }
    }
}

public sealed record ManagedSpaceLaunchRequestResult(
    bool Requested,
    string? ErrorCode);

public interface IManagedSpaceLauncher
{
    Task<ManagedSpaceLaunchRequestResult> RequestOpenAsync(
        SpaceId spaceId,
        CancellationToken cancellationToken);
}

public interface IDataSpacesBackend
{
    ValueTask<SpaceCatalogSnapshot> ReadCatalogAsync(
        CancellationToken cancellationToken);

    Task<ManagedSpaceCreationResult> CreateBlankSpaceAsync(
        ManagedSpaceCreationRequest request,
        CancellationToken cancellationToken);

    Task<ManagedSpaceLaunchRequestResult> RequestOpenAsync(
        SpaceId spaceId,
        CancellationToken cancellationToken);

    ValueTask<OfflineSpaceRootCheckResult> CheckOfflineRootAsync(
        SpaceId spaceId,
        string candidateRoot,
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRenamePreview> PreviewRenameAsync(
        SpaceId currentSpaceId,
        SpaceId targetSpaceId,
        string newDisplayName,
        CancellationToken cancellationToken);

    Task<ManagedSpaceRenameResult> RenameAsync(
        ManagedSpaceRenameRequest request,
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRenameRecoveryPreview?>
        PreviewRenameRecoveryAsync(
            SpaceId currentSpaceId,
            SpaceId targetSpaceId,
            Guid operationId,
            CancellationToken cancellationToken);

    Task<ManagedSpaceRenameResult> RecoverRenameAsync(
        ManagedSpaceRenameRecoveryRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Keeps the production registry and native resolver behind a lazy boundary.
/// Construction performs no registry, filesystem, catalog, database, or Host I/O.
/// </summary>
public sealed class DataSpacesBackend : IDataSpacesBackend
{
    private readonly Lazy<JsonRootClaimCoordinator> _coordinator;
    private readonly Lazy<ManagedSpaceCreationService> _creation;
    private readonly Lazy<WindowsManagedSpaceLauncher> _launcher;

    public DataSpacesBackend(
        IProcessStarter processStarter,
        IManagedSpaceExecutablePathProvider executablePathProvider,
        Lazy<JsonRootClaimCoordinator> spaceCoordinator)
        : this(
            processStarter,
            executablePathProvider,
            spaceCoordinator,
            ownedValidationChildMarkerSource: null,
            rootIdentityProbe: null)
    {
    }

    public DataSpacesBackend(
        IProcessStarter processStarter,
        IManagedSpaceExecutablePathProvider executablePathProvider,
        Lazy<JsonRootClaimCoordinator> spaceCoordinator,
        IOwnedValidationChildMarkerSource? ownedValidationChildMarkerSource,
        IRootIdentityProbe? rootIdentityProbe = null)
    {
        ArgumentNullException.ThrowIfNull(processStarter);
        ArgumentNullException.ThrowIfNull(executablePathProvider);
        _coordinator = spaceCoordinator
            ?? throw new ArgumentNullException(nameof(spaceCoordinator));
        _creation = new(
            () => new ManagedSpaceCreationService(
                _coordinator.Value,
                rootIdentityProbe),
            LazyThreadSafetyMode.ExecutionAndPublication);
        _launcher = new(
            () => new WindowsManagedSpaceLauncher(
                _coordinator.Value,
                processStarter,
                executablePathProvider,
                ownedValidationChildMarkerSource),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public ValueTask<SpaceCatalogSnapshot> ReadCatalogAsync(
        CancellationToken cancellationToken) =>
        CurrentCoordinator().ReadCatalogAsync(cancellationToken);

    public Task<ManagedSpaceCreationResult> CreateBlankSpaceAsync(
        ManagedSpaceCreationRequest request,
        CancellationToken cancellationToken) =>
        _creation.Value.CreateAsync(request, cancellationToken);

    public Task<ManagedSpaceLaunchRequestResult> RequestOpenAsync(
        SpaceId spaceId,
        CancellationToken cancellationToken) =>
        _launcher.Value.RequestOpenAsync(spaceId, cancellationToken);

    public ValueTask<OfflineSpaceRootCheckResult> CheckOfflineRootAsync(
        SpaceId spaceId,
        string candidateRoot,
        CancellationToken cancellationToken) =>
        CurrentCoordinator().CheckOfflineRootAsync(
            spaceId,
            candidateRoot,
            cancellationToken);

    public ValueTask<ManagedSpaceRenamePreview> PreviewRenameAsync(
        SpaceId currentSpaceId,
        SpaceId targetSpaceId,
        string newDisplayName,
        CancellationToken cancellationToken) =>
        CurrentCoordinator().PreviewRenameAsync(
            currentSpaceId,
            targetSpaceId,
            newDisplayName,
            cancellationToken);

    public Task<ManagedSpaceRenameResult> RenameAsync(
        ManagedSpaceRenameRequest request,
        CancellationToken cancellationToken) =>
        CurrentCoordinator().RenameAsync(
            request,
            cancellationToken).AsTask();

    public ValueTask<ManagedSpaceRenameRecoveryPreview?>
        PreviewRenameRecoveryAsync(
            SpaceId currentSpaceId,
            SpaceId targetSpaceId,
            Guid operationId,
            CancellationToken cancellationToken) =>
        CurrentCoordinator().PreviewRecoveryAsync(
            currentSpaceId,
            targetSpaceId,
            operationId,
            cancellationToken);

    public Task<ManagedSpaceRenameResult> RecoverRenameAsync(
        ManagedSpaceRenameRecoveryRequest request,
        CancellationToken cancellationToken) =>
        CurrentCoordinator().RecoverAsync(
            request,
            cancellationToken).AsTask();

    private JsonRootClaimCoordinator CurrentCoordinator() => _coordinator.Value;
}

public interface IManagedSpaceExecutablePathProvider
{
    string? GetCurrentExecutablePath();
}

public sealed class CurrentProcessManagedSpaceExecutablePathProvider
    : IManagedSpaceExecutablePathProvider
{
    public string? GetCurrentExecutablePath() => Environment.ProcessPath;
}

public sealed class WindowsManagedSpaceLauncher(
    IManagedSpaceOpener opener,
    IProcessStarter processStarter,
    IManagedSpaceExecutablePathProvider executablePathProvider,
    IOwnedValidationChildMarkerSource? ownedValidationChildMarkerSource = null)
    : IManagedSpaceLauncher
{
    public async Task<ManagedSpaceLaunchRequestResult> RequestOpenAsync(
        SpaceId spaceId,
        CancellationToken cancellationToken)
    {
        if (!spaceId.IsAssigned)
        {
            return new(false, "space.open.space_id_invalid");
        }

        SpaceContext resolved;
        try
        {
            resolved = await ManagedSpaceLaunchResolver.ResolveAsync(
                DesktopLaunchOptions.Managed(spaceId),
                opener,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new(false, ErrorCode(exception, "space.open.resolve_failed"));
        }

        if (resolved.SpaceId != spaceId)
        {
            return new(false, "space.open.context_mismatch");
        }

        string? executable = executablePathProvider.GetCurrentExecutablePath();
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return new(false, "space.open.executable_missing");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (ownedValidationChildMarkerSource is null)
        {
            startInfo.ArgumentList.Add(
                DesktopLaunchOptionParser.ManagedSpaceIdArgument);
            startInfo.ArgumentList.Add(spaceId.ToString());
        }
        else
        {
            string marker;
            try
            {
                marker =
                    await ownedValidationChildMarkerSource
                        .CreateManagedChildMarkerAsync(
                            spaceId,
                            cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                return new(
                    false,
                    ErrorCode(
                        exception,
                        "space.open.owned_validation_failed"));
            }
            startInfo.ArgumentList.Add(
                DesktopLaunchOptionParser.OwnedValidationMarkerArgument);
            startInfo.ArgumentList.Add(marker);
        }
        try
        {
            processStarter.Start(startInfo);
            return new(true, null);
        }
        catch (Exception exception)
        {
            return new(false, ErrorCode(exception, "space.open.failed"));
        }
    }

    private static string ErrorCode(Exception exception, string fallback) =>
        exception switch
        {
            ManagedSpaceLaunchPreparationException preparation =>
                preparation.ErrorCode,
            SpaceClaimException claim => claim.Code,
            _ => fallback
        };
}

public sealed class DesktopUserDataProtectionContextAccessor(
    AppDataPaths paths,
    RuntimeDiagnosticOptions runtime,
    SpaceContext? managedSpace) : IUserDataProtectionContextAccessor
{
    private readonly Lazy<UserDataProtectionSourceContext> _context =
        new(
            () => Create(
                paths,
                runtime.ProductIdentity.ProductVersion,
                managedSpace),
            LazyThreadSafetyMode.ExecutionAndPublication);

    public UserDataProtectionSourceContext GetRequiredContext() =>
        _context.Value;

    private static UserDataProtectionSourceContext Create(
        AppDataPaths currentPaths,
        string productVersion,
        SpaceContext? currentManagedSpace)
    {
        string stagingParent =
            RestoreStagingPathPolicy.For(currentPaths.RootDirectory);
        return currentManagedSpace is null
            ? UserDataProtectionSourceContext.ForLegacy(
                currentPaths,
                productVersion,
                stagingParent)
            : UserDataProtectionSourceContext.ForManagedSpace(
                currentManagedSpace,
                productVersion,
                stagingParent);
    }
}

public static class RestoreStagingPathPolicy
{
    public static string For(string sourceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRoot);
        string root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(sourceRoot));
        string? parent = Path.GetDirectoryName(root);
        string leaf = Path.GetFileName(root);
        if (string.IsNullOrWhiteSpace(parent)
            || string.IsNullOrWhiteSpace(leaf))
        {
            return Path.Combine(
                Path.GetTempPath(),
                "TraceFold.RestoreStaging");
        }

        return Path.Combine(parent, leaf + ".RestoreStaging");
    }
}
