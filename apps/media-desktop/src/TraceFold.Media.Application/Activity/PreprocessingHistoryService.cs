namespace TraceFold.Media.Application.Activity;

/// <summary>
/// Application-side admission and drain owner for one immutable Host store.
/// Query work is moved off the caller thread and retained until it ends.
/// </summary>
public sealed class PreprocessingHistoryService
    : IPreprocessingHistoryService
{
    private const string InvalidPageShape =
        "processing_history.invalid_page_shape";
    private const string InvalidPageOrder =
        "processing_history.invalid_page_order";
    private const string InvalidRawJobIdentity =
        "processing_history.invalid_raw_job_identity";

    private readonly IPreprocessingHistoryQueryStore _store;
    private readonly object _sync = new();
    private readonly HashSet<Task> _activeQueries = [];
    private Task<PreprocessingHistoryCloseObservation>? _storeCloseTask;
    private bool _sealed;
    private string? _firstCloseFailureCode;

    public PreprocessingHistoryService(
        IPreprocessingHistoryQueryStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ServiceBinding = Guid.NewGuid().ToString("N");
    }

    public string ServiceBinding { get; }

    public Task<PreprocessingHistoryPage> ReadPageAsync(
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePageSize(request.PageSize);
        if (request.StateFilter is { } state
            && !Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        ValidateCursor(request.Cursor, request.StateFilter);
        cancellationToken.ThrowIfCancellationRequested();

        Task<PreprocessingHistoryPage> operation;
        lock (_sync)
        {
            if (_sealed)
            {
                throw new PreprocessingHistorySealedException();
            }

            operation = Task.Run(
                () => ReadPageCoreAsync(request, cancellationToken),
                cancellationToken);
            _activeQueries.Add(operation);
        }

        return AwaitOwnedQueryAsync(operation);
    }

    public Task<PreprocessingHistoryRow?> FindByJobIdAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(jobId));
        }
        cancellationToken.ThrowIfCancellationRequested();

        Task<PreprocessingHistoryRow?> operation;
        lock (_sync)
        {
            if (_sealed)
            {
                throw new PreprocessingHistorySealedException();
            }

            operation = Task.Run(
                () => FindByJobIdCoreAsync(jobId, cancellationToken),
                cancellationToken);
            _activeQueries.Add(operation);
        }
        return AwaitOwnedQueryAsync(operation);
    }

    public Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
    {
        if (inboxItemId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(inboxItemId));
        }
        cancellationToken.ThrowIfCancellationRequested();

        Task<PreprocessingHistoryInboxItemHistory> operation;
        lock (_sync)
        {
            if (_sealed)
            {
                throw new PreprocessingHistorySealedException();
            }

            operation = Task.Run(
                () => FindByInboxItemIdCoreAsync(
                    inboxItemId,
                    cancellationToken),
                cancellationToken);
            _activeQueries.Add(operation);
        }
        return AwaitOwnedQueryAsync(operation);
    }

    public Task<PreprocessingHistoryInboxItemPage>
        ReadInboxItemPageAsync(
            PreprocessingHistoryInboxItemPageRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateInboxItemPageRequest(request);
        cancellationToken.ThrowIfCancellationRequested();

        Task<PreprocessingHistoryInboxItemPage> operation;
        lock (_sync)
        {
            if (_sealed)
            {
                throw new PreprocessingHistorySealedException();
            }

            operation = Task.Run(
                () => ReadInboxItemPageCoreAsync(
                    request,
                    cancellationToken),
                cancellationToken);
            _activeQueries.Add(operation);
        }
        return AwaitOwnedQueryAsync(operation);
    }

    public bool TrySealForShutdown()
    {
        bool serviceDrained;
        lock (_sync)
        {
            _sealed = true;
            serviceDrained = _activeQueries.Count == 0;
        }

        bool storeSealed;
        try
        {
            storeSealed = _store.TrySealForShutdown();
        }
        catch (Exception)
        {
            RecordCloseFailure(PreprocessingHistoryCloseCode.StoreSealFailed);
            storeSealed = false;
        }

        return serviceDrained && storeSealed;
    }

    public async ValueTask<PreprocessingHistoryCloseObservation>
        CloseForShutdownAsync(CancellationToken cancellationToken)
    {
        Task[] active;
        lock (_sync)
        {
            _sealed = true;
            active = _activeQueries.ToArray();
        }
        if (cancellationToken.IsCancellationRequested)
        {
            RecordCloseFailure(
                PreprocessingHistoryCloseCode.CallerCancelled);
            return Unconfirmed(
                PreprocessingHistoryCloseCode.CallerCancelled,
                [$"active-queries:{active.Length}"]);
        }

        Task allQueries = Task.WhenAll(active);
        try
        {
            await allQueries.WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                && !allQueries.IsCompleted)
        {
            RecordCloseFailure(
                PreprocessingHistoryCloseCode.CallerCancelled);
            return Unconfirmed(
                PreprocessingHistoryCloseCode.ActiveQueries,
                [$"active-queries:{active.Length}"]);
        }
        catch (Exception)
        {
            // The original query tasks observed their failures and have ended.
            // Their errors remain query errors, not proof of close success.
        }

        if (!allQueries.IsCompleted)
        {
            return Unconfirmed(
                PreprocessingHistoryCloseCode.ActiveQueries,
                [$"active-queries:{active.Length}"]);
        }

        bool storeSealed;
        try
        {
            storeSealed = _store.TrySealForShutdown();
        }
        catch (Exception)
        {
            RecordCloseFailure(PreprocessingHistoryCloseCode.StoreSealFailed);
            storeSealed = false;
        }

        Task<PreprocessingHistoryCloseObservation> storeCloseTask;
        try
        {
            lock (_sync)
            {
                Task<PreprocessingHistoryCloseObservation>? candidate =
                    _storeCloseTask;
                if (candidate is { IsCompleted: true } prior
                    && (!prior.IsCompletedSuccessfully
                        || !prior.Result.Confirmed))
                {
                    candidate = null;
                }
                candidate ??= _store
                    .CloseForShutdownAsync(cancellationToken)
                    .AsTask();
                _storeCloseTask = candidate;
                storeCloseTask = candidate;
            }
        }
        catch (Exception)
        {
            RecordCloseFailure(
                PreprocessingHistoryCloseCode.StoreCloseFailed);
            return Unconfirmed(
                PreprocessingHistoryCloseCode.StoreCloseFailed,
                ["store-close"]);
        }

        PreprocessingHistoryCloseObservation storeObservation;
        try
        {
            storeObservation = await storeCloseTask
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            RecordCloseFailure(
                PreprocessingHistoryCloseCode.CallerCancelled);
            if (storeCloseTask.IsCompleted)
            {
                ClearCompletedStoreCloseTask(storeCloseTask);
            }
            return Unconfirmed(
                PreprocessingHistoryCloseCode.CallerCancelled,
                ["store-close"]);
        }
        catch (Exception)
        {
            RecordCloseFailure(
                PreprocessingHistoryCloseCode.StoreCloseFailed);
            ClearCompletedStoreCloseTask(storeCloseTask);
            return Unconfirmed(
                PreprocessingHistoryCloseCode.StoreCloseFailed,
                ["store-close"]);
        }

        ArgumentNullException.ThrowIfNull(storeObservation);
        if (!storeObservation.Confirmed)
        {
            ClearCompletedStoreCloseTask(storeCloseTask);
        }
        if (!storeSealed)
        {
            RecordCloseFailure(
                PreprocessingHistoryCloseCode.StoreSealFailed);
        }
        if (!storeObservation.Confirmed)
        {
            RecordCloseFailure(storeObservation.Code);
        }

        bool confirmed = storeSealed && storeObservation.Confirmed;
        return new PreprocessingHistoryCloseObservation(
            confirmed,
            confirmed
                ? PreprocessingHistoryCloseCode.Confirmed
                : storeObservation.Code,
            ConfirmResources(
                storeSealed
                    ? storeObservation.UnconfirmedResources
                    : Append(
                        storeObservation.UnconfirmedResources,
                        "store-admission")),
            FirstCloseFailureCode);
    }

    private async Task<PreprocessingHistoryPage> ReadPageCoreAsync(
        PreprocessingHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        PreprocessingHistoryStorePage observed =
            await _store.ReadPageAsync(request, cancellationToken)
                .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(observed);
        IReadOnlyList<PreprocessingHistoryRow>? observedRows =
            observed.Rows;
        if (observedRows is null)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        if (observedRows.Count > request.PageSize)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        if (observed.HasMore && observedRows.Count == 0)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }

        var rows = new List<PreprocessingHistoryRow>(
            observedRows.Count);
        var identities = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (PreprocessingHistoryRow row in observedRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row is null
                || string.IsNullOrWhiteSpace(row.StoredJobId))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.InvalidJobIdentity);
            }
            ValidateRowShape(row);
            if (!identities.Add(row.StoredJobId))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.DuplicateJobIdentity);
            }
            rows.Add(row);
        }

        IReadOnlyList<PreprocessingHistoryPageIssue>? observedIssues =
            observed.Issues;
        if (observedIssues is null)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        var issues = new List<PreprocessingHistoryPageIssue>(
            observedIssues.Count);
        foreach (PreprocessingHistoryPageIssue issue in observedIssues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (issue is null || string.IsNullOrWhiteSpace(issue.Code))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.StorePartialPage);
            }
            issues.Add(issue);
        }

        ValidatePageOrder(rows, request.Cursor);
        PreprocessingHistoryCursor? nextCursor = null;
        if (observed.HasMore)
        {
            PreprocessingHistoryRow last = rows[^1];
            nextCursor = new PreprocessingHistoryCursor(
                ServiceBinding,
                last.NormalizedQueuedAtUtcTicks.HasValue
                    ? PreprocessingHistoryCursorGroup.KnownEnqueueTime
                    : PreprocessingHistoryCursorGroup.UnknownEnqueueTime,
                last.NormalizedQueuedAtUtcTicks,
                last.StoredJobId)
            {
                StateFilter = request.StateFilter
            };
        }

        bool partial = issues.Count != 0
            || rows.Any(row =>
                row.IssueCodes is null
                || row.IssueCodes.Count != 0
                || row.State == PreprocessingHistoryState.Unknown);
        return new PreprocessingHistoryPage(
            Array.AsReadOnly(rows.ToArray()),
            observed.HasMore,
            nextCursor,
            partial
                ? PreprocessingHistoryPageCoverage.PartialPage
                : PreprocessingHistoryPageCoverage.CompletePage,
            Array.AsReadOnly(issues.ToArray()));
    }

    private async Task<PreprocessingHistoryRow?> FindByJobIdCoreAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        PreprocessingHistoryRow? row =
            await _store.FindByJobIdAsync(jobId, cancellationToken)
                .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (row is null)
        {
            return null;
        }
        ValidateRowShape(row);
        if (row.JobId != jobId)
        {
            throw new InvalidOperationException(InvalidPageShape);
        }
        return row;
    }

    private async Task<PreprocessingHistoryInboxItemHistory>
        FindByInboxItemIdCoreAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
    {
        PreprocessingHistoryInboxItemHistory observed =
            await _store.FindByInboxItemIdAsync(
                    inboxItemId,
                    PreprocessingHistoryLimits.MaximumInboxItemAttempts,
                    cancellationToken)
                .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(observed);
        IReadOnlyList<PreprocessingHistoryRow>? observedRows =
            observed.Rows;
        if (observedRows is null
            || observedRows.Count
                > PreprocessingHistoryLimits.MaximumInboxItemAttempts
            || observed.HasMore
                && observedRows.Count
                    != PreprocessingHistoryLimits.MaximumInboxItemAttempts)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }

        var identities = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var rows = new List<PreprocessingHistoryRow>(
            observedRows.Count);
        foreach (PreprocessingHistoryRow row in observedRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateRowShape(row);
            if (row.InboxItemId != inboxItemId)
            {
                throw new InvalidOperationException(InvalidPageShape);
            }
            if (!identities.Add(row.StoredJobId))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.DuplicateJobIdentity);
            }
            rows.Add(row);
        }

        IReadOnlyList<PreprocessingHistoryPageIssue>? observedIssues =
            observed.Issues;
        if (observedIssues is null)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        var issues = new List<PreprocessingHistoryPageIssue>(
            observedIssues.Count);
        foreach (PreprocessingHistoryPageIssue issue in observedIssues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (issue is null || string.IsNullOrWhiteSpace(issue.Code))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.StorePartialPage);
            }
            issues.Add(issue);
        }

        return new PreprocessingHistoryInboxItemHistory(
            Array.AsReadOnly(rows.ToArray()),
            observed.HasMore,
            Array.AsReadOnly(issues.ToArray()));
    }

    private async Task<PreprocessingHistoryInboxItemPage>
        ReadInboxItemPageCoreAsync(
            PreprocessingHistoryInboxItemPageRequest request,
            CancellationToken cancellationToken)
    {
        PreprocessingHistoryInboxItemStorePage observed =
            await _store.ReadInboxItemPageAsync(
                    request,
                    cancellationToken)
                .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(observed);

        IReadOnlyList<PreprocessingHistoryRow>? observedRows =
            observed.Rows;
        if (observedRows is null
            || observedRows.Count > request.PageSize
            || observed.HasMore
                && observedRows.Count != request.PageSize)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }

        var identities = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var rows = new List<PreprocessingHistoryRow>(
            observedRows.Count);
        foreach (PreprocessingHistoryRow row in observedRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row is null)
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.StorePartialPage);
            }
            ValidateRowShape(
                row,
                allowDiagnosticRawJobId: true);
            if (row.InboxItemId != request.InboxItemId)
            {
                throw new InvalidOperationException(InvalidPageShape);
            }
            if (!identities.Add(row.StoredJobId))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.DuplicateJobIdentity);
            }
            rows.Add(row);
        }

        IReadOnlyList<PreprocessingHistoryPageIssue>? observedIssues =
            observed.Issues;
        if (observedIssues is null)
        {
            throw new InvalidOperationException(
                PreprocessingHistoryIssueCode.StorePartialPage);
        }
        var issues = new List<PreprocessingHistoryPageIssue>(
            observedIssues.Count);
        foreach (PreprocessingHistoryPageIssue issue in observedIssues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (issue is null || string.IsNullOrWhiteSpace(issue.Code))
            {
                throw new InvalidOperationException(
                    PreprocessingHistoryIssueCode.StorePartialPage);
            }
            issues.Add(issue);
        }

        ValidateInboxItemPageOrder(rows, request.Cursor);
        PreprocessingHistoryInboxItemCursor? nextCursor = null;
        if (observed.HasMore)
        {
            PreprocessingHistoryRow last = rows[^1];
            int? storedAttempt = StoredAttempt(last);
            if (storedAttempt is int rawAttempt)
            {
                nextCursor = new(
                    ServiceBinding,
                    request.InboxItemId,
                    rawAttempt,
                    last.NormalizedQueuedAtUtcTicks,
                    last.StoredJobId);
            }
            else
            {
                issues.Add(new PreprocessingHistoryPageIssue(
                    PreprocessingHistoryIssueCode
                        .InboxContinuationUnavailable,
                    last.StoredJobId));
            }
        }

        bool partial = issues.Count != 0
            || rows.Any(row =>
                row.IssueCodes is null
                || row.IssueCodes.Count != 0
                || row.State == PreprocessingHistoryState.Unknown);
        return new PreprocessingHistoryInboxItemPage(
            Array.AsReadOnly(rows.ToArray()),
            observed.HasMore,
            nextCursor,
            partial
                ? PreprocessingHistoryPageCoverage.PartialPage
                : PreprocessingHistoryPageCoverage.CompletePage,
            Array.AsReadOnly(issues.ToArray()));
    }

    private async Task<PreprocessingHistoryPage> AwaitOwnedQueryAsync(
        Task<PreprocessingHistoryPage> operation)
    {
        try
        {
            return await operation.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _activeQueries.Remove(operation);
            }
        }
    }

    private async Task<PreprocessingHistoryRow?> AwaitOwnedQueryAsync(
        Task<PreprocessingHistoryRow?> operation)
    {
        try
        {
            return await operation.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _activeQueries.Remove(operation);
            }
        }
    }

    private async Task<PreprocessingHistoryInboxItemHistory>
        AwaitOwnedQueryAsync(
            Task<PreprocessingHistoryInboxItemHistory> operation)
    {
        try
        {
            return await operation.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _activeQueries.Remove(operation);
            }
        }
    }

    private async Task<PreprocessingHistoryInboxItemPage>
        AwaitOwnedQueryAsync(
            Task<PreprocessingHistoryInboxItemPage> operation)
    {
        try
        {
            return await operation.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _activeQueries.Remove(operation);
            }
        }
    }

    private void ValidatePageSize(int pageSize)
    {
        if (pageSize is < 1 or > PreprocessingHistoryLimits.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageSize));
        }
    }

    private void ValidateCursor(
        PreprocessingHistoryCursor? cursor,
        PreprocessingHistoryState? stateFilter)
    {
        if (cursor is null)
        {
            return;
        }
        if (!string.Equals(
                cursor.ServiceBinding,
                ServiceBinding,
                StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(cursor.StoredJobId)
            || !IsCanonicalJobIdText(cursor.StoredJobId)
            || cursor.StateFilter != stateFilter
            || cursor.Group switch
            {
                PreprocessingHistoryCursorGroup.KnownEnqueueTime =>
                    cursor.NormalizedQueuedAtUtcTicks is not long utcTicks
                    || utcTicks < DateTime.MinValue.Ticks
                    || utcTicks > DateTime.MaxValue.Ticks,
                PreprocessingHistoryCursorGroup.UnknownEnqueueTime =>
                    cursor.NormalizedQueuedAtUtcTicks.HasValue,
                _ => true
            })
        {
            throw new ArgumentException(
                PreprocessingHistoryIssueCode.InvalidCursor,
                nameof(cursor));
        }
    }

    private void ValidateInboxItemPageRequest(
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
        if (!string.Equals(
                cursor.ServiceBinding,
                ServiceBinding,
                StringComparison.Ordinal)
            || cursor.InboxItemId != request.InboxItemId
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

    private static void ValidateRowShape(
        PreprocessingHistoryRow row,
        bool allowDiagnosticRawJobId = false)
    {
        if (row.IssueCodes is null)
        {
            throw new InvalidOperationException(InvalidPageShape);
        }
        if (!IsCanonicalJobIdText(row.StoredJobId))
        {
            if (!allowDiagnosticRawJobId
                || string.IsNullOrWhiteSpace(row.StoredJobId)
                || row.JobId is not null
                || !HasIssue(
                    row,
                    PreprocessingHistoryIssueCode.InvalidJobIdentity))
            {
                throw new InvalidOperationException(
                    InvalidRawJobIdentity);
            }
        }
        else
        {
            bool jobIdentityParsed =
                Guid.TryParseExact(
                    row.StoredJobId,
                    "D",
                    out Guid parsedJobId);
            if (!jobIdentityParsed)
            {
                throw new InvalidOperationException(
                    InvalidRawJobIdentity);
            }
            if (row.JobId is Guid jobId)
            {
                if (jobId == Guid.Empty || jobId != parsedJobId)
                {
                    throw new InvalidOperationException(
                        InvalidPageShape);
                }
            }
            else if (!HasIssue(
                row,
                PreprocessingHistoryIssueCode.InvalidJobIdentity))
            {
                throw new InvalidOperationException(InvalidPageShape);
            }
        }

        if (row.InboxItemId == Guid.Empty)
        {
            throw new InvalidOperationException(InvalidPageShape);
        }
        if (!row.InboxItemId.HasValue
            && !string.IsNullOrWhiteSpace(row.StoredInboxDisplayLabel))
        {
            throw new InvalidOperationException(InvalidPageShape);
        }

        bool knownEnqueueTime =
            row.NormalizedQueuedAtUtcTicks.HasValue;
        if (knownEnqueueTime)
        {
            if (row.QueuedAtUtc is not DateTimeOffset queued
                || queued.UtcDateTime.Ticks
                    != row.NormalizedQueuedAtUtcTicks!.Value
                || string.IsNullOrWhiteSpace(row.StoredQueuedAtUtc))
            {
                throw new InvalidOperationException(InvalidPageShape);
            }
        }
        else
        {
            if (row.QueuedAtUtc.HasValue
                || !HasIssue(
                    row,
                    PreprocessingHistoryIssueCode.InvalidEnqueueTime))
            {
                throw new InvalidOperationException(InvalidPageShape);
            }
        }

        if (row.State == PreprocessingHistoryState.Unknown
            && !HasIssue(
                row,
                PreprocessingHistoryIssueCode.UnknownJobState))
        {
            throw new InvalidOperationException(InvalidPageShape);
        }
        if (row.ProgressPercent is int progress
            && (progress is < 0 or > 100)
            && !HasIssue(
                row,
                PreprocessingHistoryIssueCode.InvalidProgress))
        {
            throw new InvalidOperationException(InvalidPageShape);
        }
        if (row.RetryEligible
            && (row.JobId is null
                || row.InboxItemId is null
                || row.State is not (
                    PreprocessingHistoryState.Failed
                    or PreprocessingHistoryState.Interrupted)
                || row.IsRetryable != true
                || row.IssueCodes.Count != 0))
        {
            throw new InvalidOperationException(InvalidPageShape);
        }
    }

    private static void ValidatePageOrder(
        IReadOnlyList<PreprocessingHistoryRow> rows,
        PreprocessingHistoryCursor? requestedCursor)
    {
        PreprocessingHistoryRow? previous = null;
        foreach (PreprocessingHistoryRow row in rows)
        {
            bool ordered;
            if (previous is null)
            {
                ordered = requestedCursor is null
                    || IsAfterCursor(row, requestedCursor);
            }
            else
            {
                ordered = IsAfterRow(row, previous);
            }
            if (!ordered)
            {
                throw new InvalidOperationException(InvalidPageOrder);
            }
            previous = row;
        }
    }

    private static bool IsAfterCursor(
        PreprocessingHistoryRow row,
        PreprocessingHistoryCursor cursor)
    {
        bool rowKnown = row.NormalizedQueuedAtUtcTicks.HasValue;
        if (cursor.Group
            == PreprocessingHistoryCursorGroup.KnownEnqueueTime)
        {
            if (!rowKnown)
            {
                return true;
            }
            return IsKnownAfterKnown(
                row.NormalizedQueuedAtUtcTicks!.Value,
                row.StoredJobId,
                cursor.NormalizedQueuedAtUtcTicks!.Value,
                cursor.StoredJobId);
        }
        return !rowKnown
            && string.CompareOrdinal(
                row.StoredJobId,
                cursor.StoredJobId) < 0;
    }

    private static bool IsAfterRow(
        PreprocessingHistoryRow current,
        PreprocessingHistoryRow previous)
    {
        bool currentKnown =
            current.NormalizedQueuedAtUtcTicks.HasValue;
        bool previousKnown =
            previous.NormalizedQueuedAtUtcTicks.HasValue;
        if (previousKnown)
        {
            return !currentKnown
                || IsKnownAfterKnown(
                    current.NormalizedQueuedAtUtcTicks!.Value,
                    current.StoredJobId,
                    previous.NormalizedQueuedAtUtcTicks!.Value,
                    previous.StoredJobId);
        }
        return !currentKnown
            && string.CompareOrdinal(
                current.StoredJobId,
                previous.StoredJobId) < 0;
    }

    private static bool IsKnownAfterKnown(
        long currentTicks,
        string currentRawJobId,
        long previousTicks,
        string previousRawJobId) =>
        currentTicks < previousTicks
        || currentTicks == previousTicks
        && string.CompareOrdinal(
            currentRawJobId,
            previousRawJobId) < 0;

    private static void ValidateInboxItemPageOrder(
        IReadOnlyList<PreprocessingHistoryRow> rows,
        PreprocessingHistoryInboxItemCursor? requestedCursor)
    {
        PreprocessingHistoryRow? previous = null;
        foreach (PreprocessingHistoryRow row in rows)
        {
            bool ordered = previous is null
                ? requestedCursor is null
                    || IsAfterInboxItemCursor(row, requestedCursor)
                : IsAfterInboxItemRow(row, previous);
            if (!ordered)
            {
                throw new InvalidOperationException(InvalidPageOrder);
            }
            previous = row;
        }
    }

    private static bool IsAfterInboxItemCursor(
        PreprocessingHistoryRow row,
        PreprocessingHistoryInboxItemCursor cursor)
    {
        if (StoredAttempt(row) != cursor.StoredAttempt)
        {
            return StoredAttempt(row) is int rowAttempt
                && rowAttempt < cursor.StoredAttempt;
        }
        if (cursor.NormalizedQueuedAtUtcTicks is not long cursorTicks)
        {
            return row.NormalizedQueuedAtUtcTicks is null
                && string.CompareOrdinal(
                    row.StoredJobId,
                    cursor.StoredJobId) < 0;
        }
        if (row.NormalizedQueuedAtUtcTicks is not long rowTicks)
        {
            return true;
        }
        return rowTicks < cursorTicks
            || rowTicks == cursorTicks
            && string.CompareOrdinal(
                row.StoredJobId,
                cursor.StoredJobId) < 0;
    }

    private static bool IsAfterInboxItemRow(
        PreprocessingHistoryRow row,
        PreprocessingHistoryRow previous)
    {
        int? rowStoredAttempt = StoredAttempt(row);
        int? previousStoredAttempt = StoredAttempt(previous);
        if (rowStoredAttempt != previousStoredAttempt)
        {
            return rowStoredAttempt is int rowAttempt
                && previousStoredAttempt is int previousAttempt
                && rowAttempt < previousAttempt;
        }
        if (previous.NormalizedQueuedAtUtcTicks is not long previousTicks)
        {
            return row.NormalizedQueuedAtUtcTicks is null
                && string.CompareOrdinal(
                    row.StoredJobId,
                    previous.StoredJobId) < 0;
        }
        if (row.NormalizedQueuedAtUtcTicks is not long rowTicks)
        {
            return true;
        }
        return rowTicks < previousTicks
            || rowTicks == previousTicks
            && string.CompareOrdinal(
                row.StoredJobId,
                previous.StoredJobId) < 0;
    }

    private static int? StoredAttempt(
        PreprocessingHistoryRow row) =>
        row.StoredAttempt ?? (row.Attempt > 0 ? row.Attempt : null);

    private static bool HasIssue(
        PreprocessingHistoryRow row,
        string code) =>
        row.IssueCodes.Contains(code, StringComparer.Ordinal);

    private static bool IsCanonicalJobIdText(string value) =>
        Guid.TryParseExact(value, "D", out Guid parsed)
        && parsed != Guid.Empty;

    private void RecordCloseFailure(string code)
    {
        lock (_sync)
        {
            _firstCloseFailureCode ??= code;
        }
    }

    private string? FirstCloseFailureCode
    {
        get
        {
            lock (_sync)
            {
                return _firstCloseFailureCode;
            }
        }
    }

    private void ClearCompletedStoreCloseTask(
        Task<PreprocessingHistoryCloseObservation> task)
    {
        if (!task.IsCompleted)
        {
            return;
        }
        lock (_sync)
        {
            if (ReferenceEquals(_storeCloseTask, task))
            {
                _storeCloseTask = null;
            }
        }
    }

    private PreprocessingHistoryCloseObservation Unconfirmed(
        string code,
        IReadOnlyList<string> resources) =>
        new(
            Confirmed: false,
            code,
            ConfirmResources(resources),
            FirstCloseFailureCode);

    private static IReadOnlyList<string> ConfirmResources(
        IReadOnlyList<string>? resources) =>
        resources is null
            ? []
            : Array.AsReadOnly(
                resources.Distinct(StringComparer.Ordinal).ToArray());

    private static IReadOnlyList<string> Append(
        IReadOnlyList<string>? resources,
        string value) =>
        ConfirmResources(
            (resources ?? []).Append(value).ToArray());
}
