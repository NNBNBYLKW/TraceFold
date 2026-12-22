using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Ingest;
using Windows.Storage;
using Windows.System;

namespace TraceFold.Media.Desktop.Services;

public enum PreprocessingHistoryOutputOpenOutcome
{
    HandedOff,
    Unavailable,
    Stale,
    Rejected,
    Failed
}

public sealed record PreprocessingHistoryOutputOpenResult(
    PreprocessingHistoryOutputOpenOutcome Outcome,
    string? FailureCode = null);

public interface IPreprocessingHistoryOutputOpener
{
    Task<PreprocessingHistoryOutputOpenResult> OpenAsync(
        PreprocessingHistoryOutputLocationRequest request,
        Func<bool> isCurrent,
        CancellationToken cancellationToken);
}

/// <summary>
/// Opaque, prepared Windows item passed to the fakeable final launch seam.
/// It carries no authority beyond this single explicit open operation.
/// </summary>
public interface IPreprocessingHistoryOutputShellTarget
{
    string FilePath { get; }

    string DirectoryPath { get; }
}

public interface IPreprocessingHistoryOutputShell
{
    nint GetOwnerWindow();

    Task<IPreprocessingHistoryOutputShellTarget?> ResolveAsync(
        string filePath,
        string directoryPath,
        CancellationToken cancellationToken);

    Task<bool> LaunchAsync(
        IPreprocessingHistoryOutputShellTarget target,
        nint ownerWindow,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves the leased output as a WinRT file and folder only when the file is
/// a direct child of that exact folder. The final call opens the folder with
/// the one selected file and never opens or plays the file itself.
/// </summary>
public sealed class WindowsPreprocessingHistoryOutputShell(
    WindowContext windowContext)
    : IPreprocessingHistoryOutputShell
{
    private readonly WindowContext _windowContext =
        windowContext ?? throw new ArgumentNullException(nameof(windowContext));

    public nint GetOwnerWindow() => _windowContext.GetWindowHandle();

    public async Task<IPreprocessingHistoryOutputShellTarget?> ResolveAsync(
        string filePath,
        string directoryPath,
        CancellationToken cancellationToken)
    {
        string expectedFile = NormalizeLocalPath(filePath);
        string expectedDirectory = NormalizeLocalPath(directoryPath);
        string fileName = Path.GetFileName(expectedFile);
        if (string.IsNullOrWhiteSpace(fileName)
            || !PathEquals(
                Path.GetDirectoryName(expectedFile),
                expectedDirectory))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(
            expectedDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        StorageFile file = await folder.GetFileAsync(fileName);
        cancellationToken.ThrowIfCancellationRequested();
        if (!PathEquals(folder.Path, expectedDirectory)
            || !PathEquals(file.Path, expectedFile))
        {
            return null;
        }

        return new WindowsTarget(
            folder,
            file,
            file.Path,
            folder.Path);
    }

    public async Task<bool> LaunchAsync(
        IPreprocessingHistoryOutputShellTarget target,
        nint ownerWindow,
        CancellationToken cancellationToken)
    {
        if (target is not WindowsTarget windowsTarget
            || ownerWindow == 0)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var options = new FolderLauncherOptions();
        WinRT.Interop.InitializeWithWindow.Initialize(
            options,
            ownerWindow);
        options.ItemsToSelect.Add(windowsTarget.File);
        return await Launcher.LaunchFolderAsync(
            windowsTarget.Folder,
            options);
    }

    private static string NormalizeLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path)
            || path.Contains('\0'))
        {
            throw new ArgumentException(
                "A fully qualified local path is required.",
                nameof(path));
        }

        string normalized = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(normalized);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException(
                "A rooted local path is required.",
                nameof(path));
        }
        return normalized;
    }

    private static bool PathEquals(string? left, string? right) =>
        left is not null
        && right is not null
        && StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right));

    private sealed record WindowsTarget(
        StorageFolder Folder,
        StorageFile File,
        string FilePath,
        string DirectoryPath) : IPreprocessingHistoryOutputShellTarget;
}

