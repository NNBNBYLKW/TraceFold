using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Search;

namespace TraceFold.Media.Application.Interop;

/// <summary>Inert application handler. Does not discover a Host, acquire a root or open a database.</summary>
public sealed class InteropQueryHandler : IAsyncDisposable
{
    private readonly IInteropReadSessionProvider _sessions;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<PendingClose> _pending = [];
    private volatile bool _closing;

    public InteropQueryHandler(IInteropReadSessionProvider sessions, TimeProvider? timeProvider = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<InteropResponse> HandleAsync(InteropRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_closing) return InteropResponse.Failure(request.RequestId, InteropErrorCode.Closing);
        if (!await _gate.WaitAsync(0, CancellationToken.None))
            return InteropResponse.Failure(request.RequestId, InteropErrorCode.Busy);
        IInteropReadSession? session = null;
        Exception? primary = null;
        InteropResponse response;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        deadline.CancelAfter(InteropProtocol.RequestTimeout);
        try
        {
            if (_closing) throw new InteropException(InteropErrorCode.Closing);
            // Unknown cleanup blocks further acquisitions until that exact use is closed.
            if (_pending.Count != 0) throw new InteropException(InteropErrorCode.CloseUnknown);
            InteropWireCodec.ValidateRequest(request);
            deadline.Token.ThrowIfCancellationRequested();
            session = await _sessions.AcquireAsync(request, deadline.Token)
                ?? throw new InteropException(InteropErrorCode.Unavailable);
            using var active = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, session.Lifetime);
            CheckSession(session, request, active.Token);
            if (request.Method == InteropProtocol.ContextGet)
            {
                InteropContext context = session.Context;
                // Export a fixed capability snapshot, not a provider-owned mutable collection.
                response = new(InteropProtocol.Version, request.RequestId, Context: context with
                { ReadCapabilities = Array.AsReadOnly(new[] { InteropProtocol.ContextGet, InteropProtocol.SearchQuery }) });
            }
            else if (request.Method == InteropProtocol.ProcessingJobGet)
            {
                IPreprocessingHistoryService history =
                    session.ProcessingHistory
                    ?? throw new InteropException(
                        InteropErrorCode.Unavailable);
                Guid jobId = request.JobId
                    ?? throw new InteropException(
                        InteropErrorCode.InvalidRequest);
                PreprocessingHistoryRow? row =
                    await history.FindByJobIdAsync(
                        jobId,
                        active.Token);
                CheckSession(session, request, active.Token);
                if (row is not null && row.JobId != jobId)
                {
                    throw new InteropException(
                        InteropErrorCode.QueryFailed);
                }
                response = new(
                    InteropProtocol.Version,
                    request.RequestId,
                    ProcessingJob: ProjectProcessingJob(
                        row,
                        active.Token));
            }
            else if (request.Method == InteropProtocol.SoftwareImportsRecent)
            {
                IRecentSoftwareImportService imports =
                    session.RecentSoftwareImports
                    ?? throw new InteropException(
                        InteropErrorCode.Unavailable);
                RecentSoftwareImportSnapshot snapshot =
                    await imports.ReadRecentAsync(active.Token);
                CheckSession(session, request, active.Token);
                response = new(
                    InteropProtocol.Version,
                    request.RequestId,
                    SoftwareImports: ProjectSoftwareImports(
                        snapshot,
                        request.Limit
                            ?? InteropProtocol.MaximumSoftwareImportRows,
                        request.Token,
                        active.Token));
            }
            else
            {
                UnifiedSearchResult result = await session.SearchService.SubmitAsync(request.Query, active.Token);
                CheckSession(session, request, active.Token);
                response = new(InteropProtocol.Version, request.RequestId,
                    Search: Project(result, request.Limit ?? 20, request.Token, active.Token));
            }
            CheckSession(session, request, active.Token);
            InteropWireCodec.ValidateResponse(response);
            // Enforce the encoded response bound before relinquishing the owned request use.
            byte[] encoded = InteropWireCodec.EncodeResponse(response);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(encoded);
        }
        catch (Exception error)
        {
            primary = error;
            string code = error is InteropException typed && InteropWireCodec.IsErrorCode(typed.Code) ? typed.Code
                : error is OperationCanceledException ? CancellationCode(
                    session,
                    cancellationToken,
                    deadline)
                : InteropErrorCode.QueryFailed;
            response = InteropResponse.Failure(request.RequestId, code);
        }
        try
        {
            if (session is not null)
            {
                try { await session.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    _pending.Add(new(session, primary, cleanup));
                    response = InteropResponse.Failure(request.RequestId,
                        response.Error?.Code ?? InteropErrorCode.CloseUnknown, cleanupUnknown: true);
                }
            }
            return response;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Seal, join the actual request, then retry the same uncertain resources. No timeout abandon.</summary>
    public async ValueTask DisposeAsync()
    {
        _closing = true;
        Exception? cancellationFailure = null;
        try { await _shutdown.CancelAsync(); }
        catch (Exception error) { cancellationFailure = error; }
        await _gate.WaitAsync();
        try
        {
            foreach (PendingClose pending in _pending.ToArray())
            {
                try { await pending.Session.DisposeAsync(); _pending.Remove(pending); }
                catch (Exception cleanup) { pending.CleanupFailures.Add(cleanup); }
            }
            if (_pending.Count != 0) throw new InteropException(InteropErrorCode.CloseUnknown);
            if (cancellationFailure is not null) throw new InteropException(InteropErrorCode.CloseUnknown);
        }
        finally { _gate.Release(); }
    }

    private void CheckSession(IInteropReadSession session, InteropRequest request, CancellationToken token)
    {
        session.EnsureActive();
        // CancelAsync may not have propagated through linked-token callbacks yet.
        // Sealing the handler itself already forbids publishing a late success.
        if (_closing) throw new InteropException(InteropErrorCode.Closing);
        token.ThrowIfCancellationRequested();
        InteropContext context = session.Context;
        if (context.InstanceId != request.InstanceId) throw new InteropException(InteropErrorCode.WrongInstance);
        if (context.SpaceId != request.SpaceId) throw new InteropException(InteropErrorCode.WrongSpace);
        if (context.SessionId != request.SessionId) throw new InteropException(InteropErrorCode.Revoked);
        DateTimeOffset now = _time.GetUtcNow();
        if (context.ExpiresAtUtc <= now) throw new InteropException(InteropErrorCode.Expired);
        if (context.ExpiresAtUtc - now > InteropProtocol.MaximumGrantLifetime)
            throw new InteropException(InteropErrorCode.Unauthorized);
        InteropWireCodec.ValidateResponse(new(InteropProtocol.Version, request.RequestId, Context: context));
        if (context.ApplicationVersion.Contains(request.Token, StringComparison.Ordinal))
            throw new InteropException(InteropErrorCode.Unavailable);
    }

    private string CancellationCode(
        IInteropReadSession? session,
        CancellationToken caller,
        CancellationTokenSource deadline)
    {
        if (caller.IsCancellationRequested)
            return InteropErrorCode.Cancelled;
        if (session is not null)
        {
            try
            {
                session.EnsureActive();
            }
            catch (InteropException exception)
                when (InteropWireCodec.IsErrorCode(exception.Code))
            {
                return exception.Code;
            }
            catch (OperationCanceledException)
            {
                // The linked deadline remains the fallback when the session
                // cannot distinguish its own cancellation cause.
            }
        }
        if (_shutdown.IsCancellationRequested)
            return InteropErrorCode.Closing;
        return deadline.IsCancellationRequested
            ? InteropErrorCode.TimedOut
            : InteropErrorCode.Closing;
    }

    private static InteropSearchResult Project(UnifiedSearchResult result, int limit, string secret, CancellationToken token)
    {
        if (result is null || result.Groups is null || result.Groups.Count != 5 || !Enum.IsDefined(result.Status))
            throw new InteropException(InteropErrorCode.QueryFailed);
        var groups = new List<InteropSearchGroup>(5);
        var seen = new HashSet<UnifiedSearchGroupKind>();
        foreach (UnifiedSearchGroupResult group in result.Groups)
        {
            token.ThrowIfCancellationRequested();
            if (group is null || !Enum.IsDefined(group.Kind) || !Enum.IsDefined(group.Status) || !seen.Add(group.Kind)
                || group.Items is null || group.Items.Count > UnifiedSearchLimits.MaximumResultsPerGroup)
                throw new InteropException(InteropErrorCode.QueryFailed);
            bool succeeded = group.Status == UnifiedSearchGroupStatus.Succeeded;
            if (!succeeded && (group.Items.Count != 0 || group.HasMore is not null))
                throw new InteropException(InteropErrorCode.QueryFailed);
            var items = new List<InteropSearchItem>(Math.Min(limit, group.Items.Count));
            var ids = new HashSet<Guid>();
            for (int index = 0; index < Math.Min(limit, group.Items.Count); index++)
            {
                token.ThrowIfCancellationRequested();
                UnifiedSearchItem item = group.Items[index];
                if (item is null || item.Group != group.Kind || item.Id == Guid.Empty || !ids.Add(item.Id)
                    || item.MetadataVersion < 0 || item.DisplayName is null
                    || (group.Kind is UnifiedSearchGroupKind.Authors or UnifiedSearchGroupKind.Series or UnifiedSearchGroupKind.Tags
                        && item.MetadataVersion is not null)) throw new InteropException(InteropErrorCode.QueryFailed);
                string name = item.DisplayName;
                bool truncated = name.Length > InteropProtocol.MaximumDisplayNameLength;
                if (truncated)
                {
                    int length = InteropProtocol.MaximumDisplayNameLength;
                    if (char.IsHighSurrogate(name[length - 1])) length--;
                    name = name[..length];
                }
                name = name.Replace(secret, "[redacted]", StringComparison.Ordinal);
                items.Add(new(group.Kind.ToString(), item.Id, name, item.MetadataVersion, item.MediaKind?.ToString(),
                    item.Availability?.ToString(), item.InboxState?.ToString(), item.TaxonomyKind?.ToString(),
                    item.ReferenceCount, item.EntryKind?.ToString(), truncated));
            }
            groups.Add(new(group.Kind.ToString(), group.Status.ToString(), items.AsReadOnly(), group.HasMore,
                SearchCode(group.ErrorCode), succeeded && group.Items.Count > limit));
        }
        return new(result.Status.ToString(), groups.AsReadOnly(), SearchCode(result.ErrorCode), limit,
            groups.Any(group => group.ProjectionTruncated || group.Items.Any(item => item.DisplayNameTruncated)));
    }

    private static string? SearchCode(string? code) => code switch
    {
        null => null,
        UnifiedSearchErrorCode.TextTooLong or UnifiedSearchErrorCode.InvalidText or UnifiedSearchErrorCode.LibraryFailed
            or UnifiedSearchErrorCode.InboxFailed or UnifiedSearchErrorCode.AuthorsFailed or UnifiedSearchErrorCode.SeriesFailed
            or UnifiedSearchErrorCode.TagsFailed => code,
        _ => throw new InteropException(InteropErrorCode.QueryFailed),
    };

    private static InteropSoftwareImportResult ProjectSoftwareImports(
        RecentSoftwareImportSnapshot snapshot,
        int limit,
        string secret,
        CancellationToken token)
    {
        if (snapshot is null
            || snapshot.Rows is null
            || snapshot.Rows.Count
                > RecentSoftwareImportConstants.MaximumRows)
        {
            throw new InteropException(InteropErrorCode.QueryFailed);
        }

        var rows = new List<InteropSoftwareImportRow>(
            Math.Min(limit, snapshot.Rows.Count));
        for (int index = 0;
             index < Math.Min(limit, snapshot.Rows.Count);
             index++)
        {
            token.ThrowIfCancellationRequested();
            RecentSoftwareImportRow row = snapshot.Rows[index];
            if (row is null
                || !Enum.IsDefined(row.ResultState)
                || (row.ImportOperationId is Guid importId
                    && importId == Guid.Empty)
                || (row.PackageId is Guid packageId
                    && packageId == Guid.Empty)
                || (row.NavigableLibraryAssetId is Guid assetId
                    && assetId == Guid.Empty)
                || row.IssueCodes is null
                || row.IssueCodes.Count
                    > InteropProtocol.MaximumSoftwareImportIssueCount)
            {
                throw new InteropException(InteropErrorCode.QueryFailed);
            }

            var issues = new List<string>(row.IssueCodes.Count);
            var seenIssues = new HashSet<string>(StringComparer.Ordinal);
            foreach (string issue in row.IssueCodes)
            {
                if (string.IsNullOrWhiteSpace(issue)
                    || issue.Length
                        > InteropProtocol
                            .MaximumSoftwareImportCodeLength)
                {
                    throw new InteropException(
                        InteropErrorCode.QueryFailed);
                }
                string projectedIssue = issue.Replace(
                    secret,
                    "[redacted]",
                    StringComparison.Ordinal);
                if (!seenIssues.Add(projectedIssue))
                {
                    throw new InteropException(
                        InteropErrorCode.QueryFailed);
                }
                issues.Add(projectedIssue);
            }

            string? name = ProjectText(
                row.RegisteredDisplayName,
                InteropProtocol.MaximumDisplayNameLength,
                secret,
                out bool displayNameTruncated);
            string? errorCode = ProjectText(
                row.ErrorCode,
                InteropProtocol.MaximumSoftwareImportCodeLength,
                secret,
                out bool errorCodeTruncated);
            rows.Add(new(
                row.ImportOperationId,
                row.PackageId,
                row.NavigableLibraryAssetId,
                row.CreatedAtUtc,
                row.CommittedAtUtc,
                row.ResultState.ToString(),
                errorCode,
                issues.AsReadOnly(),
                name,
                displayNameTruncated,
                errorCodeTruncated));
        }

        bool truncated = snapshot.Rows.Count > limit;
        return new(
            rows.AsReadOnly(),
            snapshot.HasMore || truncated,
            limit,
            truncated);
    }

    private static InteropProcessingJobResult ProjectProcessingJob(
        PreprocessingHistoryRow? row,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (row is null)
            return new(
                InteropProcessingJobResult.NotFound,
                Job: null);
        if (row.JobId is not Guid jobId
            || jobId == Guid.Empty)
        {
            throw new InteropException(
                InteropErrorCode.QueryFailed);
        }

        return new(
            InteropProcessingJobResult.Found,
            new(
                jobId,
                Enum.IsDefined(row.State)
                    ? row.State.ToString()
                    : PreprocessingHistoryState.Unknown.ToString(),
                row.Attempt >= 0 ? row.Attempt : null,
                row.ProgressPercent is >= 0 and <= 100
                    ? row.ProgressPercent
                    : null));
    }

    private static string? ProjectText(
        string? value,
        int maximumLength,
        string secret,
        out bool truncated)
    {
        truncated = false;
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string projected = value.Replace(
            secret,
            "[redacted]",
            StringComparison.Ordinal);
        if (projected.Length <= maximumLength)
            return projected;
        int length = maximumLength;
        if (char.IsHighSurrogate(projected[length - 1]))
            length--;
        truncated = true;
        return projected[..length];
    }

    private sealed class PendingClose(IInteropReadSession session, Exception? primary, Exception cleanup)
    {
        public IInteropReadSession Session { get; } = session;
        public Exception? Primary { get; } = primary;
        public List<Exception> CleanupFailures { get; } = [cleanup];
    }
}
