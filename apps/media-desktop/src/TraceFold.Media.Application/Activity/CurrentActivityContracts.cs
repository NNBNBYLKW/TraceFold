using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Domain.Inbox;

namespace TraceFold.Media.Application.Activity;

public enum CurrentActivityKind { Processing, IngestRecovery }
public enum CurrentActivityState { Queued, Running, Interrupted, Failed, RecoveryBlocked, CleanupPending, Unknown }
public enum CurrentActivityStatus { Succeeded, PartiallyFailed, Failed }
public enum CurrentActivityReadStatus { Succeeded, Failed }

/// <summary>Only a returned Processing JobId or ingest OperationId; never an InboxId or command grant.</summary>
public sealed record CurrentActivityKey(CurrentActivityKind Kind, Guid Id);

/// <summary>
/// Latest visible Inbox evidence, not task history. A null Key means the task
/// identity was not confirmed by this query; it does not prove a task is absent
/// from the database. InboxId identifies the observed Inbox item only.
/// MetadataVersion is the returned Inbox metadata version, not a job CAS token.
/// </summary>
public sealed record CurrentActivityRow(CurrentActivityKey? Key, Guid InboxId, long MetadataVersion,
    string DisplayName, InboxItemState InboxState, CurrentActivityState State, int? ProgressPercent,
    string? ErrorCode, ProcessingSummaryDto? Processing = null, RecoverySummaryDto? Recovery = null,
    string? ObservationCode = null);

public static class CurrentActivityIssueCode
{
    public const string InboxFailed = "activity.inbox_failed";
    public const string SummaryFailed = "activity.summary_failed";
    public const string DetailsFailed = "activity.details_failed";
    public const string ItemUnavailable = "activity.item_unavailable";
    public const string InvalidInboxIdentity = "activity.invalid_inbox_identity";
    public const string InvalidDetails = "activity.invalid_details";
    /// <summary>
    /// This read projection did not confirm a task identity, not a DB absence
    /// assertion. Ingesting has no active operation ID in the current Inbox query.
    /// </summary>
    public const string MissingTaskIdentity = "activity.missing_task_identity";
    public const string ConflictingTaskIdentity = "activity.conflicting_task_identity";
    public const string InvalidProgress = "activity.invalid_progress";
}

public sealed record CurrentActivityIssue(string Code, Guid? InboxId = null);

/// <summary>
/// Summary covers the existing store's wider background population; Rows cover
/// latest tasks discoverable through visible Inbox cards/details. They are not
/// atomic or equal scopes. Empty Rows never proves all background work is idle.
/// Failed reads retain unknown values rather than successful zero counts.
/// Current Inbox recovery projection omits active ingest operation identities;
/// this is not an inventory of all running ingest operations.
/// </summary>
public sealed record CurrentActivitySnapshot(CurrentActivityStatus Status,
    IReadOnlyList<CurrentActivityRow> Rows, BackgroundWorkSummary? Summary,
    CurrentActivityReadStatus InboxStatus, CurrentActivityReadStatus SummaryStatus,
    bool? HasMoreInboxItems, IReadOnlyList<CurrentActivityIssue> Issues);

public sealed class CurrentActivityLimits
{
    public const int MaximumInboxDetails = 500;
    public CurrentActivityLimits(int inboxDetails = 100)
    {
        if (inboxDetails is < 1 or > MaximumInboxDetails)
            throw new ArgumentOutOfRangeException(nameof(inboxDetails));
        InboxDetails = inboxDetails;
    }
    public int InboxDetails { get; }
}

public interface ICurrentActivityService
{
    /// <summary>
    /// Explicit read-only refresh of the current Host's existing services.
    /// Caller cancellation propagates, never as an empty/partial snapshot.
    /// No scan, retry, resubmit, cancel-work, ingest or recover command is exposed.
    /// </summary>
    Task<CurrentActivitySnapshot> RefreshAsync(CancellationToken cancellationToken);
}