/// <summary>
/// Explicit user action only. The clicked row and its output are comparison
/// facts, not path authority: a current-Host read lease resolves the output,
/// a short UI-operation lease covers WinRT file-parent resolution, the read
/// lease revalidates that identity, and the same window is checked again before
/// the single folder-only handoff.
/// </summary>
public sealed class WindowsPreprocessingHistoryOutputOpener(
    IPreprocessingHistoryOutputLocator locator,
    IPreprocessingHistoryOutputShell shell,
    IUiWriteGate uiWrites) : IPreprocessingHistoryOutputOpener
{
    private const string UnavailableCode =
        "processing_history.output_unavailable";
    private const string StaleCode =
        "processing_history.output_stale";
    private const string RejectedCode =
        "processing_history.output_rejected";
    private const string FailedCode =
        "processing_history.output_failed";
    private readonly IPreprocessingHistoryOutputLocator _locator =
        locator ?? throw new ArgumentNullException(nameof(locator));
    private readonly IPreprocessingHistoryOutputShell _shell =
        shell ?? throw new ArgumentNullException(nameof(shell));
    private readonly IUiWriteGate _uiWrites =
        uiWrites ?? throw new ArgumentNullException(nameof(uiWrites));

    public async Task<PreprocessingHistoryOutputOpenResult> OpenAsync(
        PreprocessingHistoryOutputLocationRequest request,
        Func<bool> isCurrent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(isCurrent);
        if (request.JobId == Guid.Empty
            || request.InboxItemId == Guid.Empty
            || request.Output is null)
        {
            return Result(
                PreprocessingHistoryOutputOpenOutcome.Rejected,
                RejectedCode);
        }
        if (!isCurrent())
        {
            return Result(
                PreprocessingHistoryOutputOpenOutcome.Stale,
                StaleCode);
        }
        nint clickedOwnerWindow;
        try
        {
            clickedOwnerWindow = _shell.GetOwnerWindow();
        }
        catch (Exception)
        {
            return Result(
                PreprocessingHistoryOutputOpenOutcome.Rejected,
                RejectedCode);
        }
        if (clickedOwnerWindow == 0)
        {
            return Result(
                PreprocessingHistoryOutputOpenOutcome.Rejected,
                RejectedCode);
        }

        IPreprocessingHistoryOutputLocationLease? location = null;
        try
        {
            location = await _locator.TryAcquireAsync(
                request,
                cancellationToken);
            if (location is null)
            {
                return Result(
                    PreprocessingHistoryOutputOpenOutcome.Unavailable,
                    UnavailableCode);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!isCurrent())
            {
                return Result(
                    PreprocessingHistoryOutputOpenOutcome.Stale,
                    StaleCode);
            }

            IMediaOperationLease? handoff = null;
            try
            {
                handoff = _uiWrites.Begin(cancellationToken);
                CancellationToken handoffToken =
                    handoff.CancellationToken;
                handoffToken.ThrowIfCancellationRequested();
                if (!isCurrent())
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Stale,
                        StaleCode);
                }

                nint ownerWindowBeforeWinRt;
                try
                {
                    ownerWindowBeforeWinRt =
                        _shell.GetOwnerWindow();
                }
                catch (Exception)
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Rejected,
                        RejectedCode);
                }
                if (ownerWindowBeforeWinRt == 0
                    || ownerWindowBeforeWinRt != clickedOwnerWindow)
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Rejected,
                        RejectedCode);
                }

                IPreprocessingHistoryOutputShellTarget? target =
                    await _shell.ResolveAsync(
                        location.FilePath,
                        location.DirectoryPath,
                        handoffToken);
                handoffToken.ThrowIfCancellationRequested();
                if (target is null)
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Unavailable,
                        UnavailableCode);
                }
                if (!PathEquals(
                        target.FilePath,
                        location.FilePath)
                    || !PathEquals(
                        target.DirectoryPath,
                        location.DirectoryPath))
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Rejected,
                        RejectedCode);
                }
                if (!isCurrent())
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Stale,
                        StaleCode);
                }

                bool revalidated = await location.RevalidateAsync(
                    handoffToken);
                handoffToken.ThrowIfCancellationRequested();
                if (!revalidated)
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Stale,
                        StaleCode);
                }

                nint ownerWindowAtHandoff;
                try
                {
                    ownerWindowAtHandoff =
                        _shell.GetOwnerWindow();
                }
                catch (Exception)
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Rejected,
                        RejectedCode);
                }
                if (ownerWindowAtHandoff == 0
                    || ownerWindowAtHandoff != clickedOwnerWindow
                    || !isCurrent())
                {
                    return Result(
                        PreprocessingHistoryOutputOpenOutcome.Rejected,
                        RejectedCode);
                }

                handoffToken.ThrowIfCancellationRequested();
                bool launched = await _shell.LaunchAsync(
                    target,
                    ownerWindowAtHandoff,
                    handoffToken);
                return launched
                    ? Result(
                        PreprocessingHistoryOutputOpenOutcome.HandedOff,
                        null)
                    : Result(
                        PreprocessingHistoryOutputOpenOutcome.Failed,
                        FailedCode);
            }
            catch (MediaOperationRejectedException)
            {
                return Result(
                    PreprocessingHistoryOutputOpenOutcome.Rejected,
                    RejectedCode);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested
                    || handoff?.CancellationToken.IsCancellationRequested
                        == true)
            {
                return Result(
                    PreprocessingHistoryOutputOpenOutcome.Rejected,
                    RejectedCode);
            }
            finally
            {
                if (handoff is not null)
                {
                    await handoff.DisposeAsync();
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return Result(
                PreprocessingHistoryOutputOpenOutcome.Unavailable,
                UnavailableCode);
        }
        catch (Exception)
        {
            return Result(
                PreprocessingHistoryOutputOpenOutcome.Failed,
                FailedCode);
        }
        finally
        {
            if (location is not null)
            {
                await location.DisposeAsync();
            }
        }
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is ArgumentException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException;

    private static bool PathEquals(string? first, string? second) =>
        first is not null
        && second is not null
        && StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(first),
            Path.TrimEndingDirectorySeparator(second));

    private static PreprocessingHistoryOutputOpenResult Result(
        PreprocessingHistoryOutputOpenOutcome outcome,
        string? failureCode) =>
        new(outcome, failureCode);
}
