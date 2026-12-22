using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class InboxInspectorViewModel(
    MetadataEditorViewModel metadata,
    IUiStringProvider strings) : ObservableObject
{
    [ObservableProperty]
    public partial Guid? InboxItemId { get; private set; }

    [ObservableProperty]
    public partial string ActualFilename { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    public partial InboxItemState? State { get; private set; }

    [ObservableProperty]
    public partial PreviewDescriptor? Preview { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditMetadata))]
    public partial InboxAction AllowedActions { get; private set; }

    public bool CanEditMetadata => AllowedActions.HasFlag(InboxAction.EditMetadata);

    internal InboxMissingReview? MissingReview { get; private set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorCode { get; private set; }

    [ObservableProperty]
    public partial string? RequiredCapability { get; private set; }

    [ObservableProperty]
    public partial string ProcessorName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProcessingStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProcessingStepText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double ProcessingProgressPercent { get; private set; }

    [ObservableProperty]
    public partial Visibility ProcessingVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility StartProcessingVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility CancelProcessingVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility StopProcessingVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility RetryProcessingVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility ResolveConflictVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial string RecoveryStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial Visibility RecoveryVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility RecheckRecoveryVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility RetryCleanupVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility OpenRecoveryLocationVisibility { get; private set; } =
        Visibility.Collapsed;

    public MetadataEditorViewModel Metadata { get; } = metadata;

    public string StateLabel =>
        State is InboxItemState state
            ? InboxStateTextPresenter.Project(state, null, strings).StatusText
            : string.Empty;

    public async Task LoadAsync(
        InboxDetailsDto details,
        CancellationToken cancellationToken,
        bool forceMetadataReload = false,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        var owner = new MetadataOwner(MetadataOwnerKind.InboxItem, details.Card.Id);
        if (forceMetadataReload && Metadata.Owner == owner)
        {
            await Metadata.ReloadAsync(owner, cancellationToken, isCurrent);
        }
        else
        {
            await Metadata.LoadAsync(owner, cancellationToken, isCurrent);
        }
        if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false
            || Metadata.Owner != owner)
            return;

        InboxItemId = details.Card.Id;
        ActualFilename = details.Card.ActualFilename;
        State = details.Card.State;
        Preview = details.Preview;
        AllowedActions = details.AllowedActions;
        MissingReview = details.MissingReview;
        ErrorCode = details.ErrorCode;
        RequiredCapability = details.RequiredCapability;
        StatusMessage = StateMessage(details.Card.State, strings);
        ApplyProcessing(details);
        ApplyRecovery(details);
    }

    public void Reset()
    {
        InboxItemId = null;
        ActualFilename = string.Empty;
        State = null;
        Preview = null;
        AllowedActions = InboxAction.None;
        MissingReview = null;
        StatusMessage = string.Empty;
        ErrorCode = null;
        RequiredCapability = null;
        ProcessorName = string.Empty;
        ProcessingStatusText = string.Empty;
        ProcessingStepText = string.Empty;
        ProcessingProgressPercent = 0;
        ProcessingVisibility = Visibility.Collapsed;
        StartProcessingVisibility = Visibility.Collapsed;
        CancelProcessingVisibility = Visibility.Collapsed;
        StopProcessingVisibility = Visibility.Collapsed;
        RetryProcessingVisibility = Visibility.Collapsed;
        ResolveConflictVisibility = Visibility.Collapsed;
        RecoveryStatusText = string.Empty;
        RecoveryVisibility = Visibility.Collapsed;
        RecheckRecoveryVisibility = Visibility.Collapsed;
        RetryCleanupVisibility = Visibility.Collapsed;
        OpenRecoveryLocationVisibility = Visibility.Collapsed;
    }

    private void ApplyProcessing(InboxDetailsDto details)
    {
        ProcessingSummaryDto? processing = details.Processing;
        InboxStateTextProjection text = InboxStateTextPresenter.Project(
            details.Card.State,
            processing is null
                ? null
                : new InboxProcessingTextFacts(
                    processing.Status,
                    processing.StepKey,
                    processing.ProgressPercent),
            strings);
        ProcessorName = processing?.ProcessorDisplayName ?? string.Empty;
        ProcessingStatusText = text.ProcessingStatusText;
        ProcessingStepText = text.ProcessingStepText;
        ProcessingProgressPercent = processing?.ProgressPercent ?? 0;
        ProcessingVisibility = details.Card.State is
            InboxItemState.RequiresProcessing or
            InboxItemState.ProcessingQueued or
            InboxItemState.Processing or
            InboxItemState.ProcessingInterrupted
            || (details.Card.State == InboxItemState.Failed
                && processing is not null)
                ? Visibility.Visible
                : Visibility.Collapsed;
        StartProcessingVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.StartProcessing);
        CancelProcessingVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.CancelProcessing);
        StopProcessingVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.StopProcessing);
        RetryProcessingVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.RetryProcessing);
        ResolveConflictVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.ResolveConflict);
    }

    private static Visibility ActionVisibility(
        InboxAction allowedActions,
        InboxAction action) =>
        allowedActions.HasFlag(action)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void ApplyRecovery(InboxDetailsDto details)
    {
        RecoverySummaryDto? recovery = details.Recovery;
        RecoveryStatusText = recovery?.Stage switch
        {
            TraceFold.Media.Domain.Ingest.IngestOperationStage.RecoveryBlocked =>
                strings.Get(UiTextKey.InboxInspectorRecoveryBlocked),
            TraceFold.Media.Domain.Ingest.IngestOperationStage.CleanupPending
                when recovery.NextCleanupAttemptAtUtc is not null =>
                strings.Get(UiTextKey.InboxInspectorCleanupScheduled),
            TraceFold.Media.Domain.Ingest.IngestOperationStage.CleanupPending =>
                strings.Get(UiTextKey.InboxInspectorCleanupManual),
            _ => string.Empty
        };
        RecoveryVisibility = recovery is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        RecheckRecoveryVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.RecheckRecovery);
        RetryCleanupVisibility = ActionVisibility(
            details.AllowedActions,
            InboxAction.RetryCleanup);
        OpenRecoveryLocationVisibility = recovery is not null
            && details.AllowedActions.HasFlag(InboxAction.OpenFolder)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private static string StateMessage(
        InboxItemState state,
        IUiStringProvider strings) =>
        state switch
        {
            InboxItemState.RequiresProcessing =>
                strings.Get(UiTextKey.InboxInspectorStateRequiresProcessing),
            InboxItemState.ProcessingQueued =>
                strings.Get(UiTextKey.InboxInspectorStateQueued),
            InboxItemState.Processing =>
                strings.Get(UiTextKey.InboxInspectorStateProcessing),
            InboxItemState.ProcessingInterrupted =>
                strings.Get(UiTextKey.InboxInspectorStateInterrupted),
            InboxItemState.ConflictBlocked =>
                strings.Get(UiTextKey.InboxInspectorStateConflict),
            InboxItemState.SourceMissing =>
                strings.Get(UiTextKey.InboxInspectorStateSourceMissing),
            InboxItemState.Failed =>
                strings.Get(UiTextKey.InboxInspectorStateFailed),
            InboxItemState.CleanupPending =>
                strings.Get(UiTextKey.InboxInspectorStateCleanupPending),
            InboxItemState.RecoveryBlocked =>
                strings.Get(UiTextKey.InboxInspectorStateRecoveryBlocked),
            _ => string.Empty
        };
}
