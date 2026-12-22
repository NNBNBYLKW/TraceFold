using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using Xunit;

namespace TraceFold.Media.Application.Tests.Interop;

/// <summary>Memory authority substitutes are not a genuine Host/managed lease or OS grant.</summary>
public sealed class InteropQueryHandlerTests
{
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Context_exports_exact_binding_and_only_read_capabilities_without_querying()
    {
        var session = new Session();
        var provider = new Provider(session);
        await using var handler = new InteropQueryHandler(provider, new Clock());
        Assert.Equal(0, provider.Acquisitions);
        InteropResponse response = await handler.HandleAsync(Request(InteropProtocol.ContextGet), CancellationToken.None);
        Assert.Null(response.Error);
        Assert.Equal(session.Context.SpaceId, response.Context!.SpaceId);
        Assert.Equal(new[] { "context.get", "search.query" }, response.Context.ReadCapabilities);
        Assert.Equal(0, session.Search.Calls);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task Search_uses_same_session_service_and_preserves_original_hasmore_and_partial_failures()
    {
        var session = new Session();
        session.Search.Result = SearchResult();
        await using var handler = new InteropQueryHandler(new Provider(session), new Clock());
        InteropResponse response = await handler.HandleAsync(Request(), CancellationToken.None);
        Assert.Null(response.Error);
        Assert.Equal(1, session.Search.Calls);
        Assert.Equal("needle", session.Search.Query);
        Assert.Equal("PartiallyFailed", response.Search!.Status);
        InteropSearchGroup library = response.Search.Groups.Single(group => group.Kind == "Library");
        Assert.Single(library.Items);
        Assert.Equal(1, library.Items[0].MetadataVersion);
        Assert.False(library.HasMore);
        Assert.True(library.ProjectionTruncated);
        Assert.True(response.Search.ProjectionTruncated);
        InteropSearchGroup inbox = response.Search.Groups.Single(group => group.Kind == "Inbox");
        Assert.Equal("Failed", inbox.Status);
        Assert.Null(inbox.HasMore);
        Assert.Equal(UnifiedSearchErrorCode.InboxFailed, inbox.ErrorCode);
        Assert.Null(response.Search.Groups.Single(group => group.Kind == "Tags").Items.Single().MetadataVersion);
    }

    [Fact]
    public async Task Software_imports_use_the_same_session_service_and_preserve_four_states()
    {
        var session = new Session
        {
            RecentSoftwareImports = new RecentImports()
        };
        var recent = (RecentImports)session.RecentSoftwareImports;
        recent.Snapshot = new(
            [
                RecentRow(
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    "Committed and confirmed",
                    SoftwareSourceCleanupState.Declined,
                    SoftwarePackageSourceKind.Directory),
                RecentRow(
                    RecentSoftwareImportResultState.NonTerminal,
                    "Nonterminal"),
                RecentRow(
                    RecentSoftwareImportResultState.Blocked,
                    "Blocked"),
                RecentRow(
                    RecentSoftwareImportResultState.Unconfirmed,
                    "Unconfirmed")
            ],
            HasMore: true);
        await using var handler = new InteropQueryHandler(
            new Provider(session),
            new Clock());

        InteropResponse response = await handler.HandleAsync(
            Request(InteropProtocol.SoftwareImportsRecent, limit: 4),
            CancellationToken.None);

        Assert.Null(response.Error);
        Assert.Equal(1, recent.Calls);
        InteropSoftwareImportResult imports =
            Assert.IsType<InteropSoftwareImportResult>(
                response.SoftwareImports);
        Assert.Equal(4, imports.ProjectionLimit);
        Assert.True(imports.HasMore);
        Assert.False(imports.ProjectionTruncated);
        Assert.Equal(4, imports.Rows.Count);
        Assert.Equal(
            [
                "CommittedConfirmed",
                "NonTerminal",
                "Blocked",
                "Unconfirmed"
            ],
            imports.Rows.Select(row => row.ResultState));
        string wire = System.Text.Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(
            "sourceCleanupState",
            wire,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "sourceKind",
            wire,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            nameof(SoftwareSourceCleanupState.Declined),
            wire,
            StringComparison.OrdinalIgnoreCase);
        Assert.Same(
            recent,
            session.RecentSoftwareImports);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task Software_imports_apply_the_requested_limit_and_no_rows_succeed()
    {
        var session = new Session
        {
            RecentSoftwareImports = new RecentImports
            {
                Snapshot = new(
                    [
                        RecentRow(
                            RecentSoftwareImportResultState
                                .CommittedConfirmed,
                            "Committed and confirmed"),
                        RecentRow(
                            RecentSoftwareImportResultState.NonTerminal,
                            "Nonterminal"),
                        RecentRow(
                            RecentSoftwareImportResultState.Blocked,
                            "Blocked"),
                        RecentRow(
                            RecentSoftwareImportResultState.Unconfirmed,
                            "Unconfirmed")
                    ],
                    HasMore: false)
            }
        };
        await using var handler = new InteropQueryHandler(
            new Provider(session),
            new Clock());

        InteropResponse limited = await handler.HandleAsync(
            Request(InteropProtocol.SoftwareImportsRecent, limit: 3),
            CancellationToken.None);
        InteropSoftwareImportResult limitedRows =
            Assert.IsType<InteropSoftwareImportResult>(
                limited.SoftwareImports);
        Assert.Equal(3, limitedRows.Rows.Count);
        Assert.True(limitedRows.HasMore);
        Assert.True(limitedRows.ProjectionTruncated);

        var emptySession = new Session
        {
            RecentSoftwareImports = new RecentImports()
        };
        await using var emptyHandler = new InteropQueryHandler(
            new Provider(emptySession),
            new Clock());
        InteropResponse empty = await emptyHandler.HandleAsync(
            Request(InteropProtocol.SoftwareImportsRecent, limit: 20),
            CancellationToken.None);
        InteropSoftwareImportResult emptyRows =
            Assert.IsType<InteropSoftwareImportResult>(
                empty.SoftwareImports);
        Assert.Empty(emptyRows.Rows);
        Assert.False(emptyRows.HasMore);
        Assert.False(emptyRows.ProjectionTruncated);
    }

    [Fact]
    public async Task Software_imports_unavailable_does_not_query_or_echo_token()
    {
        var session = new Session();
        await using var handler = new InteropQueryHandler(
            new Provider(session),
            new Clock());

        InteropResponse response = await handler.HandleAsync(
            Request(InteropProtocol.SoftwareImportsRecent, limit: 20),
            CancellationToken.None);

        Assert.Equal(
            InteropErrorCode.Unavailable,
            response.Error?.Code);
        Assert.Null(response.SoftwareImports);
        string json = System.Text.Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(
            Token,
            json,
            StringComparison.Ordinal);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task Processing_job_lookup_uses_exact_id_and_exports_only_bounded_facts()
    {
        Guid jobId = Guid.Parse(
            "83AFC0DE-1111-4222-8333-ABCDEF123456");
        var history = new History
        {
            Row = ProcessingRow(jobId)
        };
        var session = new Session
        {
            ProcessingHistory = history
        };
        await using var handler = new InteropQueryHandler(
            new Provider(session),
            new Clock());

        InteropResponse response = await handler.HandleAsync(
            Request(InteropProtocol.ProcessingJobGet),
            CancellationToken.None);

        Assert.Null(response.Error);
        Assert.Equal(1, history.Calls);
        Assert.Equal(jobId, history.RequestedJobId);
        InteropProcessingJobResult result =
            Assert.IsType<InteropProcessingJobResult>(
                response.ProcessingJob);
        Assert.Equal(InteropProcessingJobResult.Found, result.Status);
        InteropProcessingJob job =
            Assert.IsType<InteropProcessingJob>(result.Job);
        Assert.Equal(jobId, job.JobId);
        Assert.Equal("Failed", job.State);
        Assert.Equal(2, job.Attempt);
        Assert.Equal(61, job.ProgressPercent);

        string wire = System.Text.Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(
            "secret-media.mp4",
            wire,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "secret-output.mp4",
            wire,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "raw persisted exception",
            wire,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "secret-media.mp4",
            wire,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            @"C:\private\secret.mp4",
            wire,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "short-error-text",
            wire,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "\"currentStepKey\"",
            wire,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "\"errorCode\"",
            wire,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "\"issueCodes\"",
            wire,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task Processing_job_lookup_distinguishes_not_found_and_unavailable()
    {
        var history = new History();
        var session = new Session
        {
            ProcessingHistory = history
        };
        await using var foundHandler = new InteropQueryHandler(
            new Provider(session),
            new Clock());
        InteropResponse notFound = await foundHandler.HandleAsync(
            Request(InteropProtocol.ProcessingJobGet),
            CancellationToken.None);

        Assert.Null(notFound.Error);
        Assert.Equal(
            InteropProcessingJobResult.NotFound,
            notFound.ProcessingJob?.Status);
        Assert.Null(notFound.ProcessingJob?.Job);
        Assert.Equal(1, history.Calls);

        var unavailableSession = new Session();
        await using var unavailableHandler =
            new InteropQueryHandler(
                new Provider(unavailableSession),
                new Clock());
        InteropResponse unavailable =
            await unavailableHandler.HandleAsync(
                Request(InteropProtocol.ProcessingJobGet),
                CancellationToken.None);

        Assert.Equal(
            InteropErrorCode.Unavailable,
            unavailable.Error?.Code);
        Assert.Null(unavailable.ProcessingJob);
    }

    [Fact]
    public async Task Processing_job_wrong_space_does_not_query_and_revocation_discards_late_result()
    {
        var history = new History
        {
            Row = ProcessingRow(
                JobId)
        };
        var session = new Session
        {
            ProcessingHistory = history,
            Context = new Session().Context with
            {
                SpaceId =
                    Guid.Parse(
                        "99999999-9999-9999-9999-999999999999")
            }
        };
        await using var wrongSpaceHandler =
            new InteropQueryHandler(
                new Provider(session),
                new Clock());
        InteropResponse wrongSpace =
            await wrongSpaceHandler.HandleAsync(
                Request(InteropProtocol.ProcessingJobGet),
                CancellationToken.None);
        Assert.Equal(
            InteropErrorCode.WrongSpace,
            wrongSpace.Error?.Code);
        Assert.Equal(0, history.Calls);

        var lateHistory = new History();
        var release = new TaskCompletionSource<PreprocessingHistoryRow?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lateHistory.Run = _ => release.Task;
        var lateSession = new Session
        {
            ProcessingHistory = lateHistory
        };
        await using var lateHandler = new InteropQueryHandler(
            new Provider(lateSession),
            new Clock());
        Task<InteropResponse> request = lateHandler.HandleAsync(
            Request(InteropProtocol.ProcessingJobGet),
            CancellationToken.None);
        await lateHistory.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        lateSession.ActiveFailure =
            new InteropException(InteropErrorCode.Revoked);
        lateSession.Revoke.Cancel();
        release.SetResult(ProcessingRow(JobId));
        InteropResponse revoked = await request;

        Assert.Equal(
            InteropErrorCode.Revoked,
            revoked.Error?.Code);
        Assert.Null(revoked.ProcessingJob);
        Assert.Equal(1, lateSession.Closes);
    }

    [Theory]
    [InlineData("space", InteropErrorCode.WrongSpace)]
    [InlineData("instance", InteropErrorCode.WrongInstance)]
    [InlineData("session", InteropErrorCode.Revoked)]
    [InlineData("expired", InteropErrorCode.Expired)]
    [InlineData("legacy", InteropErrorCode.Unavailable)]
    public async Task Invalid_current_authority_never_queries_a_fallback_database(string fault, string expected)
    {
        var session = new Session();
        var provider = new Provider(session);
        session.Context = fault switch
        {
            "space" => session.Context with { SpaceId = Guid.Parse("99999999-9999-9999-9999-999999999999") },
            "instance" => session.Context with { InstanceId = Guid.Parse("99999999-9999-9999-9999-999999999999") },
            "session" => session.Context with { SessionId = Guid.Parse("99999999-9999-9999-9999-999999999999") },
            "expired" => session.Context with { ExpiresAtUtc = Now },
            _ => session.Context,
        };
        if (fault == "legacy") provider.Failure = new InteropException(InteropErrorCode.Unavailable);
        await using var handler = new InteropQueryHandler(provider, new Clock());
        InteropResponse response = await handler.HandleAsync(Request(), CancellationToken.None);
        Assert.Equal(expected, response.Error!.Code);
        Assert.Equal(0, session.Search.Calls);
        Assert.Equal(fault == "legacy" ? 0 : 1, session.Closes);
    }

    [Fact]
    public async Task Revocation_while_search_is_awaited_discards_late_results_and_closes_exact_use()
    {
        var session = new Session();
        var release = new TaskCompletionSource<UnifiedSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Search.Run = _ => release.Task;
        await using var handler = new InteropQueryHandler(new Provider(session), new Clock());
        Task<InteropResponse> request = handler.HandleAsync(Request(), CancellationToken.None);
        session.ActiveFailure = new InteropException(InteropErrorCode.Revoked);
        session.Revoke.Cancel();
        release.SetResult(SearchResult());
        InteropResponse response = await request;
        Assert.Equal(InteropErrorCode.Revoked, response.Error!.Code);
        Assert.Null(response.Search);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task Real_primary_failure_is_not_relabelled_cancel_and_unknown_cleanup_retains_same_session()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new Session { CloseFailure = new OperationCanceledException("cleanup") };
        session.Search.Run = _ =>
        {
            cancellation.Cancel();
            throw new InvalidOperationException(Token);
        };
        var provider = new Provider(session);
        var handler = new InteropQueryHandler(provider, new Clock());
        InteropResponse response = await handler.HandleAsync(Request(), cancellation.Token);
        Assert.Equal(InteropErrorCode.QueryFailed, response.Error!.Code);
        Assert.True(response.Error.CleanupUnknown);
        Assert.DoesNotContain(Token, System.Text.Encoding.UTF8.GetString(InteropWireCodec.EncodeResponse(response)), StringComparison.Ordinal);
        InteropResponse blocked = await handler.HandleAsync(Request(), CancellationToken.None);
        Assert.Equal(InteropErrorCode.CloseUnknown, blocked.Error!.Code);
        Assert.Equal(1, provider.Acquisitions);
        await Assert.ThrowsAsync<InteropException>(() => handler.DisposeAsync().AsTask());
        Assert.Equal(2, session.Closes);
        session.CloseFailure = null;
        await handler.DisposeAsync();
        Assert.Equal(3, session.Closes);
    }

    [Fact]
    public async Task Closing_and_busy_are_bounded_but_real_drain_waits_for_actual_search_completion()
    {
        var session = new Session();
        var release = new TaskCompletionSource<UnifiedSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Search.Run = _ => release.Task; // Deliberately ignores cancellation until its real completion.
        var provider = new Provider(session);
        var handler = new InteropQueryHandler(provider, new Clock());
        Task<InteropResponse> request = handler.HandleAsync(Request(), CancellationToken.None);
        Assert.Equal(InteropErrorCode.Busy, (await handler.HandleAsync(Request(), CancellationToken.None)).Error!.Code);
        Task closing = handler.DisposeAsync().AsTask();
        Assert.False(closing.IsCompleted);
        Assert.Equal(0, session.Closes);
        Assert.Equal(InteropErrorCode.Closing,
            (await handler.HandleAsync(Request(), CancellationToken.None)).Error!.Code);
        Assert.Equal(1, provider.Acquisitions);
        release.SetResult(SearchResult());
        Assert.Equal(InteropErrorCode.Closing, (await request).Error!.Code);
        await closing;
        Assert.Equal(1, session.Closes);
        Assert.Equal(1, provider.Acquisitions);
    }

    [Fact]
    public async Task Secret_in_stored_display_name_is_not_echoed_and_long_name_is_explicitly_truncated()
    {
        var session = new Session();
        UnifiedSearchResult result = SearchResult();
        session.Search.Result = result with { Groups = result.Groups.Select(group => group.Kind != UnifiedSearchGroupKind.Library
            ? group : group with { Items = [new(group.Kind, Guid.Parse("55555555-5555-5555-5555-555555555555"),
                Token + new string('x', 1000), 1)] }).ToArray() };
        await using var handler = new InteropQueryHandler(new Provider(session), new Clock());
        InteropResponse response = await handler.HandleAsync(Request(), CancellationToken.None);
        Assert.Null(response.Error);
        InteropSearchItem item = response.Search!.Groups[0].Items.Single();
        Assert.True(item.DisplayNameTruncated);
        Assert.True(item.DisplayName.Length <= InteropProtocol.MaximumDisplayNameLength);
        Assert.DoesNotContain(Token, item.DisplayName, StringComparison.Ordinal);
    }

    private static InteropRequest Request(
        string method = InteropProtocol.SearchQuery,
        int limit = 1) => new()
    {
        RequestId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        InstanceId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        SpaceId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        Method = method, Token = Token,
        Query = method == InteropProtocol.SearchQuery
            ? "needle"
            : null,
        Limit = method is (
            InteropProtocol.SearchQuery
            or InteropProtocol.SoftwareImportsRecent)
                ? limit
                : null,
        JobId = method == InteropProtocol.ProcessingJobGet
            ? JobId
            : null,
    };

    private static readonly Guid JobId =
        Guid.Parse("83AFC0DE-1111-4222-8333-ABCDEF123456");

    private static PreprocessingHistoryRow ProcessingRow(Guid jobId) =>
        new(
            jobId,
            jobId.ToString("D").ToUpperInvariant(),
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            "secret-media.mp4",
            PreprocessingHistoryState.Failed,
            2,
            "secret-media.mp4",
            61,
            @"C:\private\secret.mp4",
            true,
            "2026-10-30 11:59:00+00:00",
            Now.AddMinutes(-1).UtcTicks,
            Now.AddMinutes(-1),
            Now.AddSeconds(-30),
            Now,
            new PreprocessingHistoryOutput(
                "secret-output.mp4",
                10,
                "2026-10-30 12:00:00+00:00",
                Now,
                new string('A', 64),
                1,
                HasVideo: true,
                HasAudio: true,
                IsValid: false),
            ["short-error-text"])
        {
            RetryEligible = false
        };

    private static RecentSoftwareImportRow RecentRow(
        RecentSoftwareImportResultState state,
        string name,
        SoftwareSourceCleanupState sourceCleanupState =
            SoftwareSourceCleanupState.Kept,
        SoftwarePackageSourceKind sourceKind =
            SoftwarePackageSourceKind.Directory) =>
        new(
            Guid.NewGuid().ToString("D"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Now,
            state == RecentSoftwareImportResultState.CommittedConfirmed
                ? Now.AddMinutes(1)
                : null,
            state switch
            {
                RecentSoftwareImportResultState.CommittedConfirmed =>
                    SoftwareImportState.Committed,
                RecentSoftwareImportResultState.Blocked =>
                    SoftwareImportState.Blocked,
                RecentSoftwareImportResultState.NonTerminal =>
                    SoftwareImportState.Prepared,
                _ => SoftwareImportState.Committed
            },
            state switch
            {
                RecentSoftwareImportResultState.CommittedConfirmed =>
                    SoftwareImportCommitKnowledge.Confirmed,
                RecentSoftwareImportResultState.Blocked =>
                    SoftwareImportCommitKnowledge.NotAttempted,
                RecentSoftwareImportResultState.NonTerminal =>
                    SoftwareImportCommitKnowledge.NotAttempted,
                _ => SoftwareImportCommitKnowledge.Unknown
            },
            state,
            null,
            [],
            name,
            Guid.Parse("33333333-3333-3333-3333-333333333333"))
        {
            SourceCleanupState = sourceCleanupState,
            SourceKind = sourceKind
        };

    private static UnifiedSearchResult SearchResult() => new("needle", UnifiedSearchStatus.PartiallyFailed,
        Enum.GetValues<UnifiedSearchGroupKind>().Select(kind => kind switch
        {
            UnifiedSearchGroupKind.Library => new UnifiedSearchGroupResult(kind, UnifiedSearchGroupStatus.Succeeded,
                [new(kind, Guid.Parse("55555555-5555-5555-5555-555555555555"), "first", 1),
                 new(kind, Guid.Parse("66666666-6666-6666-6666-666666666666"), "second", 2)], false, null),
            UnifiedSearchGroupKind.Inbox => new(kind, UnifiedSearchGroupStatus.Failed, [], null, UnifiedSearchErrorCode.InboxFailed),
            UnifiedSearchGroupKind.Tags => new(kind, UnifiedSearchGroupStatus.Succeeded,
                [new(kind, Guid.Parse("77777777-7777-7777-7777-777777777777"), "tag", null)], true, null),
            _ => new(kind, UnifiedSearchGroupStatus.NotRequested, [], null, null),
        }).ToArray(), null);

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    private sealed class Provider(Session session) : IInteropReadSessionProvider
    {
        public int Acquisitions { get; private set; }
        public Exception? Failure { get; set; }
        public ValueTask<IInteropReadSession> AcquireAsync(InteropRequest request, CancellationToken cancellationToken)
        {
            Acquisitions++;
            if (Failure is not null) throw Failure;
            return ValueTask.FromResult<IInteropReadSession>(session);
        }
    }

    private sealed class Session : IInteropReadSession
    {
        public InteropContext Context { get; set; } = new(1, "fixture-version",
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Guid.Parse("44444444-4444-4444-4444-444444444444"), Now.AddMinutes(1), ["context.get", "search.query"]);
        public Search Search { get; } = new();
        public IUnifiedSearchService SearchService => Search;
        public IRecentSoftwareImportService? RecentSoftwareImports
        {
            get;
            set;
        }
        public IPreprocessingHistoryService? ProcessingHistory
        {
            get;
            set;
        }
        public CancellationTokenSource Revoke { get; } = new();
        public CancellationToken Lifetime => Revoke.Token;
        public Exception? ActiveFailure { get; set; }
        public Exception? CloseFailure { get; set; }
        public int Closes { get; private set; }
        public void EnsureActive() { if (ActiveFailure is not null) throw ActiveFailure; }
        public ValueTask DisposeAsync()
        {
            Closes++;
            if (CloseFailure is not null) throw CloseFailure;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Search : IUnifiedSearchService
    {
        public int Calls { get; private set; }
        public string? Query { get; private set; }
        public UnifiedSearchResult Result { get; set; } = SearchResult();
        public Func<CancellationToken, Task<UnifiedSearchResult>>? Run { get; set; }
        public Task<UnifiedSearchResult> SubmitAsync(string? text, CancellationToken cancellationToken)
        {
            Calls++; Query = text;
            return Run?.Invoke(cancellationToken) ?? Task.FromResult(Result);
        }
    }

    private sealed class RecentImports : IRecentSoftwareImportService
    {
        public int Calls { get; private set; }
        public RecentSoftwareImportSnapshot Snapshot { get; set; } =
            new([], false);

        public Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(Snapshot);
        }

        public Task<bool> ValidateLibraryNavigationAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(false);
        }
    }

    private sealed class History : IPreprocessingHistoryService
    {
        public string ServiceBinding { get; } = "history-fixture";
        public PreprocessingHistoryRow? Row { get; set; }
        public Func<CancellationToken, Task<PreprocessingHistoryRow?>>?
            Run { get; set; }
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }
        public Guid? RequestedJobId { get; private set; }

        public Task<PreprocessingHistoryPage> ReadPageAsync(
            PreprocessingHistoryPageRequest request,
            CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public Task<PreprocessingHistoryRow?> FindByJobIdAsync(
            Guid jobId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            RequestedJobId = jobId;
            Started.TrySetResult();
            return Run?.Invoke(cancellationToken)
                ?? Task.FromResult(Row);
        }

        public Task<PreprocessingHistoryInboxItemHistory>
            FindByInboxItemIdAsync(
                Guid inboxItemId,
                CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public bool TrySealForShutdown() => true;

        public ValueTask<PreprocessingHistoryCloseObservation>
            CloseForShutdownAsync(
                CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            return ValueTask.FromResult(
                new PreprocessingHistoryCloseObservation(
                    true,
                    PreprocessingHistoryCloseCode.Confirmed,
                    []));
        }
    }
}
