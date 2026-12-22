using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Activity;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfPreprocessingHistoryQueryStore
    : IPreprocessingHistoryQueryStore
{
    internal const string UtcTicksFunction =
        "tracefold_processing_history_utc_ticks";
    private const string ProviderDateTimeOffsetFormat =
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz";

    private const string RowProjectionSql = """
        SELECT
            CAST(job.id AS TEXT) AS stored_job_id,
            CAST(job.inbox_item_id AS TEXT) AS stored_inbox_item_id,
            inbox.actual_filename AS inbox_actual_filename,
            job.attempt,
            job.status AS stored_status,
            job.current_step_key,
            job.progress_percent,
            job.error_code,
            job.is_retryable,
            CAST(job.queued_at_utc AS TEXT) AS stored_queued_at_utc,
            tracefold_processing_history_utc_ticks(
                CAST(job.queued_at_utc AS TEXT))
                AS normalized_queued_at_utc_ticks,
            CAST(job.started_at_utc AS TEXT)
                AS stored_started_at_utc,
            CAST(job.finished_at_utc AS TEXT)
                AS stored_finished_at_utc,
            CASE WHEN output.job_id IS NULL THEN 0 ELSE 1 END
                AS output_present,
            output.relative_path AS output_relative_path,
            output.size AS output_size,
            CAST(output.last_write_time_utc AS TEXT)
                AS output_stored_last_write_time_utc,
            tracefold_processing_history_utc_ticks(
                CAST(output.last_write_time_utc AS TEXT))
                AS output_normalized_last_write_time_utc_ticks,
            output.sha256 AS output_sha256,
            output.duration_ticks AS output_duration_ticks,
            output.has_video AS output_has_video,
            output.has_audio AS output_has_audio,
            output.is_valid AS output_is_valid,
            CASE
                WHEN job.status IN ('failed', 'interrupted')
                    AND job.is_retryable = 1
                    AND job.active_inbox_item_id IS NULL
                    AND inbox.state IN ('failed', 'processinginterrupted')
                    AND inbox.is_retryable = 1
                    AND inbox.required_capability IS NOT NULL
                    AND NOT EXISTS (
                        SELECT 1
                        FROM processing_jobs AS newer
                        WHERE newer.inbox_item_id = job.inbox_item_id
                          AND newer.attempt > job.attempt
                    )
                THEN 1
                ELSE 0
            END AS retry_eligible
        FROM processing_jobs AS job
        LEFT JOIN processed_outputs AS output
            ON output.job_id = job.id
        LEFT JOIN inbox_items AS inbox
            ON inbox.id = job.inbox_item_id
        """;

    private const string CandidateRowsSql = """
        WITH candidate_rows AS (
        """ + RowProjectionSql + """
            WHERE (
                $state IS NULL
                OR (
                    $state = 'unknown'
                    AND (
                        job.status IS NULL
                        OR job.status NOT IN (
                            'queued', 'running', 'succeeded',
                            'failed', 'cancelled', 'interrupted')
                    )
                )
                OR (
                    $state <> 'unknown'
                    AND job.status = $state
                )
            )
        )
        SELECT *
        FROM candidate_rows
        """;

    internal const string ExactJobRowsSql = """
        WITH candidate_rows AS (
        """ + RowProjectionSql + """
            WHERE job.id IN (
                $exact_job_id_upper,
                $exact_job_id_lower
            )
        )
        SELECT *
        FROM candidate_rows
        ORDER BY stored_job_id COLLATE BINARY
        LIMIT 2;
        """;

    internal const string ExactInboxItemRowsSql = """
        WITH candidate_rows AS (
        """ + RowProjectionSql + """
            WHERE job.inbox_item_id IN (
                $exact_inbox_item_id_upper,
                $exact_inbox_item_id_lower
            )
        )
        SELECT *
        FROM candidate_rows
        ORDER BY
            attempt DESC,
            normalized_queued_at_utc_ticks DESC,
            stored_job_id COLLATE BINARY DESC
        LIMIT $limit;
        """;

    private const string InboxItemPageCandidateRowsSql = """
        WITH candidate_rows AS (
        """ + RowProjectionSql + """
            WHERE job.inbox_item_id IN (
                $exact_inbox_item_id_upper,
                $exact_inbox_item_id_lower
            )
        )
        SELECT *
        FROM candidate_rows
        """;

    private const string InboxItemKnownCursorWhereSql = """

        WHERE
            attempt < $cursor_attempt
            OR (
                attempt = $cursor_attempt
                AND (
                    normalized_queued_at_utc_ticks IS NULL
                    OR normalized_queued_at_utc_ticks < $cursor_ticks
                    OR (
                        normalized_queued_at_utc_ticks = $cursor_ticks
                        AND stored_job_id COLLATE BINARY
                            < $cursor_job_id
                    )
                )
            )
        """;

    private const string InboxItemUnknownCursorWhereSql = """

        WHERE
            attempt < $cursor_attempt
            OR (
                attempt = $cursor_attempt
                AND normalized_queued_at_utc_ticks IS NULL
                AND stored_job_id COLLATE BINARY < $cursor_job_id
            )
        """;

    private const string InboxItemOrderAndLimitSql = """

        ORDER BY
            attempt DESC,
            normalized_queued_at_utc_ticks DESC,
            stored_job_id COLLATE BINARY DESC
        LIMIT $limit;
        """;

    private const string OrderAndLimitSql = """

        ORDER BY
            CASE
                WHEN normalized_queued_at_utc_ticks IS NULL THEN 1
                ELSE 0
            END ASC,
            normalized_queued_at_utc_ticks DESC,
            stored_job_id COLLATE BINARY DESC
        LIMIT $limit;
        """;

    private const string KnownCursorWhereSql = """

        WHERE
            (
                normalized_queued_at_utc_ticks IS NOT NULL
                AND (
                    normalized_queued_at_utc_ticks < $cursor_ticks
                    OR (
                        normalized_queued_at_utc_ticks = $cursor_ticks
                        AND stored_job_id COLLATE BINARY < $cursor_job_id
                    )
                )
            )
            OR normalized_queued_at_utc_ticks IS NULL
        """;

    private const string UnknownCursorWhereSql = """

        WHERE
            normalized_queued_at_utc_ticks IS NULL
            AND stored_job_id COLLATE BINARY < $cursor_job_id
        """;

    private readonly IReadOnlyDiagnosticDbContextFactory _contextFactory;
    private readonly object _lifecycleSync = new();
    private readonly Dictionary<long, ActiveQuery> _activeQueries = [];
    private readonly HashSet<string> _failedResources =
        new(StringComparer.Ordinal);
    private long _nextQueryId;
    private string? _firstCloseFailureCode;
    private bool _sealed;
    private bool _closed;

    public EfPreprocessingHistoryQueryStore(
        IReadOnlyDiagnosticDbContextFactory contextFactory)
    {
        _contextFactory = contextFactory
            ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<PreprocessingHistoryStorePage> ReadPageAsync(
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        cancellationToken.ThrowIfCancellationRequested();

        ActiveQuery active = RegisterQuery();
        Exception? queryFailure = null;
        PreprocessingHistoryStorePage? page = null;
        try
        {
            page = await ReadPageCoreAsync(
                active,
                request,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            queryFailure = exception;
        }

        IReadOnlyList<string> cleanupFailures =
            await active.DisposeResourcesAsync().ConfigureAwait(false);
        CompleteQuery(active, cleanupFailures);

        if (queryFailure is not null)
        {
            ExceptionDispatchInfo.Capture(queryFailure).Throw();
        }
        if (cleanupFailures.Count != 0)
        {
            throw new IOException(
                PreprocessingHistoryCloseCode.StoreCloseFailed);
        }

        return page
            ?? throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
    }

    public async Task<PreprocessingHistoryRow?> FindByJobIdAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(jobId));
        }
        cancellationToken.ThrowIfCancellationRequested();

        ActiveQuery active = RegisterQuery();
        Exception? queryFailure = null;
        PreprocessingHistoryRow? row = null;
        try
        {
            row = await FindByJobIdCoreAsync(
                active,
                jobId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            queryFailure = exception;
        }

        IReadOnlyList<string> cleanupFailures =
            await active.DisposeResourcesAsync().ConfigureAwait(false);
        CompleteQuery(active, cleanupFailures);

        if (queryFailure is not null)
        {
            ExceptionDispatchInfo.Capture(queryFailure).Throw();
        }
        if (cleanupFailures.Count != 0)
        {
            throw new IOException(
                PreprocessingHistoryCloseCode.StoreCloseFailed);
        }
        return row;
    }

    public async Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdAsync(
            Guid inboxItemId,
            int maximumAttempts,
            CancellationToken cancellationToken)
    {
        if (inboxItemId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(inboxItemId));
        }
        if (maximumAttempts
            is < 1 or > PreprocessingHistoryLimits.MaximumInboxItemAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumAttempts));
        }
        cancellationToken.ThrowIfCancellationRequested();

        ActiveQuery active = RegisterQuery();
        Exception? queryFailure = null;
        PreprocessingHistoryInboxItemHistory? history = null;
        try
        {
            history = await FindByInboxItemIdCoreAsync(
                active,
                inboxItemId,
                maximumAttempts,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            queryFailure = exception;
        }

        IReadOnlyList<string> cleanupFailures =
            await active.DisposeResourcesAsync().ConfigureAwait(false);
        CompleteQuery(active, cleanupFailures);

        if (queryFailure is not null)
        {
            ExceptionDispatchInfo.Capture(queryFailure).Throw();
        }
        if (cleanupFailures.Count != 0)
        {
            throw new IOException(
                PreprocessingHistoryCloseCode.StoreCloseFailed);
        }
        return history
            ?? throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
    }

    public async Task<PreprocessingHistoryInboxItemStorePage>
        ReadInboxItemPageAsync(
            PreprocessingHistoryInboxItemPageRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateInboxItemPageRequest(request);
        cancellationToken.ThrowIfCancellationRequested();

        ActiveQuery active = RegisterQuery();
        Exception? queryFailure = null;
        PreprocessingHistoryInboxItemStorePage? page = null;
        try
        {
            page = await ReadInboxItemPageCoreAsync(
                active,
                request,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            queryFailure = exception;
        }

        IReadOnlyList<string> cleanupFailures =
            await active.DisposeResourcesAsync().ConfigureAwait(false);
        CompleteQuery(active, cleanupFailures);

        if (queryFailure is not null)
        {
            ExceptionDispatchInfo.Capture(queryFailure).Throw();
        }
        if (cleanupFailures.Count != 0)
        {
            throw new IOException(
                PreprocessingHistoryCloseCode.StoreCloseFailed);
        }
        return page
            ?? throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
    }

    public bool TrySealForShutdown()
    {
        lock (_lifecycleSync)
        {
            _sealed = true;
            return _activeQueries.Count == 0
                && _failedResources.Count == 0;
        }
    }

    public ValueTask<PreprocessingHistoryCloseObservation>
        CloseForShutdownAsync(CancellationToken cancellationToken)
    {
        bool callerCancelled = cancellationToken.IsCancellationRequested;
        int activeCount;
        string[] activeResources;
        string[] failedResources;
        lock (_lifecycleSync)
        {
            _sealed = true;
            _closed = true;
            activeCount = _activeQueries.Count;
            activeResources = _activeQueries.Values
                .SelectMany(query => query.ResourceNames)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            failedResources = _failedResources
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        if (callerCancelled)
        {
            return ValueTask.FromResult(Unconfirmed(
                PreprocessingHistoryCloseCode.CallerCancelled,
                activeResources.Length == 0
                    ? ["store-close"]
                    : activeResources));
        }
        if (failedResources.Length != 0)
        {
            return ValueTask.FromResult(Unconfirmed(
                PreprocessingHistoryCloseCode.StoreCloseFailed,
                failedResources
                    .Concat(activeResources)
                    .ToArray()));
        }
        if (activeCount != 0)
        {
            return ValueTask.FromResult(Unconfirmed(
                PreprocessingHistoryCloseCode.StoreCloseUnconfirmed,
                activeResources.Length == 0
                    ? [$"active-queries:{activeCount}"]
                    : activeResources));
        }

        return ValueTask.FromResult(
            new PreprocessingHistoryCloseObservation(
                Confirmed: true,
                PreprocessingHistoryCloseCode.Confirmed,
                UnconfirmedResources: [],
                FirstFailureCode: FirstCloseFailureCode));
    }

    private async Task<PreprocessingHistoryStorePage> ReadPageCoreAsync(
        ActiveQuery active,
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        MediaDesktopDbContext context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachContext(context);

        if (context.Database.GetDbConnection()
            is not SqliteConnection connection)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        active.AttachConnection(connection);

        await context.Database.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        connection.CreateFunction<string?, long?>(
            UtcTicksFunction,
            ParseProviderDateTimeOffsetUtcTicks,
            isDeterministic: true);

        SqliteCommand command = connection.CreateCommand();
        active.AttachCommand(command);
        command.CommandText = BuildSql(request.Cursor);
        command.Parameters.AddWithValue("$limit", request.PageSize + 1);
        command.Parameters.AddWithValue(
            "$state",
            request.StateFilter is { } state
                ? state.ToString().ToLowerInvariant()
                : DBNull.Value);
        if (request.Cursor is { } cursor)
        {
            command.Parameters.AddWithValue(
                "$cursor_job_id",
                cursor.StoredJobId);
            if (cursor.NormalizedQueuedAtUtcTicks
                is long normalizedQueuedAtUtcTicks)
            {
                command.Parameters.AddWithValue(
                    "$cursor_ticks",
                    normalizedQueuedAtUtcTicks);
            }
        }

        SqliteDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachReader(reader);

        var rows = new List<PreprocessingHistoryRow>(
            request.PageSize + 1);
        while (await reader.ReadAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(ReadRow(reader));
            if (rows.Count == request.PageSize + 1)
            {
                break;
            }
        }

        bool hasMore = rows.Count > request.PageSize;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        return new PreprocessingHistoryStorePage(
            Array.AsReadOnly(rows.ToArray()),
            hasMore,
            Issues: []);
    }

    private async Task<PreprocessingHistoryRow?> FindByJobIdCoreAsync(
        ActiveQuery active,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        MediaDesktopDbContext context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachContext(context);
        if (context.Database.GetDbConnection()
            is not SqliteConnection connection)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        active.AttachConnection(connection);
        await context.Database.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        connection.CreateFunction<string?, long?>(
            UtcTicksFunction,
            ParseProviderDateTimeOffsetUtcTicks,
            isDeterministic: true);

        SqliteCommand command = connection.CreateCommand();
        active.AttachCommand(command);
        command.CommandText = ExactJobRowsSql;
        command.Parameters.AddWithValue(
            "$exact_job_id_upper",
            jobId.ToString("D").ToUpperInvariant());
        command.Parameters.AddWithValue(
            "$exact_job_id_lower",
            jobId.ToString("D").ToLowerInvariant());
        command.Parameters.AddWithValue("$state", DBNull.Value);
        SqliteDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachReader(reader);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }
        PreprocessingHistoryRow row = ReadRow(reader);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.DuplicateJobIdentity);
        }
        return row;
    }

    private async Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdCoreAsync(
            ActiveQuery active,
            Guid inboxItemId,
            int maximumAttempts,
            CancellationToken cancellationToken)
    {
        MediaDesktopDbContext context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachContext(context);
        if (context.Database.GetDbConnection()
            is not SqliteConnection connection)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        active.AttachConnection(connection);
        await context.Database.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        connection.CreateFunction<string?, long?>(
            UtcTicksFunction,
            ParseProviderDateTimeOffsetUtcTicks,
            isDeterministic: true);

        SqliteCommand command = connection.CreateCommand();
        active.AttachCommand(command);
        command.CommandText = ExactInboxItemRowsSql;
        command.Parameters.AddWithValue(
            "$exact_inbox_item_id_upper",
            inboxItemId.ToString("D").ToUpperInvariant());
        command.Parameters.AddWithValue(
            "$exact_inbox_item_id_lower",
            inboxItemId.ToString("D").ToLowerInvariant());
        command.Parameters.AddWithValue("$limit", maximumAttempts + 1);
        SqliteDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachReader(reader);

        var rows = new List<PreprocessingHistoryRow>(
            maximumAttempts + 1);
        while (await reader.ReadAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(ReadRow(reader));
            if (rows.Count == maximumAttempts + 1)
            {
                break;
            }
        }

        bool hasMore = rows.Count > maximumAttempts;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }
        return new PreprocessingHistoryInboxItemHistory(
            Array.AsReadOnly(rows.ToArray()),
            hasMore,
            Issues: []);
    }

    private async Task<PreprocessingHistoryInboxItemStorePage>
        ReadInboxItemPageCoreAsync(
            ActiveQuery active,
            PreprocessingHistoryInboxItemPageRequest request,
            CancellationToken cancellationToken)
    {
        MediaDesktopDbContext context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachContext(context);
        if (context.Database.GetDbConnection()
            is not SqliteConnection connection)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        active.AttachConnection(connection);
        await context.Database.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        connection.CreateFunction<string?, long?>(
            UtcTicksFunction,
            ParseProviderDateTimeOffsetUtcTicks,
            isDeterministic: true);

        SqliteCommand command = connection.CreateCommand();
        active.AttachCommand(command);
        command.CommandText = BuildInboxItemPageSql(request.Cursor);
        command.Parameters.AddWithValue(
            "$exact_inbox_item_id_upper",
            request.InboxItemId.ToString("D").ToUpperInvariant());
        command.Parameters.AddWithValue(
            "$exact_inbox_item_id_lower",
            request.InboxItemId.ToString("D").ToLowerInvariant());
        command.Parameters.AddWithValue("$limit", request.PageSize + 1);
        if (request.Cursor is { } cursor)
        {
            command.Parameters.AddWithValue(
                "$cursor_attempt",
                cursor.StoredAttempt);
            command.Parameters.AddWithValue(
                "$cursor_job_id",
                cursor.StoredJobId);
            if (cursor.NormalizedQueuedAtUtcTicks
                is long normalizedQueuedAtUtcTicks)
            {
                command.Parameters.AddWithValue(
                    "$cursor_ticks",
                    normalizedQueuedAtUtcTicks);
            }
        }

        SqliteDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        active.AttachReader(reader);

        var rows = new List<PreprocessingHistoryRow>(
            request.PageSize + 1);
        while (await reader.ReadAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(ReadRow(reader));
            if (rows.Count == request.PageSize + 1)
            {
                break;
            }
        }

        bool hasMore = rows.Count > request.PageSize;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }
        return new PreprocessingHistoryInboxItemStorePage(
            Array.AsReadOnly(rows.ToArray()),
            hasMore,
            Issues: []);
    }

    private static PreprocessingHistoryRow ReadRow(
        SqliteDataReader reader)
    {
        var issues = new List<string>();
        string? storedJobId = ReadText(reader, 0);
        if (string.IsNullOrWhiteSpace(storedJobId))
        {
            throw new InvalidDataException(
                PreprocessingHistoryIssueCode.InvalidJobIdentity);
        }

        Guid? jobId = Guid.TryParse(storedJobId, out Guid parsedJobId)
            ? parsedJobId
            : null;
        if (jobId is null)
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidJobIdentity);
        }

        string? storedInboxItemId = ReadText(reader, 1);
        Guid? inboxItemId = null;
        if (!string.IsNullOrWhiteSpace(storedInboxItemId))
        {
            if (Guid.TryParse(
                    storedInboxItemId,
                    out Guid parsedInboxItemId))
            {
                inboxItemId = parsedInboxItemId;
            }
            else
            {
                AddIssue(
                    issues,
                    PreprocessingHistoryIssueCode.InvalidJobIdentity);
            }
        }

        string? inboxLabel = ReadText(reader, 2);
        if (string.IsNullOrWhiteSpace(inboxLabel))
        {
            inboxLabel = null;
        }

        int? storedAttempt = ReadInt32(reader, 3);
        int attempt = storedAttempt is > 0
            ? storedAttempt.Value
            : 0;
        if (storedAttempt is not > 0)
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidAttempt);
        }

        PreprocessingHistoryState state =
            ReadState(reader, 4, issues);
        string? currentStepKey = ReadText(reader, 5);
        int? progressPercent = ReadInt32(reader, 6);
        if (progressPercent is not (>= 0 and <= 100))
        {
            progressPercent = null;
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidProgress);
        }
        string? errorCode = ReadText(reader, 7);
        bool? isRetryable = ReadBoolean(reader, 8);
        if (isRetryable is null && !reader.IsDBNull(8))
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.UnknownJobState);
        }

        string storedQueuedAtUtc = ReadText(reader, 9) ?? string.Empty;
        long? normalizedQueuedAtUtcTicks = ReadInt64(reader, 10);
        DateTimeOffset? queuedAtUtc =
            TryParseProviderDateTimeOffset(storedQueuedAtUtc);
        if (normalizedQueuedAtUtcTicks is null)
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidEnqueueTime);
        }

        DateTimeOffset? startedAtUtc = ReadOptionalTimestamp(
            reader,
            11,
            issues);
        DateTimeOffset? finishedAtUtc = ReadOptionalTimestamp(
            reader,
            12,
            issues);
        PreprocessingHistoryOutput? output =
            ReadOutput(reader, issues);
        bool retryEligible = ReadBoolean(reader, 23) == true;
        if (retryEligible
            && (jobId is null
                || inboxItemId is null
                || state is not (
                    PreprocessingHistoryState.Failed
                    or PreprocessingHistoryState.Interrupted)
                || isRetryable != true
                || issues.Count != 0))
        {
            retryEligible = false;
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.UnknownJobState);
        }

        return new PreprocessingHistoryRow(
            jobId,
            storedJobId,
            inboxItemId,
            inboxLabel,
            state,
            attempt,
            currentStepKey,
            progressPercent,
            errorCode,
            isRetryable,
            storedQueuedAtUtc,
            normalizedQueuedAtUtcTicks,
            queuedAtUtc,
            startedAtUtc,
            finishedAtUtc,
            output,
            Array.AsReadOnly(issues.ToArray()))
        {
            RetryEligible = retryEligible,
            StoredAttempt = storedAttempt
        };
    }

    private static PreprocessingHistoryOutput? ReadOutput(
        SqliteDataReader reader,
        List<string> issues)
    {
        if (ReadInt64(reader, 13) != 1)
        {
            return null;
        }

        string? relativePath = ReadText(reader, 14);
        long? size = ReadInt64(reader, 15);
        string? storedLastWriteTimeUtc = ReadText(reader, 16);
        long? normalizedLastWriteTimeUtcTicks = ReadInt64(reader, 17);
        string? sha256 = ReadText(reader, 18);
        long? durationTicks = ReadInt64(reader, 19);
        bool? hasVideo = ReadBoolean(reader, 20);
        bool? hasAudio = ReadBoolean(reader, 21);
        bool? isValid = ReadBoolean(reader, 22);
        DateTimeOffset? lastWriteTimeUtc =
            storedLastWriteTimeUtc is null
                ? null
                : TryParseProviderDateTimeOffset(
                    storedLastWriteTimeUtc);

        bool valid =
            !string.IsNullOrWhiteSpace(relativePath)
            && !string.IsNullOrWhiteSpace(storedLastWriteTimeUtc)
            && !string.IsNullOrWhiteSpace(sha256)
            && size.HasValue
            && durationTicks.HasValue
            && hasVideo.HasValue
            && hasAudio.HasValue
            && isValid.HasValue;
        if (!valid)
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidOutput);
            return null;
        }
        if (normalizedLastWriteTimeUtcTicks is null)
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidOutput);
        }

        return new PreprocessingHistoryOutput(
            relativePath!,
            size!.Value,
            storedLastWriteTimeUtc!,
            lastWriteTimeUtc,
            sha256!,
            durationTicks!.Value,
            hasVideo!.Value,
            hasAudio!.Value,
            isValid!.Value);
    }

    private static PreprocessingHistoryState ReadState(
        SqliteDataReader reader,
        int ordinal,
        List<string> issues)
    {
        if (!reader.IsDBNull(ordinal)
            && reader.GetValue(ordinal) is string value)
        {
            PreprocessingHistoryState? state = value switch
            {
                "queued" =>
                    PreprocessingHistoryState.Queued,
                "running" =>
                    PreprocessingHistoryState.Running,
                "succeeded" =>
                    PreprocessingHistoryState.Succeeded,
                "failed" =>
                    PreprocessingHistoryState.Failed,
                "cancelled" =>
                    PreprocessingHistoryState.Cancelled,
                "interrupted" =>
                    PreprocessingHistoryState.Interrupted,
                _ => null
            };
            if (state.HasValue)
            {
                return state.Value;
            }
        }

        AddIssue(
            issues,
            PreprocessingHistoryIssueCode.UnknownJobState);
        return PreprocessingHistoryState.Unknown;
    }

    private static DateTimeOffset? ReadOptionalTimestamp(
        SqliteDataReader reader,
        int ordinal,
        List<string> issues)
    {
        string? raw = ReadText(reader, ordinal);
        if (raw is null)
        {
            return null;
        }

        DateTimeOffset? parsed =
            TryParseProviderDateTimeOffset(raw);
        if (parsed is null)
        {
            AddIssue(
                issues,
                PreprocessingHistoryIssueCode.InvalidLifecycleTime);
        }
        return parsed;
    }

    private static long? ParseProviderDateTimeOffsetUtcTicks(
        string? value) =>
        TryParseProviderDateTimeOffset(value)?.UtcTicks;

    private static DateTimeOffset? TryParseProviderDateTimeOffset(
        string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(
            value,
            ProviderDateTimeOffsetFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTimeOffset parsed)
                ? parsed
                : null;
    }

    private static string? ReadText(
        SqliteDataReader reader,
        int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        object value = reader.GetValue(ordinal);
        return value is string text
            ? text
            : value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static long? ReadInt64(
        SqliteDataReader reader,
        int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        if (reader.GetFieldType(ordinal) != typeof(long))
        {
            return null;
        }

        return reader.GetInt64(ordinal);
    }

    private static int? ReadInt32(
        SqliteDataReader reader,
        int ordinal)
    {
        long? value = ReadInt64(reader, ordinal);
        return value is >= int.MinValue and <= int.MaxValue
            ? (int)value.Value
            : null;
    }

    private static bool? ReadBoolean(
        SqliteDataReader reader,
        int ordinal) =>
        ReadInt64(reader, ordinal) switch
        {
            0 => false,
            1 => true,
            _ => null
        };

    private static void AddIssue(List<string> issues, string code)
    {
        if (!issues.Contains(code, StringComparer.Ordinal))
        {
            issues.Add(code);
        }
    }

    private ActiveQuery RegisterQuery()
    {
        lock (_lifecycleSync)
        {
            if (_sealed || _closed)
            {
                throw new PreprocessingHistorySealedException();
            }

            long id = ++_nextQueryId;
            var query = new ActiveQuery(id);
            _activeQueries.Add(id, query);
            return query;
        }
    }

    private void CompleteQuery(
        ActiveQuery query,
        IReadOnlyList<string> cleanupFailures)
    {
        lock (_lifecycleSync)
        {
            if (cleanupFailures.Count == 0)
            {
                _activeQueries.Remove(query.Id);
                return;
            }

            _firstCloseFailureCode ??=
                PreprocessingHistoryCloseCode.StoreCloseFailed;
            foreach (string resource in cleanupFailures)
            {
                _failedResources.Add(resource);
            }
        }
    }

    private PreprocessingHistoryCloseObservation Unconfirmed(
        string code,
        IReadOnlyList<string> resources) =>
        new(
            Confirmed: false,
            code,
            Array.AsReadOnly(
                resources
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray()),
            FirstCloseFailureCode);

    private string? FirstCloseFailureCode
    {
        get
        {
            lock (_lifecycleSync)
            {
                return _firstCloseFailureCode;
            }
        }
    }

    private static string BuildSql(PreprocessingHistoryCursor? cursor) =>
        cursor?.Group switch
        {
            PreprocessingHistoryCursorGroup.KnownEnqueueTime =>
                CandidateRowsSql
                    + KnownCursorWhereSql
                    + OrderAndLimitSql,
            PreprocessingHistoryCursorGroup.UnknownEnqueueTime =>
                CandidateRowsSql
                    + UnknownCursorWhereSql
                    + OrderAndLimitSql,
            null => CandidateRowsSql + OrderAndLimitSql,
            _ => throw new ArgumentException(
                PreprocessingHistoryIssueCode.InvalidCursor,
                nameof(cursor))
        };

    private static string BuildInboxItemPageSql(
        PreprocessingHistoryInboxItemCursor? cursor) =>
        InboxItemPageCandidateRowsSql
        + (cursor switch
        {
            { NormalizedQueuedAtUtcTicks: not null } =>
                InboxItemKnownCursorWhereSql,
            { NormalizedQueuedAtUtcTicks: null } =>
                InboxItemUnknownCursorWhereSql,
            null => string.Empty
        })
        + InboxItemOrderAndLimitSql;

    private static void ValidateRequest(
        PreprocessingHistoryPageRequest request)
    {
        if (request.PageSize is < 1
            or > PreprocessingHistoryLimits.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.StateFilter is { } state
            && !Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.Cursor is not { } cursor)
        {
            return;
        }

        bool valid = !string.IsNullOrWhiteSpace(cursor.StoredJobId)
            && cursor.Group switch
            {
                PreprocessingHistoryCursorGroup.KnownEnqueueTime =>
                    cursor.NormalizedQueuedAtUtcTicks.HasValue,
                PreprocessingHistoryCursorGroup.UnknownEnqueueTime =>
                    !cursor.NormalizedQueuedAtUtcTicks.HasValue,
                _ => false
            };
        if (!valid)
        {
            throw new ArgumentException(
                PreprocessingHistoryIssueCode.InvalidCursor,
                nameof(request));
        }
    }

    private static void ValidateInboxItemPageRequest(
        PreprocessingHistoryInboxItemPageRequest request)
    {
        if (request.InboxItemId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.PageSize
            is < 1 or > PreprocessingHistoryLimits.MaximumInboxItemAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.Cursor is not { } cursor)
        {
            return;
        }
        if (cursor.InboxItemId != request.InboxItemId
            || string.IsNullOrWhiteSpace(cursor.StoredJobId)
            || cursor.StoredJobId.Length > 512
            || cursor.NormalizedQueuedAtUtcTicks is long ticks
                && (ticks < DateTime.MinValue.Ticks
                    || ticks > DateTime.MaxValue.Ticks))
        {
            throw new ArgumentException(
                PreprocessingHistoryIssueCode.InvalidCursor,
                nameof(request));
        }
    }

    private sealed class ActiveQuery(long id)
    {
        private MediaDesktopDbContext? _context;
        private SqliteConnection? _connection;
        private SqliteCommand? _command;
        private SqliteDataReader? _reader;
        private ResourceCleanupFailure? _firstResourceCleanupFailure;

        internal long Id { get; } = id;

        private ResourceCleanupFailure? FirstResourceCleanupFailure
        {
            get => _firstResourceCleanupFailure;
        }

        internal IReadOnlyList<string> ResourceNames
        {
            get
            {
                var resources = new List<string>
                {
                    $"query:{Id}"
                };
                if (_context is not null)
                {
                    resources.Add($"query:{Id}:context");
                }
                if (_connection is not null)
                {
                    resources.Add($"query:{Id}:connection");
                }
                if (_command is not null)
                {
                    resources.Add($"query:{Id}:command");
                }
                if (_reader is not null)
                {
                    resources.Add($"query:{Id}:reader");
                }
                return resources;
            }
        }

        internal void AttachContext(MediaDesktopDbContext context) =>
            _context = context;

        internal void AttachConnection(SqliteConnection connection) =>
            _connection = connection;

        internal void AttachCommand(SqliteCommand command) =>
            _command = command;

        internal void AttachReader(SqliteDataReader reader) =>
            _reader = reader;

        internal async ValueTask<IReadOnlyList<string>>
            DisposeResourcesAsync()
        {
            var failures = new List<string>();
            if (_reader is not null)
            {
                try
                {
                    await _reader.DisposeAsync().ConfigureAwait(false);
                    _reader = null;
                }
                catch (Exception exception)
                {
                    RecordCleanupFailure(
                        $"query:{Id}:reader",
                        exception);
                    failures.Add($"query:{Id}:reader");
                }
            }
            if (_command is not null)
            {
                try
                {
                    _command.Dispose();
                    _command = null;
                }
                catch (Exception exception)
                {
                    RecordCleanupFailure(
                        $"query:{Id}:command",
                        exception);
                    failures.Add($"query:{Id}:command");
                }
            }
            if (_connection is not null)
            {
                try
                {
                    await _connection.CloseAsync().ConfigureAwait(false);
                    System.Data.ConnectionState
                        observedConnectionState = _connection.State;
                    if (observedConnectionState
                        != System.Data.ConnectionState.Closed)
                    {
                        RecordCleanupFailure(
                            $"query:{Id}:connection",
                            observedConnectionState:
                                observedConnectionState);
                        failures.Add($"query:{Id}:connection");
                    }
                    else
                    {
                        _connection = null;
                    }
                }
                catch (Exception exception)
                {
                    RecordCleanupFailure(
                        $"query:{Id}:connection",
                        exception);
                    failures.Add($"query:{Id}:connection");
                }
            }
            if (_context is not null)
            {
                try
                {
                    await _context.DisposeAsync().ConfigureAwait(false);
                    _context = null;
                }
                catch (Exception exception)
                {
                    RecordCleanupFailure(
                        $"query:{Id}:context",
                        exception);
                    failures.Add($"query:{Id}:context");
                }
            }

            return Array.AsReadOnly(
                failures
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray());
        }

        private void RecordCleanupFailure(
            string resource,
            Exception? exception = null,
            System.Data.ConnectionState?
                observedConnectionState = null)
        {
            _firstResourceCleanupFailure ??=
                new ResourceCleanupFailure(
                    resource,
                    exception,
                    observedConnectionState);
        }

        private sealed record ResourceCleanupFailure(
            string Resource,
            Exception? Exception,
            System.Data.ConnectionState?
                ObservedConnectionState);
    }
}
