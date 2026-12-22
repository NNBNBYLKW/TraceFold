namespace TraceFold.Media.Application.Activity;

public enum PreprocessingHistoryCursorGroup
{
    KnownEnqueueTime,
    UnknownEnqueueTime
}

public enum PreprocessingHistoryState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    Interrupted,
    Unknown
}

public enum PreprocessingHistoryPageCoverage
{
    CompletePage,
    PartialPage
}

public static class PreprocessingHistoryLimits
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 200;
    public const int MaximumInboxItemAttempts = 50;
}

public static class PreprocessingHistoryIssueCode
{
    public const string InvalidJobIdentity =
        "processing_history.invalid_job_identity";
    public const string InvalidEnqueueTime =
        "processing_history.invalid_enqueue_time";
    public const string InvalidAttempt =
        "processing_history.invalid_attempt";
    public const string InvalidLifecycleTime =
        "processing_history.invalid_lifecycle_time";
    public const string UnknownJobState =
        "processing_history.unknown_job_state";
    public const string InvalidProgress =
        "processing_history.invalid_progress";
    public const string InvalidOutput =
        "processing_history.invalid_output";
    public const string DuplicateJobIdentity =
        "processing_history.duplicate_job_identity";
    public const string InvalidCursor =
        "processing_history.invalid_cursor";
    public const string InboxContinuationUnavailable =
        "processing_history.inbox_continuation_unavailable";
    public const string StorePartialPage =
        "processing_history.store_partial_page";
}

public static class PreprocessingHistoryCloseCode
{
    public const string Confirmed =
        "processing_history.close_confirmed";
    public const string Sealed = "processing_history.sealed";
    public const string ActiveQueries =
        "processing_history.close_active_queries";
    public const string StoreSealFailed =
        "processing_history.close_store_seal_failed";
    public const string StoreCloseFailed =
        "processing_history.close_store_failed";
    public const string StoreCloseUnconfirmed =
        "processing_history.close_store_unconfirmed";
    public const string CallerCancelled =
        "processing_history.close_caller_cancelled";
}

/// <summary>
/// Opaque page position bound to one service instance. StoredJobId is the
/// original database TEXT literal, not a re-serialized Guid. Known-time pages
/// carry normalized UTC ticks; unknown-time pages carry only the raw identity.
/// </summary>
public sealed record PreprocessingHistoryCursor(
    string ServiceBinding,
    PreprocessingHistoryCursorGroup Group,
    long? NormalizedQueuedAtUtcTicks,
    string StoredJobId)
{
    public PreprocessingHistoryState? StateFilter { get; init; }
}

public sealed record PreprocessingHistoryPageRequest(
    int PageSize = PreprocessingHistoryLimits.DefaultPageSize,
    PreprocessingHistoryCursor? Cursor = null,
    PreprocessingHistoryState? StateFilter = null);

/// <summary>Stored metadata only. No filesystem existence or readability claim.</summary>
public sealed record PreprocessingHistoryOutput(
    string RelativePath,
    long Size,
    string StoredLastWriteTimeUtc,
    DateTimeOffset? LastWriteTimeUtc,
    string Sha256,
    long DurationTicks,
    bool HasVideo,
    bool HasAudio,
    bool IsValid);

/// <summary>
/// One persisted processing attempt. JobId is null only when the stored
/// identity is invalid; StoredJobId remains the exact row identity for cursor
/// traversal. Missing or invalid queue time is an Unknown row, not a fabricated
/// command identity or sortable zero time. InboxItemId is the nullable stored
/// processing_jobs.inbox_item_id fact, and StoredInboxDisplayLabel is the
/// current read-time inbox_items.actual_filename joined for display only. The
/// label is not a submission-time snapshot and grants no navigation or command.
/// </summary>
public sealed record PreprocessingHistoryRow(
    Guid? JobId,
    string StoredJobId,
    Guid? InboxItemId,
    string? StoredInboxDisplayLabel,
    PreprocessingHistoryState State,
    int Attempt,
    string? CurrentStepKey,
    int? ProgressPercent,
    string? ErrorCode,
    bool? IsRetryable,
    string StoredQueuedAtUtc,
    long? NormalizedQueuedAtUtcTicks,
    DateTimeOffset? QueuedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    PreprocessingHistoryOutput? Output,
    IReadOnlyList<string> IssueCodes)
{
    /// <summary>
    /// Exact stored INTEGER attempt when it can be read. Attempt above remains
    /// the non-positive display fallback used by existing consumers.
    /// </summary>
    public int? StoredAttempt { get; init; }

    /// <summary>
    /// Current database observation only. The retry command must revalidate
    /// this predecessor and the absence of newer attempts in its write transaction.
    /// </summary>
    public bool RetryEligible { get; init; }
}

public sealed record PreprocessingHistoryPageIssue(
    string Code,
    string? StoredJobId = null);

/// <summary>
/// Provider page maximum is PageSize rows after reading PageSize+1. HasMore is
/// only the plus-one observation; it is not an aggregate count or snapshot.
/// </summary>
public sealed record PreprocessingHistoryStorePage(
    IReadOnlyList<PreprocessingHistoryRow> Rows,
    bool HasMore,
    IReadOnlyList<PreprocessingHistoryPageIssue> Issues);

/// <summary>
/// A live page, never an atomic whole-history snapshot. PartialPage identifies
/// row/provider observations that could not be represented completely.
/// </summary>
public sealed record PreprocessingHistoryPage(
    IReadOnlyList<PreprocessingHistoryRow> Rows,
    bool HasMore,
    PreprocessingHistoryCursor? NextCursor,
    PreprocessingHistoryPageCoverage Coverage,
    IReadOnlyList<PreprocessingHistoryPageIssue> Issues);

