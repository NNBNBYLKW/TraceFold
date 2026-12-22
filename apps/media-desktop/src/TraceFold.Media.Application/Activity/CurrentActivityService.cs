using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Domain.Processing;

namespace TraceFold.Media.Application.Activity;

/// <summary>Inert, stateless read composition for one immutable Host service graph.</summary>
public sealed class CurrentActivityService : ICurrentActivityService
{
    private readonly IInboxQueryService _inbox;
    private readonly IBackgroundWorkSummaryStore _summary;
    private readonly int _detailLimit;

    public CurrentActivityService(IInboxQueryService inbox, IBackgroundWorkSummaryStore summary,
        CurrentActivityLimits? limits = null)
    {
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _summary = summary ?? throw new ArgumentNullException(nameof(summary));
        _detailLimit = (limits ?? new CurrentActivityLimits()).InboxDetails;
    }

    public async Task<CurrentActivitySnapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var issues = new List<CurrentActivityIssue>();
        var rows = new List<CurrentActivityRow>();
        BackgroundWorkSummary? summary = null;
        CurrentActivityReadStatus summaryStatus = CurrentActivityReadStatus.Failed;
        CurrentActivityReadStatus inboxStatus = CurrentActivityReadStatus.Failed;
        bool? hasMore = null;
        // These reads are intentionally sequential: existing services do not
        // promise concurrent access or a cross-query transactional snapshot.
        try
        {
            summary = await _summary.LoadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(summary);
            summaryStatus = CurrentActivityReadStatus.Succeeded;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            summary = null;
            issues.Add(new(CurrentActivityIssueCode.SummaryFailed));
        }

