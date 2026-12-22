using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Dialogs;

public static class SoftwareSourceCleanupDialogCode
{
    public const string Unavailable =
        "software.source_cleanup.dialog_unavailable";
    public const string NotCommitted =
        "software.source_cleanup.dialog_not_committed";
    public const string CleanupPending =
        "software.source_cleanup.dialog_cleanup_pending";
    public const string ReceiptIncomplete =
        "software.source_cleanup.dialog_receipt_incomplete";
    public const string ObservationMissing =
        "software.source_cleanup.dialog_observation_missing";
    public const string ObservationMismatch =
        "software.source_cleanup.dialog_observation_mismatch";
    public const string AlreadyDeclined =
        "software.source_cleanup.dialog_already_declined";
    public const string Ineligible =
        "software.source_cleanup.dialog_ineligible";
    public const string ReadFailed =
        "software.source_cleanup.dialog_read_failed";
    public const string ShowFailed =
        "software.source_cleanup.dialog_show_failed";
}

/// <summary>
/// A validated, data-only snapshot supplied after a confirmed managed folder
/// import. It carries no filesystem, process, root or deletion capability.
/// </summary>
public sealed record SoftwareSourceCleanupTarget(
    SoftwareImportReceipt Receipt,
    SoftwareSourceCleanupObservation Observation);

public enum SoftwareSourceCleanupDialogOutcome
{
    NotPresented,
    Kept,
    Declined,
    Cancelled,
    Pending,
    Unknown
}

/// <summary>
/// Kept means the dialog closed without recording a cleanup decision. It is not
/// evidence that the user was never asked previously.
/// </summary>
public sealed record SoftwareSourceCleanupDialogResult(
    bool Presented,
    SoftwareSourceCleanupDialogOutcome Outcome,
    SoftwareSourceCleanupObservation? Observation,
    bool KeepSubmitted,
    Exception? Failure,
    IReadOnlyList<Exception> FailureHolders,
    IReadOnlyList<SoftwareSourceCleanupAttemptObservation> KeepAttempts,
    string? ErrorCode)
{
    public bool Declined =>
        Outcome == SoftwareSourceCleanupDialogOutcome.Declined;

    public bool Kept =>
        Outcome == SoftwareSourceCleanupDialogOutcome.Kept;
}

public interface ISoftwareSourceCleanupDialogService
{
    bool IsAvailable { get; }

