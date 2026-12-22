using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Domain.Inbox;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class InboxViewModel
{
    private sealed record PendingClear(
        InboxMissingReview Review,
        int Row,
        long SelectionRevision,
        DesktopSpaceIdentityPresentation SpaceIdentity);

    private PendingClear? _pendingClear;

    public string MissingReviewSpaceHeading =>
        _strings.Get(UiTextKey.InboxMissingReviewSpaceHeading);

    public string MissingReviewSpaceNameLabel =>
        _strings.Get(UiTextKey.InboxMissingReviewSpaceNameLabel);

    public string MissingReviewSpaceIdLabel =>
        _strings.Get(UiTextKey.InboxMissingReviewSpaceIdLabel);

    public string MissingReviewSpaceHelp =>
        _strings.Get(UiTextKey.InboxMissingReviewSpaceHelp);

    [ObservableProperty]
    public partial string MissingReviewSpaceName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MissingReviewSpaceId { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MissingReviewSpaceAccessibleName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MissingReviewSpaceIdAccessibleName { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MissingReviewVisibility))]
    public partial string MissingReviewText { get; private set; } = string.Empty;

    public Visibility MissingReviewVisibility =>
        _pendingClear is null ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InboxItemStatusVisibility))]
    public partial string InboxItemStatus { get; private set; } = string.Empty;

    public Visibility InboxItemStatusVisibility =>
        InboxItemStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    private bool CanReviewMissing => CanActOnSingle
        && Inspector.State == InboxItemState.SourceMissing
        && Inspector.AllowedActions.HasFlag(InboxAction.ClearMissing);

    private bool CanConfirmClearMissing() => _pendingClear is not null && CanReviewMissing;

    private bool CanCancelClearMissing() => _pendingClear is not null;

    private bool MatchesCurrentMissing(InboxMissingReview review, int row) =>
        SelectedItem is { } item && item.Card.State == InboxItemState.SourceMissing
        && row >= 0 && row < Items.Count && ReferenceEquals(Items[row], item)
        && Inspector.MissingReview == review && review.InboxItemId == item.Id
        && review.ActualFilename == item.ActualFilename
        && review.ActualFilename == Inspector.ActualFilename
        && review.MetadataVersion == item.MetadataVersion
        && review.MetadataVersion == Inspector.Metadata.CurrentVersion;

    private void DismissMissingReview()
    {
        if (_pendingClear is null)
            return;
        _pendingClear = null;
        MissingReviewSpaceName = string.Empty;
        MissingReviewSpaceId = string.Empty;
        MissingReviewSpaceAccessibleName = string.Empty;
        MissingReviewSpaceIdAccessibleName = string.Empty;
        MissingReviewText = string.Empty;
        NotifyMissingCommands();
    }

    private void NotifyMissingCommands()
    {
        ClearMissingCommand.NotifyCanExecuteChanged();
        ConfirmClearMissingCommand.NotifyCanExecuteChanged();
        CancelClearMissingCommand.NotifyCanExecuteChanged();
    }

    private void ResetInboxItemStatus()
    {
        DismissMissingReview();
        InboxItemStatus = string.Empty;
    }

    private Task BeginMissingReviewAsync(CancellationToken cancellationToken)
    {
        if (!CanClearMissing() || cancellationToken.IsCancellationRequested || SelectedItem is not { } item)
            return Task.CompletedTask;

        int row = Items.IndexOf(item);
        if (Inspector.Metadata.HasPendingChanges)
        {
            InboxItemStatus = _strings.Get(UiTextKey.InboxMissingSaving);
        }
        else if (Inspector.MissingReview is not { } review || !MatchesCurrentMissing(review, row))
        {
            NeedsInboxListRetry = true;
            InboxItemStatus = _strings.Get(UiTextKey.InboxMissingChanged);
        }
        else
        {
            InboxItemStatus = string.Empty;
            _pendingClear = new PendingClear(
                review,
                row,
                Selection.Revision,
                _spaceIdentity);
            MissingReviewSpaceName = _pendingClear.SpaceIdentity.DisplayName;
            MissingReviewSpaceId = _pendingClear.SpaceIdentity.FullSpaceId;
            MissingReviewSpaceAccessibleName =
                _pendingClear.SpaceIdentity.AccessibleName;
            MissingReviewSpaceIdAccessibleName =
                _pendingClear.SpaceIdentity.IdAccessibleName;
            MissingReviewText = string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.InboxMissingReviewFormat), review.ActualFilename, row + 1);
            NotifyMissingCommands();
        }
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanCancelClearMissing))]
    private void CancelClearMissing()
    {
        if (_pendingClear is null)
            return;
        DismissMissingReview();
        InboxItemStatus = _strings.Get(UiTextKey.InboxMissingCancelled);
    }

    [RelayCommand(CanExecute = nameof(CanConfirmClearMissing))]
    private async Task ConfirmClearMissingAsync(CancellationToken cancellationToken)
    {
        if (_pendingClear is not { } pending || !CanConfirmClearMissing())
            return;

        DismissMissingReview();
        if (cancellationToken.IsCancellationRequested)
            return;
        if (Inspector.Metadata.HasPendingChanges)
        {
            InboxItemStatus = _strings.Get(UiTextKey.InboxMissingSaving);
            return;
        }
        if (Selection.Revision != pending.SelectionRevision
            || !MatchesCurrentMissing(pending.Review, pending.Row))
        {
            NeedsInboxListRetry = true;
            InboxItemStatus = _strings.Get(UiTextKey.InboxMissingChanged);
            return;
        }

        long session = Volatile.Read(ref _pageSessionGeneration);
        long intent = _selectionIntent;
        bool Current() => IsPageSessionCurrent(session) && intent == _selectionIntent;
        IsBusy = true;
        InboxItemStatus = _strings.Get(UiTextKey.InboxMissingClearing);
        try
        {
            InboxMissingClearOutcome outcome;
            bool submitted = false;
            try
            {
                await using IMediaOperationLease? write = _uiWrites?.Begin(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                submitted = true;
                outcome = await _query.ClearReviewedMissingAsync(pending.Review, cancellationToken);
            }
            catch (Exception)
            {
                if (Current())
                {
                    NeedsInboxListRetry = submitted;
                    InboxItemStatus = _strings.Get(submitted
                        ? UiTextKey.InboxMissingUnknown
                        : UiTextKey.InboxMissingUnavailable);
                }
                return;
            }

            if (!Current())
                return;

            InboxItemStatus = _strings.Get(outcome switch
            {
                InboxMissingClearOutcome.Cleared => UiTextKey.InboxMissingCleared,
                InboxMissingClearOutcome.AlreadyAbsent => UiTextKey.InboxMissingAlreadyAbsent,
                InboxMissingClearOutcome.HistoryRetained => UiTextKey.InboxMissingHistory,
                InboxMissingClearOutcome.Changed => UiTextKey.InboxMissingChanged,
                InboxMissingClearOutcome.Unavailable => UiTextKey.InboxMissingUnavailable,
                _ => UiTextKey.InboxMissingUnknown
            });
            // Keep the receipt even if rereading fails. A retry is a read, never a second delete.
            NeedsInboxListRetry = true;
            if (cancellationToken.IsCancellationRequested)
                return;
            try
            {
                await ReloadCardsAsync(cancellationToken, forceSelectedDetails: true);
            }
            catch (Exception)
            {
                if (Current())
                    NeedsInboxListRetry = true;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