/// <summary>
/// Bounded read of persisted attempts whose processing_jobs.inbox_item_id
/// exactly matches one current Inbox item. This is Inbox-item history, not a
/// claim that every row came from one explicit retry lineage.
/// </summary>
public sealed record PreprocessingHistoryInboxItemHistory(
    IReadOnlyList<PreprocessingHistoryRow> Rows,
    bool HasMore,
    IReadOnlyList<PreprocessingHistoryPageIssue> Issues);

/// <summary>
/// Opaque continuation for one exact Inbox-item history ordered by attempt,
/// normalized enqueue UTC and the original stored JobId text.
/// </summary>
public sealed record PreprocessingHistoryInboxItemCursor(
    string ServiceBinding,
    Guid InboxItemId,
    int StoredAttempt,
    long? NormalizedQueuedAtUtcTicks,
    string StoredJobId);

public sealed record PreprocessingHistoryInboxItemPageRequest(
    Guid InboxItemId,
    int PageSize = PreprocessingHistoryLimits.MaximumInboxItemAttempts,
    PreprocessingHistoryInboxItemCursor? Cursor = null);

/// <summary>
/// One live page of processing attempts for one exact Inbox item. HasMore is
/// only the provider's plus-one observation and is not a count or snapshot.
/// </summary>
public sealed record PreprocessingHistoryInboxItemPage(
    IReadOnlyList<PreprocessingHistoryRow> Rows,
    bool HasMore,
    PreprocessingHistoryInboxItemCursor? NextCursor,
    PreprocessingHistoryPageCoverage Coverage,
    IReadOnlyList<PreprocessingHistoryPageIssue> Issues);

/// <summary>
/// Provider-level Inbox-item page before service-bound cursor creation.
/// </summary>
public sealed record PreprocessingHistoryInboxItemStorePage(
    IReadOnlyList<PreprocessingHistoryRow> Rows,
    bool HasMore,
    IReadOnlyList<PreprocessingHistoryPageIssue> Issues);

/// <summary>
/// Confirmed is true only after service admission was sealed, every original
/// service query task ended, and the provider reported retained resources
/// closed. FirstFailureCode preserves an earlier failed close attempt.
/// </summary>
public sealed record PreprocessingHistoryCloseObservation(
    bool Confirmed,
    string Code,
    IReadOnlyList<string> UnconfirmedResources,
    string? FirstFailureCode = null);

public sealed class PreprocessingHistorySealedException : InvalidOperationException
{
    public PreprocessingHistorySealedException()
        : base(PreprocessingHistoryCloseCode.Sealed)
    {
    }
}

/// <summary>
/// Strict read-only provider port for the current Host database. Implementations
/// must use one short-lived owned connection per query, with no caller-supplied
/// path, SpaceId or database and no schema/model/migration mutation.
/// </summary>
public interface IPreprocessingHistoryQueryStore
{
    Task<PreprocessingHistoryStorePage> ReadPageAsync(
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken);

    Task<PreprocessingHistoryRow?> FindByJobIdAsync(
        Guid jobId,
        CancellationToken cancellationToken);

    Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdAsync(
            Guid inboxItemId,
            int maximumAttempts,
            CancellationToken cancellationToken);

    Task<PreprocessingHistoryInboxItemStorePage>
        ReadInboxItemPageAsync(
            PreprocessingHistoryInboxItemPageRequest request,
            CancellationToken cancellationToken);

    bool TrySealForShutdown();

    ValueTask<PreprocessingHistoryCloseObservation>
        CloseForShutdownAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Read-only history service separate from the existing current-activity
/// projection. It grants no Inbox navigation, retry, cancellation or cleanup.
/// </summary>
public interface IPreprocessingHistoryService
{
    string ServiceBinding { get; }

    Task<PreprocessingHistoryPage> ReadPageAsync(
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken);

    Task<PreprocessingHistoryRow?> FindByJobIdAsync(
        Guid jobId,
        CancellationToken cancellationToken);

    Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken);

    async Task<PreprocessingHistoryInboxItemPage>
        ReadInboxItemPageAsync(
            PreprocessingHistoryInboxItemPageRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InboxItemId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.PageSize
            is < 1 or > PreprocessingHistoryLimits.MaximumInboxItemAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.Cursor is not null)
        {
            throw new NotSupportedException(
                "This history service does not support Inbox-item paging.");
        }

        PreprocessingHistoryInboxItemHistory legacy =
            await FindByInboxItemIdAsync(
                    request.InboxItemId,
                    cancellationToken)
                .ConfigureAwait(false);
        PreprocessingHistoryRow[] rows = legacy.Rows
            .Take(request.PageSize)
            .ToArray();
        bool hasMore = legacy.Rows.Count > request.PageSize
            || legacy.HasMore;
        PreprocessingHistoryInboxItemCursor? nextCursor =
            hasMore && rows.Length != 0
                ? new PreprocessingHistoryInboxItemCursor(
                    ServiceBinding,
                    request.InboxItemId,
                    rows[^1].StoredAttempt ?? rows[^1].Attempt,
                    rows[^1].NormalizedQueuedAtUtcTicks,
                    rows[^1].StoredJobId)
                : null;
        return new PreprocessingHistoryInboxItemPage(
            Array.AsReadOnly(rows),
            hasMore,
            nextCursor,
            rows.Any(row =>
                    row.IssueCodes is null
                    || row.IssueCodes.Count != 0
                    || row.State == PreprocessingHistoryState.Unknown)
                ? PreprocessingHistoryPageCoverage.PartialPage
                : PreprocessingHistoryPageCoverage.CompletePage,
            legacy.Issues);
    }

    bool TrySealForShutdown();

    ValueTask<PreprocessingHistoryCloseObservation>
        CloseForShutdownAsync(CancellationToken cancellationToken);
}
