using System.Globalization;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Processing;

namespace TraceFold.Media.Desktop.Localization;

public sealed record InboxProcessingTextFacts(
    ProcessingJobStatus Status,
    string? StepKey,
    int ProgressPercent);

public sealed record InboxStateTextProjection(
    string StatusText,
    string ProgressText,
    string ProcessingStatusText,
    string ProcessingStepText);

/// <summary>
/// Projects stable inbox and processing facts into user-facing text. Human-readable
/// backend status and step strings are deliberately not inputs; unknown enum values and
/// step keys resolve to explicit localized fallbacks.
/// </summary>
public static class InboxStateTextPresenter
{
    public static InboxStateTextProjection Project(
        InboxItemState state,
        InboxProcessingTextFacts? processing,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(strings);

        string statusText = StatusText(state, strings);
        string processingStepText = processing is null
            ? string.Empty
            : StepText(processing.Status, processing.StepKey, strings);
        string progressText = processing switch
        {
            null => string.Empty,
            { Status: ProcessingJobStatus.Queued } =>
                strings.Get(UiTextKey.InboxStatusQueued),
            _ => string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.InboxProcessingProgressFormat),
                processingStepText,
                processing.ProgressPercent)
        };

        return new InboxStateTextProjection(
            statusText,
            progressText,
            ProcessingStatusText(state, processing is not null, strings),
            processingStepText);
    }

    private static string StatusText(
        InboxItemState state,
        IUiStringProvider strings) =>
        state switch
        {
            InboxItemState.WaitingForStability =>
                strings.Get(UiTextKey.InboxStatusWaitingForStability),
            InboxItemState.Analyzing =>
                strings.Get(UiTextKey.InboxStatusAnalyzing),
            InboxItemState.ReadyToTag =>
                strings.Get(UiTextKey.InboxStatusReadyToIngest),
            InboxItemState.RequiresProcessing =>
                strings.Get(UiTextKey.InboxStatusRequiresProcessing),
            InboxItemState.Ingesting =>
                strings.Get(UiTextKey.InboxStatusIngesting),
            InboxItemState.ConflictBlocked =>
                strings.Get(UiTextKey.InboxStatusConflictBlocked),
            InboxItemState.CleanupPending =>
                strings.Get(UiTextKey.InboxStatusCleanupPending),
            InboxItemState.Completed =>
                strings.Get(UiTextKey.InboxStatusCompleted),
            InboxItemState.Failed =>
                strings.Get(UiTextKey.InboxStatusFailed),
            InboxItemState.SourceMissing =>
                strings.Get(UiTextKey.InboxStatusSourceMissing),
            InboxItemState.ProcessingQueued =>
                strings.Get(UiTextKey.InboxStatusQueued),
            InboxItemState.Processing =>
                strings.Get(UiTextKey.InboxStatusProcessing),
            InboxItemState.ProcessingInterrupted =>
                strings.Get(UiTextKey.InboxStatusInterrupted),
            InboxItemState.RecoveryBlocked =>
                strings.Get(UiTextKey.InboxStatusRecoveryBlocked),
            _ => strings.Get(UiTextKey.InboxStatusUnknown)
        };

    private static string ProcessingStatusText(
        InboxItemState state,
        bool hasProcessing,
        IUiStringProvider strings) =>
        state switch
        {
            InboxItemState.ProcessingQueued =>
                strings.Get(UiTextKey.InboxStatusQueued),
            InboxItemState.Processing =>
                strings.Get(UiTextKey.InboxStatusProcessing),
            InboxItemState.ProcessingInterrupted =>
                strings.Get(UiTextKey.InboxStatusInterrupted),
            InboxItemState.Failed when hasProcessing =>
                strings.Get(UiTextKey.InboxStatusFailed),
            InboxItemState.RequiresProcessing =>
                strings.Get(UiTextKey.InboxInspectorWaitingToStart),
            _ => string.Empty
        };

    private static string StepText(
        ProcessingJobStatus status,
        string? stepKey,
        IUiStringProvider strings) =>
        stepKey switch
        {
            "check_sources" =>
                strings.Get(UiTextKey.InboxProcessingStepCheckSources),
            "merge" =>
                strings.Get(UiTextKey.InboxProcessingStepMerge),
            "verify_output" =>
                strings.Get(UiTextKey.InboxProcessingStepVerifyOutput),
            null or "" when status == ProcessingJobStatus.Queued =>
                strings.Get(UiTextKey.InboxProcessingStepWaitingToStart),
            null or "" when status == ProcessingJobStatus.Running =>
                strings.Get(UiTextKey.InboxProcessingStepProcessing),
            _ => strings.Get(UiTextKey.InboxProcessingStepUnavailable)
        };
}