        IReadOnlyList<InboxCardDto>? cards = null;
        try
        {
            IReadOnlyList<InboxCardDto> found = await _inbox.SearchAsync(new(null, null), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            cards = OrderCards(found, cancellationToken);
            hasMore = cards.Count > _detailLimit;
            inboxStatus = CurrentActivityReadStatus.Succeeded;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            issues.Add(new(CurrentActivityIssueCode.InboxFailed));
        }

        if (cards is not null)
        {
            for (int index = 0; index < Math.Min(cards.Count, _detailLimit); index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                InboxCardDto observed = cards[index];
                try
                {
                    InboxDetailsDto? details = await _inbox.GetDetailsAsync(observed.Id, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (details is null)
                    {
                        AddUnknown(rows, issues, observed, CurrentActivityIssueCode.ItemUnavailable);
                    }
                    else if (details.Card.Id != observed.Id || details.Card.MetadataVersion < 0)
                    {
                        AddUnknown(rows, issues, observed, CurrentActivityIssueCode.InvalidDetails);
                    }
                    else
                    {
                        ObserveDetails(details, rows, issues);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AddUnknown(rows, issues, observed, CurrentActivityIssueCode.DetailsFailed);
                }
            }
        }

        RejectConflictingKeys(rows, issues);
        cancellationToken.ThrowIfCancellationRequested();
        CurrentActivityRow[] ordered = rows.OrderBy(row => Priority(row.State))
            .ThenBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.DisplayName, StringComparer.Ordinal)
            .ThenBy(row => row.InboxId).ThenBy(row => row.Key?.Kind).ThenBy(row => row.Key?.Id).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        CurrentActivityStatus status = inboxStatus == CurrentActivityReadStatus.Failed
            && summaryStatus == CurrentActivityReadStatus.Failed ? CurrentActivityStatus.Failed
            : issues.Count == 0 ? CurrentActivityStatus.Succeeded : CurrentActivityStatus.PartiallyFailed;
        return new(status, Array.AsReadOnly(ordered), summary, inboxStatus, summaryStatus, hasMore, issues.AsReadOnly());
    }

    private static IReadOnlyList<InboxCardDto> OrderCards(IReadOnlyList<InboxCardDto> found, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(found);
        var ids = new HashSet<Guid>();
        var cards = new List<InboxCardDto>();
        int count = found.Count;
        if (count < 0) throw new InvalidOperationException(CurrentActivityIssueCode.InvalidInboxIdentity);
        for (int index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            InboxCardDto card = found[index];
            if (card is null || card.Id == Guid.Empty || card.MetadataVersion < 0 || !ids.Add(card.Id))
                throw new InvalidOperationException(CurrentActivityIssueCode.InvalidInboxIdentity);
            cards.Add(card);
        }
        // Spend the detail budget on actual current-job/card-state evidence
        // before ordinary drafts, even when those drafts sort first by name.
        return cards.OrderBy(card => HasActivityEvidence(card) ? 0 : 1)
            .ThenBy(card => Name(card), StringComparer.OrdinalIgnoreCase)
            .ThenBy(card => Name(card), StringComparer.Ordinal).ThenBy(card => card.Id).ToArray();
    }

    private static bool HasActivityEvidence(InboxCardDto card) => card.State is
        InboxItemState.ProcessingQueued or InboxItemState.Processing or InboxItemState.ProcessingInterrupted
        or InboxItemState.RecoveryBlocked or InboxItemState.CleanupPending or InboxItemState.Ingesting or InboxItemState.Failed
        || card.Processing?.Status is ProcessingJobStatus.Queued or ProcessingJobStatus.Running
            or ProcessingJobStatus.Interrupted or ProcessingJobStatus.Failed;

    private static void ObserveDetails(InboxDetailsDto details, List<CurrentActivityRow> rows,
        List<CurrentActivityIssue> issues)
    {
        InboxCardDto card = details.Card;
        ProcessingSummaryDto? processing = details.Processing ?? card.Processing;
        RecoverySummaryDto? recovery = details.Recovery;
        CurrentActivityState? processingState = processing?.Status switch
        {
            ProcessingJobStatus.Queued => CurrentActivityState.Queued,
            ProcessingJobStatus.Running => CurrentActivityState.Running,
            ProcessingJobStatus.Interrupted => CurrentActivityState.Interrupted,
            ProcessingJobStatus.Failed => CurrentActivityState.Failed,
            null or ProcessingJobStatus.Succeeded or ProcessingJobStatus.Cancelled => null,
            _ => CurrentActivityState.Unknown
        };
        CurrentActivityState? recoveryState = recovery?.Stage switch
        {
            IngestOperationStage.RecoveryBlocked => CurrentActivityState.RecoveryBlocked,
            IngestOperationStage.CleanupPending => CurrentActivityState.CleanupPending,
            null or IngestOperationStage.Created or IngestOperationStage.Staged or IngestOperationStage.FileCommitted
                or IngestOperationStage.DatabaseCommitted or IngestOperationStage.Completed or IngestOperationStage.Failed => null,
            _ => CurrentActivityState.Unknown
        };
        if (processing is not null && processingState is not null)
        {
            string? observation = processing.JobId == Guid.Empty ? CurrentActivityIssueCode.MissingTaskIdentity
                : processingState == CurrentActivityState.Unknown ? CurrentActivityIssueCode.InvalidDetails
                : processing.ProgressPercent is < 0 or > 100 ? CurrentActivityIssueCode.InvalidProgress : null;
            if (observation is not null) issues.Add(new(observation, card.Id));
            rows.Add(new(processing.JobId == Guid.Empty ? null : new(CurrentActivityKind.Processing, processing.JobId),
                card.Id, card.MetadataVersion, Name(card), card.State,
                processing.JobId == Guid.Empty ? CurrentActivityState.Unknown : processingState.Value,
                processing.JobId != Guid.Empty && processing.ProgressPercent is >= 0 and <= 100
                    ? processing.ProgressPercent : null,
                processing.ErrorCode, Processing: processing, ObservationCode: observation));
        }
        if (recovery is not null && recoveryState is not null)
        {
            string? observation = recovery.OperationId == Guid.Empty ? CurrentActivityIssueCode.MissingTaskIdentity
                : recoveryState == CurrentActivityState.Unknown ? CurrentActivityIssueCode.InvalidDetails : null;
            if (observation is not null) issues.Add(new(observation, card.Id));
            rows.Add(new(recovery.OperationId == Guid.Empty ? null : new(CurrentActivityKind.IngestRecovery, recovery.OperationId),
                card.Id, card.MetadataVersion, Name(card), card.State,
                recovery.OperationId == Guid.Empty ? CurrentActivityState.Unknown : recoveryState.Value,
                null, recovery.ErrorCode, Recovery: recovery, ObservationCode: observation));
        }
        // ToRecovery currently projects only RecoveryBlocked/CleanupPending.
        // Ingesting can therefore lack a projected operation identity even
        // while a real ingest exists. This is read uncertainty, not absence.
        bool identityUnconfirmed = card.State switch
        {
            InboxItemState.ProcessingQueued or InboxItemState.Processing or InboxItemState.ProcessingInterrupted => processingState is null,
            InboxItemState.RecoveryBlocked or InboxItemState.CleanupPending or InboxItemState.Ingesting => recoveryState is null,
            InboxItemState.Failed => processingState is null && recoveryState is null,
            _ => false
        };
        if (identityUnconfirmed)
            AddUnknown(rows, issues, card, CurrentActivityIssueCode.MissingTaskIdentity, details.ErrorCode);
    }

    private static void AddUnknown(List<CurrentActivityRow> rows, List<CurrentActivityIssue> issues,
        InboxCardDto card, string code, string? error = null)
    {
        issues.Add(new(code, card.Id));
        rows.Add(new(null, card.Id, card.MetadataVersion, Name(card), card.State,
            CurrentActivityState.Unknown, null, error, ObservationCode: code));
    }

    private static void RejectConflictingKeys(List<CurrentActivityRow> rows, List<CurrentActivityIssue> issues)
    {
        var seen = new HashSet<CurrentActivityKey>();
        var conflicts = new HashSet<CurrentActivityKey>();
        foreach (CurrentActivityRow row in rows)
            if (row.Key is not null && !seen.Add(row.Key)) conflicts.Add(row.Key);
        for (int index = 0; index < rows.Count; index++)
        {
            CurrentActivityRow row = rows[index];
            if (row.Key is null || !conflicts.Contains(row.Key)) continue;
            issues.Add(new(CurrentActivityIssueCode.ConflictingTaskIdentity, row.InboxId));
            rows[index] = row with { Key = null, State = CurrentActivityState.Unknown, ProgressPercent = null,
                ObservationCode = CurrentActivityIssueCode.ConflictingTaskIdentity };
        }
    }

    private static int Priority(CurrentActivityState state) => state switch
    {
        CurrentActivityState.RecoveryBlocked => 0, CurrentActivityState.CleanupPending => 1,
        CurrentActivityState.Failed => 2, CurrentActivityState.Interrupted => 3,
        CurrentActivityState.Running => 4, CurrentActivityState.Queued => 5, _ => 6
    };

    private static string Name(InboxCardDto card) =>
        string.IsNullOrWhiteSpace(card.DisplayName) ? card.ActualFilename : card.DisplayName;
}