    Task<SoftwareSourceCleanupDialogResult> ShowAfterImportAsync(
        SoftwareImportDialogResult importResult,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves the cleanup decision port and window lazily. Construction and
/// availability checks perform no store, filesystem or filesystem UI operation.
/// </summary>
public sealed class WindowsSoftwareSourceCleanupDialogService(
    IServiceProvider services,
    WindowContext windowContext) : ISoftwareSourceCleanupDialogService
{
    private ISoftwareSourceCleanupService? CleanupService =>
        services.GetService<ISoftwareSourceCleanupService>();

    public bool IsAvailable => CleanupService is not null;

    public async Task<SoftwareSourceCleanupDialogResult> ShowAfterImportAsync(
        SoftwareImportDialogResult importResult,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(importResult);
        if (cancellationToken.IsCancellationRequested)
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.Cancelled,
                null,
                null);
        if (!importResult.Committed)
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.NotPresented,
                SoftwareSourceCleanupDialogCode.NotCommitted,
                null);
        if (importResult.CleanupPending
            || importResult.Failure is not null
            || importResult.RetainedResource is not null)
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.NotPresented,
                SoftwareSourceCleanupDialogCode.CleanupPending,
                null);
        SoftwareImportReceipt? candidateReceipt = importResult.Receipt;
        if (!TryValidateReceipt(
                candidateReceipt,
                out SoftwareImportReceipt? receipt,
                out string receiptCode))
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.NotPresented,
                receiptCode,
                null);

        ISoftwareSourceCleanupService? cleanup = CleanupService;
        if (cleanup is null)
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.NotPresented,
                SoftwareSourceCleanupDialogCode.Unavailable,
                null);

        SoftwareSourceCleanupObservation? observation;
        try
        {
            observation = await cleanup.ReadAsync(
                receipt.ImportOperationId,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.Cancelled,
                null,
                null);
        }
        catch (Exception error)
        {
            return FailureResult(
                error,
                fallbackCode: SoftwareSourceCleanupDialogCode.ReadFailed);
        }

        if (observation is null)
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.NotPresented,
                SoftwareSourceCleanupDialogCode.ObservationMissing,
                null);
        if (!TryCreateTarget(
                receipt,
                observation,
                out SoftwareSourceCleanupTarget? target,
                out string observationCode))
        {
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.NotPresented,
                observationCode,
                observation);
        }

        try
        {
            MainWindow window = windowContext.MainWindow
                ?? throw new InvalidOperationException(
                    "Main window is not available.");
            FrameworkElement content =
                window.Content as FrameworkElement
                ?? throw new InvalidOperationException(
                    "Main window content is not available.");
            XamlRoot root = content.XamlRoot
                ?? throw new InvalidOperationException(
                    "Main window XAML root is not available.");
            IUiStringProvider strings =
                services.GetRequiredService<IUiStringProvider>();
            ILogger<SoftwareSourceCleanupDialogViewModel>? logger =
                services.GetService<
                    ILogger<SoftwareSourceCleanupDialogViewModel>>();
            var viewModel = new SoftwareSourceCleanupDialogViewModel(
                cleanup,
                target,
                strings,
                logger);
            var dialog = new SoftwareSourceCleanupDialog(viewModel)
            {
                XamlRoot = root
            };
            return await dialog.ShowEditorAsync(
                target,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return NotPresented(
                SoftwareSourceCleanupDialogOutcome.Cancelled,
                null,
                observation);
        }
        catch (Exception error)
        {
            return FailureResult(
                error,
                observation,
                SoftwareSourceCleanupDialogCode.ShowFailed);
        }
    }

    private static bool TryValidateReceipt(
        SoftwareImportReceipt? candidate,
        [NotNullWhen(true)] out SoftwareImportReceipt? receipt,
        out string errorCode)
    {
        errorCode = SoftwareSourceCleanupDialogCode.ReceiptIncomplete;
        if (candidate is null
            || candidate.ImportOperationId == Guid.Empty
            || candidate.PackageId == Guid.Empty
            || !IsSha256(candidate.IntentFingerprint)
            || candidate.State != SoftwareImportState.Committed
            || candidate.Published is null
            || candidate.Package is null
            || candidate.Package.PackageId != candidate.PackageId
            || candidate.Package.ImportOperationId
                != candidate.ImportOperationId
            || candidate.Package.PublicationId
                != candidate.Published.Target.PublicationId
            || !string.Equals(
                candidate.Package.RelativePayloadPath,
                candidate.Published.ObservedPayloadRelativePath,
                StringComparison.Ordinal)
            || !string.Equals(
                candidate.Package.PayloadSha256,
                candidate.Published.Target.PayloadSha256,
                StringComparison.Ordinal)
            || candidate.Package.PayloadVersion
                != candidate.Published.Target.PayloadVersion)
        {
            receipt = null;
            return false;
        }
        receipt = candidate;
        return true;
    }

    internal static bool TryCreateTarget(
        SoftwareImportReceipt? receipt,
        SoftwareSourceCleanupObservation? observation,
        [NotNullWhen(true)]
        out SoftwareSourceCleanupTarget? target,
        out string errorCode)
    {
        target = null;
        if (!TryValidateReceipt(
                receipt,
                out SoftwareImportReceipt? validatedReceipt,
                out errorCode))
            return false;
        if (observation is null)
        {
            errorCode =
                SoftwareSourceCleanupDialogCode.ObservationMissing;
            return false;
        }
        if (!TryValidateObservation(
                validatedReceipt,
                observation,
                out errorCode))
        {
            return false;
        }
        if (observation.Eligibility
            == SoftwareSourceCleanupEligibility.AlreadyDeclined)
        {
            errorCode =
                SoftwareSourceCleanupDialogCode.AlreadyDeclined;
            return false;
        }
        if (observation.Eligibility
            != SoftwareSourceCleanupEligibility.Eligible)
        {
            errorCode = observation.IneligibilityCode
                ?? SoftwareSourceCleanupDialogCode.Ineligible;
            return false;
        }
        if (observation.State
                != SoftwareSourceCleanupState.Kept
            || observation.CommitKnowledge
                != SoftwareImportCommitKnowledge.Confirmed
            || observation.Intent.Source.SourceKind
                != SoftwarePackageSourceKind.Directory)
        {
            errorCode = observation.IneligibilityCode
                ?? SoftwareSourceCleanupDialogCode.Ineligible;
            return false;
        }
        target = new(validatedReceipt, observation);
        errorCode = string.Empty;
        return true;
    }

    private static bool TryValidateObservation(
        SoftwareImportReceipt receipt,
        SoftwareSourceCleanupObservation observation,
        out string errorCode)
    {
        errorCode =
            SoftwareSourceCleanupDialogCode.ObservationMismatch;
        if (observation.ImportOperationId
                != receipt.ImportOperationId
            || observation.PackageId != receipt.PackageId
            || observation.Intent.ImportOperationId
                != receipt.ImportOperationId
            || observation.Intent.ProposedPackageId
                != receipt.PackageId
            || !string.Equals(
                observation.Intent.Fingerprint,
                receipt.IntentFingerprint,
                StringComparison.Ordinal)
            || observation.Published != receipt.Published
            || observation.Published is null)
        {
            return false;
        }
        return true;
    }

    private static SoftwareSourceCleanupDialogResult NotPresented(
        SoftwareSourceCleanupDialogOutcome outcome,
        string? errorCode,
        SoftwareSourceCleanupObservation? observation) =>
        new(
            Presented: false,
            Outcome: outcome,
            Observation: observation,
            KeepSubmitted: false,
            Failure: null,
            FailureHolders: Array.Empty<Exception>(),
            KeepAttempts: Array.Empty<
                SoftwareSourceCleanupAttemptObservation>(),
            ErrorCode: errorCode);

    private static SoftwareSourceCleanupDialogResult FailureResult(
        Exception error,
        SoftwareSourceCleanupObservation? observation = null,
        string fallbackCode = SoftwareSourceCleanupDialogCode.ReadFailed)
    {
        Exception[] failures = FailureGraph(error);
        return new(
            Presented: false,
            Outcome: SoftwareSourceCleanupDialogOutcome.Unknown,
            Observation: observation,
            KeepSubmitted: false,
            Failure: error,
            FailureHolders: Array.AsReadOnly(failures),
            KeepAttempts:
                Array.Empty<
                    SoftwareSourceCleanupAttemptObservation>(),
            ErrorCode: error is SoftwareImportException typed
                ? typed.Code
                : fallbackCode);
    }

    internal static Exception[] FailureGraph(Exception error)
    {
        var failures = new List<Exception>();
        void Add(Exception item)
        {
            if (failures.Any(existing =>
                    ReferenceEquals(existing, item)))
            {
                return;
            }
            failures.Add(item);
            if (item is SoftwareImportException typed)
            {
                foreach (Exception cleanup in typed.CleanupFailures)
                    Add(cleanup);
            }
        }
        Add(error);
        return failures.ToArray();
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
