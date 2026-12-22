using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Domain.Processing;
using Xunit;

namespace TraceFold.Media.Application.Tests.Activity;

/// <summary>Supplied query results only: no DB, FS, worker, scan or command execution.</summary>
public sealed class CurrentActivityServiceTests
{
    [Fact]
    public void Construction_does_not_read_or_start_work()
    {
        var queries = new Queries();
        _ = queries.Service();
        Assert.Equal(0, queries.Calls);
    }

    [Theory]
    [InlineData(ProcessingJobStatus.Queued, CurrentActivityState.Queued)]
    [InlineData(ProcessingJobStatus.Running, CurrentActivityState.Running)]
    [InlineData(ProcessingJobStatus.Interrupted, CurrentActivityState.Interrupted)]
    [InlineData(ProcessingJobStatus.Failed, CurrentActivityState.Failed)]
    public async Task Processing_uses_real_job_identity_and_returned_state_version_error_and_progress(
        ProcessingJobStatus status, CurrentActivityState expected)
    {
        var queries = new Queries();
        Guid jobId = Guid.NewGuid();
        InboxCardDto card = Card("clip", InboxItemState.Processing, version: 17);
        var processing = new ProcessingSummaryDto(jobId, status, "merge", "verify", 42, "tool.error", true, "verify_output");
        queries.Add(card, Details(card, processing));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        CurrentActivityRow row = Assert.Single(snapshot.Rows);
        Assert.Equal(new CurrentActivityKey(CurrentActivityKind.Processing, jobId), row.Key);
        Assert.NotEqual(card.Id, row.Key!.Id);
        Assert.Equal(card.Id, row.InboxId);
        Assert.Equal(17, row.MetadataVersion);
        Assert.Equal(expected, row.State);
        Assert.Equal(42, row.ProgressPercent);
        Assert.Equal("tool.error", row.ErrorCode);
        Assert.Same(processing, row.Processing);
        Assert.Equal(new InboxQuery(null, null), queries.LastQuery);
        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
    }

    [Theory]
    [InlineData(IngestOperationStage.RecoveryBlocked, CurrentActivityState.RecoveryBlocked)]
    [InlineData(IngestOperationStage.CleanupPending, CurrentActivityState.CleanupPending)]
    public async Task Recovery_uses_real_operation_and_preserves_cleanup_and_blocked_facts(
        IngestOperationStage stage, CurrentActivityState expected)
    {
        var queries = new Queries();
        InboxCardDto card = Card("volume", InboxItemState.RecoveryBlocked);
        var recovery = new RecoverySummaryDto(Guid.NewGuid(), stage, IngestOperationStage.FileCommitted,
            "storage.unknown", 3, DateTimeOffset.UnixEpoch);
        queries.Add(card, Details(card, recovery: recovery));

        CurrentActivityRow row = Assert.Single((await queries.Service().RefreshAsync(TestContext.Current.CancellationToken)).Rows);

        Assert.Equal(new CurrentActivityKey(CurrentActivityKind.IngestRecovery, recovery.OperationId), row.Key);
        Assert.Equal(expected, row.State);
        Assert.Equal("storage.unknown", row.ErrorCode);
        Assert.Null(row.ProgressPercent);
        Assert.Same(recovery, row.Recovery);
    }

    [Fact]
    public async Task Ingesting_without_a_projected_operation_identity_is_unconfirmed_not_proven_absent()
    {
        var queries = new Queries();
        InboxCardDto card = Card("unidentified", InboxItemState.Ingesting);
        queries.Add(card, Details(card));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        CurrentActivityRow row = Assert.Single(snapshot.Rows);
        Assert.Equal(card.Id, row.InboxId);
        Assert.Equal(InboxItemState.Ingesting, row.InboxState);
        Assert.Null(row.Key);
        Assert.Equal(CurrentActivityState.Unknown, row.State);
        Assert.Equal(CurrentActivityIssueCode.MissingTaskIdentity, row.ObservationCode);
        Assert.Equal(CurrentActivityStatus.PartiallyFailed, snapshot.Status);
    }

    [Fact]
    public async Task An_old_processing_record_does_not_hide_an_unknown_recovery_operation()
    {
        var queries = new Queries();
        InboxCardDto card = Card("blocked", InboxItemState.RecoveryBlocked);
        queries.Add(card, Details(card, Processing(Guid.NewGuid()) with { Status = ProcessingJobStatus.Succeeded }));

        CurrentActivityRow row = Assert.Single((await queries.Service().RefreshAsync(TestContext.Current.CancellationToken)).Rows);

        Assert.Null(row.Key);
        Assert.Equal(CurrentActivityState.Unknown, row.State);
        Assert.Equal(CurrentActivityIssueCode.MissingTaskIdentity, row.ObservationCode);
    }

    [Fact]
    public async Task Processing_and_recovery_with_the_same_guid_remain_distinct_typed_identities()
    {
        var queries = new Queries();
        InboxCardDto card = Card("both", InboxItemState.RecoveryBlocked);
        Guid id = Guid.NewGuid();
        queries.Add(card, Details(card, Processing(id), new(id, IngestOperationStage.RecoveryBlocked, null, null, 0, null)));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new[] { new CurrentActivityKey(CurrentActivityKind.IngestRecovery, id),
            new CurrentActivityKey(CurrentActivityKind.Processing, id) }, snapshot.Rows.Select(row => row.Key));
        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
    }

    [Fact]
    public async Task Details_for_a_different_inbox_item_cannot_rebind_the_observed_item()
    {
        var queries = new Queries();
        InboxCardDto observed = Card("observed", InboxItemState.Processing);
        InboxCardDto unrelated = Card("other", InboxItemState.Processing);
        queries.Add(observed, Details(unrelated, Processing(Guid.NewGuid())));

        CurrentActivityRow row = Assert.Single((await queries.Service().RefreshAsync(TestContext.Current.CancellationToken)).Rows);

        Assert.Equal(observed.Id, row.InboxId);
        Assert.Null(row.Key);
        Assert.Equal(CurrentActivityIssueCode.InvalidDetails, row.ObservationCode);
    }

    [Fact]
    public async Task Empty_job_id_is_not_replaced_with_inbox_id_and_invalid_progress_is_not_clamped()
    {
        var queries = new Queries();
        InboxCardDto noId = Card("unknown job", InboxItemState.Processing);
        queries.Add(noId, Details(noId, Processing(Guid.Empty, progress: 1)));
        InboxCardDto invalidProgress = Card("known job", InboxItemState.Processing);
        Guid jobId = Guid.NewGuid();
        queries.Add(invalidProgress, Details(invalidProgress, Processing(jobId, progress: 150)));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        CurrentActivityRow unknown = Assert.Single(snapshot.Rows, row => row.InboxId == noId.Id);
        Assert.Null(unknown.Key);
        Assert.Equal(CurrentActivityState.Unknown, unknown.State);
        CurrentActivityRow known = Assert.Single(snapshot.Rows, row => row.InboxId == invalidProgress.Id);
        Assert.Equal(jobId, known.Key!.Id);
        Assert.Null(known.ProgressPercent);
        Assert.Equal(150, known.Processing!.ProgressPercent);
        Assert.Equal(CurrentActivityIssueCode.InvalidProgress, known.ObservationCode);
    }

    [Fact]
    public async Task Wider_summary_is_not_reconciled_into_fake_rows_or_overwritten_with_visible_counts()
    {
        var queries = new Queries { Summary = new(7, 6, 5, 4, 3) };

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(snapshot.Rows);
        Assert.Same(queries.Summary, snapshot.Summary);
        Assert.Equal(7, snapshot.Summary!.QueuedCount);
        Assert.Equal(3, snapshot.Summary.RecoveryPendingCount);
        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
        Assert.False(snapshot.HasMoreInboxItems);
        Assert.Empty(queries.DetailsCalls);
    }

    [Fact]
    public async Task Empty_success_preserves_both_read_statuses_and_is_not_a_read_failure()
    {
        var queries = new Queries();
        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Empty(snapshot.Rows);
        Assert.NotNull(snapshot.Summary);
        Assert.Equal(0, snapshot.Summary.RunningCount);
        Assert.Equal(CurrentActivityReadStatus.Succeeded, snapshot.InboxStatus);
        Assert.Equal(CurrentActivityReadStatus.Succeeded, snapshot.SummaryStatus);
        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
    }

    [Theory]
    [InlineData(true, false, CurrentActivityStatus.PartiallyFailed)]
    [InlineData(false, true, CurrentActivityStatus.PartiallyFailed)]
    [InlineData(true, true, CurrentActivityStatus.Failed)]
    public async Task Failed_sources_have_explicit_unknowns_and_successful_sources_are_retained(
        bool failInbox, bool failSummary, CurrentActivityStatus expected)
    {
        var queries = new Queries { SearchError = failInbox ? new IOException("private") : null,
            SummaryError = failSummary ? new IOException("private") : null };
        InboxCardDto card = Card("active", InboxItemState.Processing);
        queries.Add(card, Details(card, Processing(Guid.NewGuid())));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, snapshot.Status);
        Assert.Equal(failInbox ? CurrentActivityReadStatus.Failed : CurrentActivityReadStatus.Succeeded, snapshot.InboxStatus);
        Assert.Equal(failSummary ? CurrentActivityReadStatus.Failed : CurrentActivityReadStatus.Succeeded, snapshot.SummaryStatus);
        Assert.Equal(failInbox ? 0 : 1, snapshot.Rows.Count);
        if (failInbox) Assert.Null(snapshot.HasMoreInboxItems);
        if (failSummary) Assert.Null(snapshot.Summary); else Assert.Same(queries.Summary, snapshot.Summary);
        Assert.Equal((failInbox ? 1 : 0) + (failSummary ? 1 : 0), snapshot.Issues.Count);
    }

    [Fact]
    public async Task A_failed_detail_is_unknown_without_reusing_its_stale_job_and_other_items_continue()
    {
        var queries = new Queries();
        InboxCardDto bad = Card("a", InboxItemState.Processing) with { Processing = Processing(Guid.NewGuid()) };
        queries.Add(bad, Details(bad));
        queries.DetailErrors[bad.Id] = new IOException("private path");
        InboxCardDto good = Card("b", InboxItemState.Processing);
        queries.Add(good, Details(good, Processing(Guid.NewGuid())));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        CurrentActivityRow unknown = Assert.Single(snapshot.Rows, row => row.InboxId == bad.Id);
        Assert.Null(unknown.Key);
        Assert.Null(unknown.Processing);
        Assert.Equal(CurrentActivityIssueCode.DetailsFailed, unknown.ObservationCode);
        Assert.NotNull(Assert.Single(snapshot.Rows, row => row.InboxId == good.Id).Key);
        Assert.Equal(CurrentActivityStatus.PartiallyFailed, snapshot.Status);
        Assert.Equal(new[] { bad.Id, good.Id }, queries.DetailsCalls);
    }

    [Fact]
    public async Task An_item_that_disappears_between_search_and_details_remains_an_unknown_observation()
    {
        var queries = new Queries();
        InboxCardDto card = Card("gone", InboxItemState.Processing);
        queries.Add(card, null);

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        CurrentActivityRow row = Assert.Single(snapshot.Rows);
        Assert.Equal(card.Id, row.InboxId);
        Assert.Null(row.Key);
        Assert.Equal(CurrentActivityState.Unknown, row.State);
        Assert.Equal(CurrentActivityIssueCode.ItemUnavailable, row.ObservationCode);
        Assert.Equal(CurrentActivityStatus.PartiallyFailed, snapshot.Status);
    }

    [Fact]
    public async Task Latest_details_replace_old_card_job_state_and_version_and_do_not_keep_terminal_history()
    {
        var queries = new Queries();
        InboxCardDto old = Card("old", InboxItemState.ProcessingQueued) with { Processing = Processing(Guid.NewGuid()) };
        InboxCardDto latest = old with { DisplayName = "renamed", State = InboxItemState.Failed, MetadataVersion = 8 };
        ProcessingSummaryDto current = Processing(Guid.NewGuid()) with { Status = ProcessingJobStatus.Failed };
        queries.Add(old, Details(latest, current));
        InboxCardDto terminal = Card("done", InboxItemState.Processing);
        queries.Add(terminal, Details(terminal with { State = InboxItemState.Completed },
            Processing(Guid.NewGuid()) with { Status = ProcessingJobStatus.Succeeded }));

        CurrentActivityRow row = Assert.Single((await queries.Service().RefreshAsync(TestContext.Current.CancellationToken)).Rows);

        Assert.Equal(current.JobId, row.Key!.Id);
        Assert.NotEqual(old.Processing!.JobId, row.Key.Id);
        Assert.Equal("renamed", row.DisplayName);
        Assert.Equal(8, row.MetadataVersion);
        Assert.Equal(CurrentActivityState.Failed, row.State);
    }

    [Fact]
    public async Task Detail_budget_is_explicit_and_output_order_is_stable_without_invented_timestamps()
    {
        var queries = new Queries();
        Guid a = Guid.Parse("00000000-0000-0000-0000-000000000001");
        Guid b = Guid.Parse("00000000-0000-0000-0000-000000000002");
        InboxCardDto later = Card("same", InboxItemState.Processing) with { Id = b };
        InboxCardDto first = later with { Id = a };
        queries.Add(later, Details(later, Processing(Guid.NewGuid())));
        queries.Add(first, Details(first, Processing(Guid.NewGuid())));
        InboxCardDto last = Card("z", InboxItemState.RecoveryBlocked);
        queries.Add(last, Details(last, recovery: new(Guid.NewGuid(), IngestOperationStage.RecoveryBlocked, null, null, 0, null)));

        CurrentActivitySnapshot limited = await queries.Service(1).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(limited.HasMoreInboxItems);
        Assert.Equal(a, Assert.Single(limited.Rows).InboxId);
        Assert.Equal(new[] { a }, queries.DetailsCalls);

        CurrentActivitySnapshot full = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(full.HasMoreInboxItems);
        Assert.Equal(last.Id, full.Rows[0].InboxId);
        Assert.Equal(new[] { a, b }, full.Rows.Skip(1).Select(row => row.InboxId));
    }

    [Fact]
    public async Task Ordinary_drafts_cannot_crowd_out_current_job_or_attention_evidence_at_the_default_budget()
    {
        var queries = new Queries { Summary = new(1, 0, 0, 0, 1) };
        for (int index = 0; index < 101; index++)
        {
            InboxCardDto draft = Card("a-draft-" + index.ToString("D3"), InboxItemState.ReadyToTag);
            queries.Add(draft, Details(draft));
        }
        // Current job evidence is real even if the card's Inbox state has not
        // caught up; recovery attention evidence needs a detail to obtain OpId.
        ProcessingSummaryDto queued = Processing(Guid.NewGuid()) with { Status = ProcessingJobStatus.Queued };
        InboxCardDto queuedCard = Card("z-queued", InboxItemState.ReadyToTag) with { Processing = queued };
        queries.Add(queuedCard, Details(queuedCard, queued));
        InboxCardDto recoveryCard = Card("z-recovery", InboxItemState.RecoveryBlocked);
        var recovery = new RecoverySummaryDto(Guid.NewGuid(), IngestOperationStage.RecoveryBlocked, null, null, 0, null);
        queries.Add(recoveryCard, Details(recoveryCard, recovery: recovery));

        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(snapshot.HasMoreInboxItems);
        Assert.Equal(new[] { queuedCard.Id, recoveryCard.Id }, queries.DetailsCalls.Take(2));
        Assert.True(queries.DetailsCalls.Count <= 100);
        Assert.Equal(new[] { new CurrentActivityKey(CurrentActivityKind.IngestRecovery, recovery.OperationId),
            new CurrentActivityKey(CurrentActivityKind.Processing, queued.JobId) }, snapshot.Rows.Select(row => row.Key));
        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
    }

    [Fact]
    public async Task A_task_identity_claimed_by_different_inbox_items_is_not_merged_or_given_false_ownership()
    {
        var queries = new Queries();
        Guid job = Guid.NewGuid();
        foreach (string name in new[] { "a", "b" })
        {
            InboxCardDto card = Card(name, InboxItemState.Processing);
            queries.Add(card, Details(card, Processing(job)));
        }
        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, snapshot.Rows.Count);
        Assert.All(snapshot.Rows, row =>
        {
            Assert.Null(row.Key);
            Assert.Equal(CurrentActivityState.Unknown, row.State);
            Assert.Equal(CurrentActivityIssueCode.ConflictingTaskIdentity, row.ObservationCode);
        });
    }

    [Fact]
    public async Task Caller_cancellation_before_refresh_does_not_query()
    {
        var queries = new Queries();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queries.Service().RefreshAsync(cancel.Token));
        Assert.Equal(0, queries.Calls);
    }

    [Fact]
    public async Task Caller_cancellation_during_details_stops_instead_of_returning_a_partial_snapshot()
    {
        var queries = new Queries();
        using var cancel = new CancellationTokenSource();
        InboxCardDto a = Card("a", InboxItemState.Processing), b = Card("b", InboxItemState.Processing);
        queries.Add(a, Details(a, Processing(Guid.NewGuid())));
        queries.Add(b, Details(b, Processing(Guid.NewGuid())));
        queries.OnDetails = _ => cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queries.Service().RefreshAsync(cancel.Token));
        Assert.Equal(new[] { a.Id }, queries.DetailsCalls);
    }

    [Fact]
    public async Task A_dependency_cancellation_without_caller_cancellation_is_a_failed_read()
    {
        var queries = new Queries { SummaryError = new OperationCanceledException() };
        CurrentActivitySnapshot snapshot = await queries.Service().RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(CurrentActivityStatus.PartiallyFailed, snapshot.Status);
        Assert.Equal(CurrentActivityReadStatus.Failed, snapshot.SummaryStatus);
        Assert.Null(snapshot.Summary);
        Assert.Equal(CurrentActivityIssueCode.SummaryFailed, Assert.Single(snapshot.Issues).Code);
    }

    private static InboxCardDto Card(string name, InboxItemState state, long version = 1) =>
        new(Guid.NewGuid(), name + ".bin", name, MediaKind.Video, state, state.ToString(), false, MetadataVersion: version);

    private static ProcessingSummaryDto Processing(Guid job, int progress = 25) =>
        new(job, ProcessingJobStatus.Running, "processor", "step", progress, null, false);

    private static InboxDetailsDto Details(InboxCardDto card, ProcessingSummaryDto? processing = null,
        RecoverySummaryDto? recovery = null) => new(card with { Processing = processing ?? card.Processing }, [], null,
            new(new(MetadataOwnerKind.InboxItem, card.Id), card.DisplayName, [], null, [], card.MetadataVersion),
            InboxAction.None, null, null, false, processing, recovery);

    private sealed class Queries : IInboxQueryService, IBackgroundWorkSummaryStore
    {
        private readonly List<InboxCardDto> _cards = [];
        private readonly Dictionary<Guid, InboxDetailsDto?> _details = [];
        public readonly Dictionary<Guid, Exception> DetailErrors = [];
        public readonly List<Guid> DetailsCalls = [];
        public BackgroundWorkSummary Summary = new(0, 0, 0, 0, 0);
        public Exception? SearchError, SummaryError;
        public Action<Guid>? OnDetails;
        public InboxQuery? LastQuery;
        public int Calls;
        public CurrentActivityService Service(int budget = 100) => new(this, this, new(budget));
        public void Add(InboxCardDto card, InboxDetailsDto? details) { _cards.Add(card); _details.Add(card.Id, details); }
        public Task<BackgroundWorkSummary> LoadAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return SummaryError is null ? Task.FromResult(Summary) : Task.FromException<BackgroundWorkSummary>(SummaryError);
        }
        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(InboxQuery query, CancellationToken cancellationToken)
        {
            Calls++; LastQuery = query;
            return SearchError is null ? Task.FromResult<IReadOnlyList<InboxCardDto>>(_cards.ToArray())
                : Task.FromException<IReadOnlyList<InboxCardDto>>(SearchError);
        }
        public Task<InboxDetailsDto?> GetDetailsAsync(Guid inboxItemId, CancellationToken cancellationToken)
        {
            Calls++; DetailsCalls.Add(inboxItemId); OnDetails?.Invoke(inboxItemId);
            return DetailErrors.TryGetValue(inboxItemId, out Exception? error)
                ? Task.FromException<InboxDetailsDto?>(error) : Task.FromResult(_details[inboxItemId]);
        }
        public Task ClearMissingAsync(Guid inboxItemId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Refresh must never issue a command.");
    }
}
