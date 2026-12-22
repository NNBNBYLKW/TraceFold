using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class ProcessingRetryStorePersistenceTests
{
    [Fact]
    public async Task Overlapping_exact_retries_create_one_new_attempt_and_keep_history()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate candidate = await fixture.SeedCandidateAsync();
        QueueProcessingResult first = await store.QueueAsync(
            CreatePlan(candidate),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(TestContext.Current.CancellationToken);
        await store.FailAsync(
            first.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));
        PreprocessingHistoryRow original =
            Assert.IsType<PreprocessingHistoryRow>(
                await history.FindByJobIdAsync(
                    first.Job.Id,
                    TestContext.Current.CancellationToken));
        Assert.True(original.RetryEligible);
        ProcessingCandidate failed = (await store.LoadCandidateAsync(
            candidate.InboxItemId,
            TestContext.Current.CancellationToken))!;
        var target = new ProcessingRetryTarget(
            first.Job.Id,
            candidate.InboxItemId);
        PlannedProcessing retryA = CreatePlan(failed) with
        {
            RetryTarget = target
        };
        PlannedProcessing retryB = CreatePlan(failed) with
        {
            RetryTarget = target
        };

        var factory = new FirstCallBlockingFactory(fixture.Factory);
        var retryStore = new EfProcessingStore(factory);
        Task<QueueProcessingResult> firstRequest = retryStore.QueueAsync(
            retryA,
            TestContext.Current.CancellationToken);
        await factory.FirstEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task<QueueProcessingResult> secondRequest = retryStore.QueueAsync(
            retryB,
            TestContext.Current.CancellationToken);
        await Task.Yield();
        Assert.False(secondRequest.IsCompleted);
        factory.Release.TrySetResult();
        QueueProcessingResult[] results = await Task.WhenAll(
            firstRequest,
            secondRequest);

        Assert.Single(results, result => result.Created);
        Guid newJobId = Assert.Single(
            results.Select(result => result.Job.Id).Distinct());
        Assert.NotEqual(first.Job.Id, newJobId);
        Assert.Equal(
            2,
            await fixture.CountAsync("processing_jobs"));
        Assert.Equal(
            2,
            await fixture.ReadAttemptAsync(newJobId));
        PreprocessingHistoryRow retained =
            Assert.IsType<PreprocessingHistoryRow>(
                await history.FindByJobIdAsync(
                    first.Job.Id,
                    TestContext.Current.CancellationToken));
        Assert.False(retained.RetryEligible);
    }

    [Fact]
    public async Task Old_failed_attempt_with_successor_is_rejected_in_the_queue_transaction()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate candidate = await fixture.SeedCandidateAsync();
        QueueProcessingResult first = await store.QueueAsync(
            CreatePlan(candidate),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(TestContext.Current.CancellationToken);
        await store.FailAsync(
            first.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        ProcessingCandidate afterFirst =
            (await store.LoadCandidateAsync(
                candidate.InboxItemId,
                TestContext.Current.CancellationToken))!;
        QueueProcessingResult second = await store.QueueAsync(
            CreatePlan(afterFirst),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(TestContext.Current.CancellationToken);
        await store.FailAsync(
            second.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        ProcessingCandidate afterSecond =
            (await store.LoadCandidateAsync(
                candidate.InboxItemId,
                TestContext.Current.CancellationToken))!;
        PlannedProcessing stale = CreatePlan(afterSecond) with
        {
            RetryTarget = new ProcessingRetryTarget(
                first.Job.Id,
                candidate.InboxItemId)
        };

        await Assert.ThrowsAsync<ProcessingRetrySourceChangedException>(
            () => store.QueueAsync(
                stale,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            2,
            await fixture.CountAsync("processing_jobs"));
    }

    [Fact]
    public async Task History_projection_marks_only_the_latest_failed_attempt_retryable()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate candidate = await fixture.SeedCandidateAsync();
        QueueProcessingResult first = await store.QueueAsync(
            CreatePlan(candidate),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(TestContext.Current.CancellationToken);
        await store.FailAsync(
            first.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        var historyStore = new EfPreprocessingHistoryQueryStore(
            fixture.DiagnosticFactory);

        PreprocessingHistoryStorePage firstPage =
            await historyStore.ReadPageAsync(
                new PreprocessingHistoryPageRequest(),
                TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(
            firstPage.Rows,
            row => row.JobId == first.Job.Id).RetryEligible);

        ProcessingCandidate failed = (await store.LoadCandidateAsync(
            candidate.InboxItemId,
            TestContext.Current.CancellationToken))!;
        QueueProcessingResult second = await store.QueueAsync(
            CreatePlan(failed),
            TestContext.Current.CancellationToken);
        PreprocessingHistoryStorePage secondPage =
            await historyStore.ReadPageAsync(
                new PreprocessingHistoryPageRequest(),
                TestContext.Current.CancellationToken);

        Assert.False(Assert.Single(
            secondPage.Rows,
            row => row.JobId == first.Job.Id).RetryEligible);
        Assert.True(second.Created);
    }

    [Fact]
    public async Task History_state_filter_is_applied_before_the_page_limit_and_cursor()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var processing = new EfProcessingStore(fixture.Factory);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        async Task<QueueProcessingResult> SeedAsync(
            string name,
            bool claim = true)
        {
            ProcessingCandidate candidate =
                await fixture.SeedCandidateAsync(sourceBase: name);
            QueueProcessingResult queued = await processing.QueueAsync(
                CreatePlan(candidate),
                cancellationToken);
            if (claim)
            {
                await processing.TryClaimNextAsync(cancellationToken);
            }
            return queued;
        }

        QueueProcessingResult olderFailed =
            await SeedAsync("older-failed");
        await processing.FailAsync(
            olderFailed.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            cancellationToken);
        QueueProcessingResult interrupted =
            await SeedAsync("interrupted");
        await processing.InterruptAsync(
            interrupted.Job.Id,
            "processing.interrupted",
            cancellationToken);
        QueueProcessingResult newerFailed =
            await SeedAsync("newer-failed");
        await processing.FailAsync(
            newerFailed.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            cancellationToken);
        for (int index = 0; index < 51; index++)
        {
            _ = await SeedAsync("queued-" + index, claim: false);
        }

        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));
        PreprocessingHistoryPage unfiltered = await history.ReadPageAsync(
            new PreprocessingHistoryPageRequest(),
            cancellationToken);
        Assert.Equal(50, unfiltered.Rows.Count);
        Assert.All(
            unfiltered.Rows,
            row => Assert.Equal(PreprocessingHistoryState.Queued, row.State));
        Assert.DoesNotContain(
            unfiltered.Rows,
            row => row.JobId == olderFailed.Job.Id
                || row.JobId == interrupted.Job.Id
                || row.JobId == newerFailed.Job.Id);

        PreprocessingHistoryPage failedFirst = await history.ReadPageAsync(
            new PreprocessingHistoryPageRequest(
                PageSize: 1,
                StateFilter: PreprocessingHistoryState.Failed),
            cancellationToken);
        PreprocessingHistoryRow failedRow = Assert.Single(failedFirst.Rows);
        Assert.Equal(newerFailed.Job.Id, failedRow.JobId);
        Assert.NotNull(failedFirst.NextCursor);
        Assert.Equal(
            PreprocessingHistoryState.Failed,
            failedFirst.NextCursor.StateFilter);

        PreprocessingHistoryPage failedSecond = await history.ReadPageAsync(
            new PreprocessingHistoryPageRequest(
                PageSize: 1,
                Cursor: failedFirst.NextCursor,
                StateFilter: PreprocessingHistoryState.Failed),
            cancellationToken);
        Assert.Equal(
            olderFailed.Job.Id,
            Assert.Single(failedSecond.Rows).JobId);

        PreprocessingHistoryPage interruptedOnly = await history.ReadPageAsync(
            new PreprocessingHistoryPageRequest(
                PageSize: 2,
                StateFilter: PreprocessingHistoryState.Interrupted),
            cancellationToken);
        Assert.Equal(
            interrupted.Job.Id,
            Assert.Single(interruptedOnly.Rows).JobId);

        await Assert.ThrowsAsync<ArgumentException>(
            () => history.ReadPageAsync(
                new PreprocessingHistoryPageRequest(
                    Cursor: failedFirst.NextCursor,
                    StateFilter: PreprocessingHistoryState.Interrupted),
                cancellationToken));
    }

    [Fact]
    public async Task Exact_job_lookup_returns_only_the_persisted_primary_key_row()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate candidate = await fixture.SeedCandidateAsync(
            "exact-job-lookup");
        QueueProcessingResult queued = await store.QueueAsync(
            CreatePlan(candidate),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(
            TestContext.Current.CancellationToken);
        await store.FailAsync(
            queued.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        await fixture.SetJobIdAsync(
            queued.Job.Id,
            jobId,
            TestContext.Current.CancellationToken,
            uppercase: false);

        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));
        PreprocessingHistoryRow? found =
            await history.FindByJobIdAsync(
                Guid.Parse(jobId.ToString("D").ToLowerInvariant()),
                TestContext.Current.CancellationToken);

        Assert.NotNull(found);
        Assert.Equal(jobId, found.JobId);
        Assert.Equal(jobId.ToString("D").ToLowerInvariant(), found.StoredJobId);
        Assert.Equal(1, found.Attempt);
        Assert.Equal(
            PreprocessingHistoryState.Failed,
            found.State);
        Assert.Null(await history.FindByJobIdAsync(
            Guid.Parse("fedcba98-7654-4321-8fed-cba987654321"),
            TestContext.Current.CancellationToken));

        string[] plan = await fixture.ExplainLookupAsync(
            jobId,
            TestContext.Current.CancellationToken);
        Assert.Contains(
            plan,
            line => line.Contains(
                "SEARCH job USING INDEX sqlite_autoindex_processing_jobs",
                StringComparison.Ordinal)
                && line.Contains("(id=?)", StringComparison.Ordinal));
        Assert.DoesNotContain(
            plan,
            line => line.StartsWith(
                "SCAN job",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Exact_job_lookup_rejects_uppercase_and_lowercase_physical_identities()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate firstCandidate =
            await fixture.SeedCandidateAsync("lookup-case-a");
        ProcessingCandidate secondCandidate =
            await fixture.SeedCandidateAsync("lookup-case-b");
        QueueProcessingResult first = await store.QueueAsync(
            CreatePlan(firstCandidate),
            TestContext.Current.CancellationToken);
        QueueProcessingResult second = await store.QueueAsync(
            CreatePlan(secondCandidate),
            TestContext.Current.CancellationToken);
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        await fixture.SetJobIdAsync(
            first.Job.Id,
            jobId,
            TestContext.Current.CancellationToken,
            uppercase: false);
        await fixture.SetJobIdAsync(
            second.Job.Id,
            jobId,
            TestContext.Current.CancellationToken,
            uppercase: true);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));

        InvalidOperationException failure =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => history.FindByJobIdAsync(
                    jobId,
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            PreprocessingHistoryIssueCode.DuplicateJobIdentity,
            failure.Message);
    }

    [Fact]
    public async Task Same_display_name_with_different_inbox_id_cannot_target_another_items_job()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate target = await fixture.SeedCandidateAsync(
            sourceBase: "target");
        ProcessingCandidate sameName = await fixture.SeedCandidateAsync(
            sourceBase: "other",
            displayName: target.ActualFilename);
        QueueProcessingResult first = await store.QueueAsync(
            CreatePlan(target),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(TestContext.Current.CancellationToken);
        await store.FailAsync(
            first.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        PlannedProcessing wrongItem = CreatePlan(sameName) with
        {
            RetryTarget = new ProcessingRetryTarget(
                first.Job.Id,
                target.InboxItemId)
        };

        await Assert.ThrowsAsync<ProcessingRetrySourceChangedException>(
            () => store.QueueAsync(
                wrongItem,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            1,
            await fixture.CountAsync("processing_jobs"));
    }

    [Fact]
    public async Task Exact_inbox_history_returns_only_that_items_latest_attempts()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        var store = new EfProcessingStore(fixture.Factory);
        ProcessingCandidate target = await fixture.SeedCandidateAsync(
            sourceBase: "target",
            displayName: "same-display.mp4");
        ProcessingCandidate sameName = await fixture.SeedCandidateAsync(
            sourceBase: "other",
            displayName: "same-display.mp4");
        QueueProcessingResult first = await store.QueueAsync(
            CreatePlan(target),
            TestContext.Current.CancellationToken);
        await store.TryClaimNextAsync(TestContext.Current.CancellationToken);
        await store.FailAsync(
            first.Job.Id,
            "processing.ffmpeg_failed",
            isRetryable: true,
            TestContext.Current.CancellationToken);
        ProcessingCandidate failed = (await store.LoadCandidateAsync(
            target.InboxItemId,
            TestContext.Current.CancellationToken))!;
        QueueProcessingResult retry = await store.QueueAsync(
            CreatePlan(failed),
            TestContext.Current.CancellationToken);
        QueueProcessingResult other = await store.QueueAsync(
            CreatePlan(sameName),
            TestContext.Current.CancellationToken);
        await fixture.SetQueuedAtAsync(
            first.Job.Id,
            new DateTimeOffset(
                2030,
                1,
                1,
                0,
                0,
                0,
                TimeSpan.Zero),
            TestContext.Current.CancellationToken);
        await fixture.SetQueuedAtAsync(
            retry.Job.Id,
            new DateTimeOffset(
                2020,
                1,
                1,
                0,
                0,
                0,
                TimeSpan.Zero),
            TestContext.Current.CancellationToken);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));

        PreprocessingHistoryInboxItemHistory observed =
            await history.FindByInboxItemIdAsync(
                target.InboxItemId,
                TestContext.Current.CancellationToken);

        Assert.Equal(2, observed.Rows.Count);
        Assert.False(observed.HasMore);
        Assert.Equal(
            [retry.Job.Id, first.Job.Id],
            observed.Rows.Select(row => row.JobId));
        Assert.Equal(
            [2, 1],
            observed.Rows.Select(row => row.Attempt));
        Assert.All(
            observed.Rows,
            row => Assert.Equal(target.InboxItemId, row.InboxItemId));
        Assert.DoesNotContain(
            observed.Rows,
            row => row.JobId == other.Job.Id);

        PreprocessingHistoryInboxItemHistory limited =
            await new EfPreprocessingHistoryQueryStore(
                    fixture.DiagnosticFactory)
                .FindByInboxItemIdAsync(
                    target.InboxItemId,
                    maximumAttempts: 1,
                    TestContext.Current.CancellationToken);
        PreprocessingHistoryRow latest = Assert.Single(limited.Rows);
        Assert.True(limited.HasMore);
        Assert.Equal(retry.Job.Id, latest.JobId);
        Assert.Equal(2, latest.Attempt);
    }

    [Fact]
    public async Task
        Inbox_item_page_cursor_round_trips_lowercase_and_nonpositive_attempt_boundaries()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        InboxHistoryPagingSeed seed =
            await fixture.SeedInboxHistoryPagingAsync(
                TestContext.Current.CancellationToken);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));

        PreprocessingHistoryInboxItemPage first =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.TargetInboxItemId,
                    PageSize: 50),
                TestContext.Current.CancellationToken);

        Assert.Equal(50, first.Rows.Count);
        Assert.True(first.HasMore);
        PreprocessingHistoryInboxItemCursor cursor =
            Assert.IsType<PreprocessingHistoryInboxItemCursor>(
                first.NextCursor);
        PreprocessingHistoryRow boundary = first.Rows[^1];
        Assert.Equal(1, boundary.StoredAttempt);
        Assert.Equal(boundary.StoredAttempt, cursor.StoredAttempt);
        Assert.Equal(boundary.StoredJobId, cursor.StoredJobId);
        Assert.Equal(
            boundary.StoredJobId.ToLowerInvariant(),
            boundary.StoredJobId);
        Assert.Equal(
            seed.AttemptTwoIds
                .OrderByDescending(
                    id => id,
                    StringComparer.Ordinal),
            first.Rows
                .Take(49)
                .Select(row => row.StoredJobId));
        Assert.DoesNotContain(
            first.Rows,
            row => row.InboxItemId == seed.OtherInboxItemId);

        PreprocessingHistoryInboxItemPage second =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.TargetInboxItemId,
                    PageSize: 50,
                    Cursor: cursor),
                TestContext.Current.CancellationToken);

        Assert.Equal(3, second.Rows.Count);
        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);
        Assert.Equal(
            [0, -1, -2],
            second.Rows.Select(row => row.StoredAttempt));
        Assert.All(
            second.Rows,
            row => Assert.Equal(0, row.Attempt));
        Assert.All(
            second.Rows,
            row => Assert.Contains(
                PreprocessingHistoryIssueCode.InvalidAttempt,
                row.IssueCodes));
        PreprocessingHistoryRow malformed = second.Rows[^1];
        Assert.Null(malformed.JobId);
        Assert.Equal("not-a-guid", malformed.StoredJobId);
        Assert.Contains(
            PreprocessingHistoryIssueCode.InvalidJobIdentity,
            malformed.IssueCodes);
        Assert.Equal(
            53,
            first.Rows
                .Concat(second.Rows)
                .Select(row => row.StoredJobId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count());
        Assert.DoesNotContain(
            second.Rows,
            row => row.InboxItemId == seed.OtherInboxItemId);

        PreprocessingHistoryInboxItemPage malformedFirst =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.MalformedBoundaryInboxItemId,
                    PageSize: 1),
                TestContext.Current.CancellationToken);
        PreprocessingHistoryInboxItemPage malformedBoundary =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.MalformedBoundaryInboxItemId,
                    PageSize: 1,
                    Cursor: Assert.IsType<
                        PreprocessingHistoryInboxItemCursor>(
                            malformedFirst.NextCursor)),
                TestContext.Current.CancellationToken);
        PreprocessingHistoryRow malformedRaw = Assert.Single(
            malformedBoundary.Rows);
        Assert.Equal(
            "not-a-guid-boundary",
            malformedRaw.StoredJobId);
        Assert.Null(malformedRaw.JobId);
        PreprocessingHistoryInboxItemPage afterMalformed =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.MalformedBoundaryInboxItemId,
                    PageSize: 1,
                    Cursor: Assert.IsType<
                        PreprocessingHistoryInboxItemCursor>(
                            malformedBoundary.NextCursor)),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            "80000000-0000-0000-0000-000000000000",
            Assert.Single(afterMalformed.Rows).StoredJobId);

    }

    [Fact]
    public async Task
        Inbox_item_page_continues_from_null_tick_page_tail_to_same_attempt_and_older_known_row()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        InboxHistoryPagingSeed seed =
            await fixture.SeedInboxHistoryPagingAsync(
                TestContext.Current.CancellationToken);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));

        PreprocessingHistoryInboxItemPage first =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.NullBoundaryInboxItemId,
                    PageSize: 2),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            [3, 2],
            first.Rows.Select(row => row.StoredAttempt));
        Assert.NotNull(
            first.Rows[0].NormalizedQueuedAtUtcTicks);
        Assert.Null(
            first.Rows[1].NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            "90000000-0000-0000-0000-000000000002",
            first.Rows[1].StoredJobId);
        Assert.True(first.HasMore);
        PreprocessingHistoryInboxItemCursor cursor =
            Assert.IsType<PreprocessingHistoryInboxItemCursor>(
                first.NextCursor);
        Assert.Equal(2, cursor.StoredAttempt);
        Assert.Null(cursor.NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            first.Rows[1].StoredJobId,
            cursor.StoredJobId);

        PreprocessingHistoryInboxItemPage second =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.NullBoundaryInboxItemId,
                    PageSize: 2,
                    Cursor: cursor),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            [2, 1],
            second.Rows.Select(row => row.StoredAttempt));
        Assert.Null(
            second.Rows[0].NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            "90000000-0000-0000-0000-000000000001",
            second.Rows[0].StoredJobId);
        Assert.NotNull(
            second.Rows[1].NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            "91000000-0000-0000-0000-000000000001",
            second.Rows[1].StoredJobId);
        Assert.False(second.HasMore);
    }

    [Fact]
    public async Task
        Inbox_item_50_51_boundary_preserves_uppercase_raw_ids_and_ordinal_order()
    {
        using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        UppercaseBoundaryPagingSeed seed =
            await fixture.SeedUppercaseBoundaryPagingAsync(
                TestContext.Current.CancellationToken);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));

        PreprocessingHistoryInboxItemPage first =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.TargetInboxItemId,
                    PageSize: 50),
                TestContext.Current.CancellationToken);

        string[] firstIds = first.Rows
            .Select(row => row.StoredJobId)
            .ToArray();
        Assert.Equal(50, firstIds.Length);
        Assert.Equal(
            50,
            firstIds.Distinct(StringComparer.Ordinal).Count());
        Assert.True(firstIds.SequenceEqual(
            seed.ExpectedStoredJobIds.Take(50),
            StringComparer.Ordinal));
        Assert.True(first.HasMore);
        PreprocessingHistoryInboxItemCursor cursor =
            Assert.IsType<PreprocessingHistoryInboxItemCursor>(
                first.NextCursor);
        PreprocessingHistoryRow boundary = first.Rows[^1];
        Assert.Equal(9, boundary.StoredAttempt);
        Assert.NotNull(boundary.NormalizedQueuedAtUtcTicks);
        Assert.Equal(seed.ExpectedStoredJobIds[49], boundary.StoredJobId);
        Assert.Equal(
            seed.ExpectedStoredJobIds[49].ToUpperInvariant(),
            boundary.StoredJobId);
        Assert.Equal(boundary.StoredAttempt, cursor.StoredAttempt);
        Assert.Equal(
            boundary.NormalizedQueuedAtUtcTicks,
            cursor.NormalizedQueuedAtUtcTicks);
        Assert.Equal(boundary.StoredJobId, cursor.StoredJobId);

        PreprocessingHistoryInboxItemPage second =
            await history.ReadInboxItemPageAsync(
                new PreprocessingHistoryInboxItemPageRequest(
                    seed.TargetInboxItemId,
                    PageSize: 50,
                    Cursor: cursor),
                TestContext.Current.CancellationToken);

        string[] secondIds = second.Rows
            .Select(row => row.StoredJobId)
            .ToArray();
        Assert.Equal(2, secondIds.Length);
        Assert.True(secondIds.SequenceEqual(
            seed.ExpectedStoredJobIds.Skip(50),
            StringComparer.Ordinal));
        Assert.Equal(
            [9, 8],
            second.Rows.Select(row => row.StoredAttempt));
        Assert.Null(
            second.Rows[0].NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            seed.ExpectedStoredJobIds[50],
            second.Rows[0].StoredJobId);
        Assert.NotNull(
            second.Rows[1].NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            seed.ExpectedStoredJobIds[51],
            second.Rows[1].StoredJobId);
        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);

        string[] allIds = firstIds
            .Concat(secondIds)
            .ToArray();
        Assert.Equal(52, allIds.Length);
        Assert.Equal(
            52,
            allIds.Distinct(StringComparer.Ordinal).Count());
        Assert.True(allIds.SequenceEqual(
            seed.ExpectedStoredJobIds,
            StringComparer.Ordinal));
    }

    private static PlannedProcessing CreatePlan(ProcessingCandidate candidate)
    {
        Guid jobId = Guid.NewGuid();
        return new PlannedProcessing(
            jobId,
            candidate.PreviousAttempts + 1,
            new ProcessingPlanDefinition(
                Guid.NewGuid(),
                jobId,
                candidate.InboxItemId,
                "mp4_m4a_merge",
                "1",
                "Merge video and audio",
                "mp4_m4a_merge",
                candidate.ActualFilename,
                Path.Combine(
                    ".tracefold",
                    "processing",
                    jobId.ToString("N")),
                ["merge"],
                candidate.Sources.Select((source, index) =>
                    new ProcessingPlanInput(
                        source.SourceFileId,
                        index == 0 ? "video" : "audio",
                        source.FullPath,
                        source.Filename,
                        source.Size,
                        source.LastWriteTimeUtc,
                        source.Sha256!)).ToArray()));
    }

    private sealed record InboxHistoryPagingSeed(
        Guid TargetInboxItemId,
        Guid OtherInboxItemId,
        Guid MalformedBoundaryInboxItemId,
        Guid NullBoundaryInboxItemId,
        IReadOnlyList<string> AttemptTwoIds);

    private sealed record UppercaseBoundaryPagingSeed(
        Guid TargetInboxItemId,
        IReadOnlyList<string> ExpectedStoredJobIds);

    private sealed class SqliteFixture : IDisposable
    {
        private static readonly DateTimeOffset Instant =
            DateTimeOffset.Parse("2026-11-23T12:00:00Z");

        private readonly string _root;

        private SqliteFixture(
            string root,
            DbContextOptions<MediaDesktopDbContext> options)
        {
            _root = root;
            Factory = new ContextFactory(options);
            DiagnosticFactory = new DiagnosticContextFactory(options);
        }

        public IDbContextFactory<MediaDesktopDbContext> Factory { get; }
        public IReadOnlyDiagnosticDbContextFactory DiagnosticFactory { get; }

        public static async Task<SqliteFixture> CreateAsync()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                $"tracefold-retry-store-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    $"Data Source={Path.Combine(root, "retry.db")};Pooling=False")
                .Options;
            var fixture = new SqliteFixture(root, options);
            await using MediaDesktopDbContext context =
                await fixture.Factory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            return fixture;
        }

        public async Task<ProcessingCandidate> SeedCandidateAsync(
            string sourceBase = "same-name",
            string? displayName = null)
        {
            Guid inboxItemId = Guid.NewGuid();
            Guid videoId = Guid.NewGuid();
            Guid audioId = Guid.NewGuid();
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO inbox_items
                    (id, state, media_kind, actual_filename, grouping_rule,
                     required_capability, is_retryable, created_at_utc, updated_at_utc)
                VALUES
                    ({inboxItemId}, {"requiresprocessing"}, {"video"},
                     {displayName ?? $"{sourceBase}.mp4"}, {"mp4_m4a"},
                     {"mp4_m4a_merge"},
                     {false}, {Instant}, {Instant});

                INSERT INTO source_files
                    (id, inbox_item_id, normalized_path, active_path_key,
                     filename, extension, size, last_write_time_utc,
                     first_observed_at_utc, stable_observation_count, sha256,
                     is_present, is_primary)
                VALUES
                    ({videoId}, {inboxItemId}, {$"C:/inbox/{sourceBase}.mp4"},
                     {$"C:/INBOX/{sourceBase.ToUpperInvariant()}.MP4"},
                     {$"{sourceBase}.mp4"}, {".mp4"},
                     {100L}, {Instant}, {Instant}, {2}, {new string('A', 64)},
                     {true}, {true}),
                    ({audioId}, {inboxItemId}, {$"C:/inbox/{sourceBase}.m4a"},
                     {$"C:/INBOX/{sourceBase.ToUpperInvariant()}.M4A"},
                     {$"{sourceBase}.m4a"}, {".m4a"},
                     {50L}, {Instant}, {Instant}, {2}, {new string('B', 64)},
                     {true}, {false});
                """);
            return new ProcessingCandidate(
                inboxItemId,
                InboxItemState.RequiresProcessing,
                MediaKind.Video,
                displayName ?? $"{sourceBase}.mp4",
                "mp4_m4a_merge",
                IsRetryable: false,
                ErrorCode: null,
                Sources:
                [
                    new ProcessingCandidateSource(
                        videoId,
                        $"C:/inbox/{sourceBase}.mp4",
                        $"{sourceBase}.mp4",
                        ".mp4",
                        100,
                        Instant,
                        new string('A', 64),
                        true),
                    new ProcessingCandidateSource(
                        audioId,
                        $"C:/inbox/{sourceBase}.m4a",
                        $"{sourceBase}.m4a",
                        ".m4a",
                        50,
                        Instant,
                        new string('B', 64),
                        false)
                ],
                PreviousAttempts: 0);
        }

        public async Task<InboxHistoryPagingSeed>
            SeedInboxHistoryPagingAsync(
                CancellationToken cancellationToken)
        {
            Guid targetInboxItemId = Guid.NewGuid();
            Guid otherInboxItemId = Guid.NewGuid();
            Guid malformedBoundaryInboxItemId = Guid.NewGuid();
            Guid nullBoundaryInboxItemId = Guid.NewGuid();
            string[] attemptTwoIds = Enumerable.Range(0, 49)
                .Select(index =>
                    $"20000000-0000-0000-0000-{index + 1:X12}")
                .ToArray();
            string boundaryId =
                "30000000-0000-0000-0000-ABCDEFABCDEF"
                    .ToLowerInvariant();
            string[] nonPositiveIds =
            [
                "40000000-0000-0000-0000-000000000000",
                "50000000-0000-0000-0000-000000000000",
                "not-a-guid"
            ];

            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using var transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO inbox_items
                    (id, state, media_kind, actual_filename, grouping_rule,
                     required_capability, is_retryable, created_at_utc,
                     updated_at_utc)
                VALUES
                    ({targetInboxItemId}, {"failed"}, {"video"},
                     {"same-display.mp4"}, {"direct"}, {(string?)null},
                     {false}, {Instant}, {Instant}),
                    ({otherInboxItemId}, {"failed"}, {"video"},
                     {"same-display.mp4"}, {"direct"}, {(string?)null},
                     {false}, {Instant}, {Instant}),
                    ({malformedBoundaryInboxItemId}, {"failed"}, {"video"},
                     {"same-display.mp4"}, {"direct"}, {(string?)null},
                     {false}, {Instant}, {Instant}),
                    ({nullBoundaryInboxItemId}, {"failed"}, {"video"},
                     {"same-display.mp4"}, {"direct"}, {(string?)null},
                     {false}, {Instant}, {Instant});
                """,
                cancellationToken);

            DateTimeOffset sameQueued =
                DateTimeOffset.Parse("2026-12-11T10:00:00Z");
            int sequence = 0;
            foreach (string jobId in attemptTwoIds)
            {
                await InsertHistoryJobAsync(
                    context,
                    jobId,
                    targetInboxItemId,
                    attempt: 2,
                    sameQueued,
                    sequence++,
                    cancellationToken);
            }
            await InsertHistoryJobAsync(
                context,
                boundaryId,
                targetInboxItemId,
                attempt: 1,
                sameQueued.AddMinutes(-1),
                sequence++,
                cancellationToken);
            string[] attempts = [nonPositiveIds[0], nonPositiveIds[1]];
            int[] storedAttempts = [0, -1];
            for (int index = 0; index < attempts.Length; index++)
            {
                await InsertHistoryJobAsync(
                    context,
                    attempts[index],
                    targetInboxItemId,
                    storedAttempts[index],
                    sameQueued.AddMinutes(-2 - index),
                    sequence++,
                    cancellationToken);
            }
            await InsertHistoryJobAsync(
                context,
                nonPositiveIds[2],
                targetInboxItemId,
                attempt: -2,
                sameQueued.AddMinutes(-4),
                sequence++,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "60000000-0000-0000-0000-000000000000",
                otherInboxItemId,
                attempt: 5,
                sameQueued,
                sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "70000000-0000-0000-0000-000000000000",
                malformedBoundaryInboxItemId,
                attempt: 2,
                sameQueued,
                ++sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "not-a-guid-boundary",
                malformedBoundaryInboxItemId,
                attempt: 1,
                sameQueued.AddMinutes(-1),
                ++sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "80000000-0000-0000-0000-000000000000",
                malformedBoundaryInboxItemId,
                attempt: 0,
                sameQueued.AddMinutes(-2),
                ++sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "91000000-0000-0000-0000-000000000003",
                nullBoundaryInboxItemId,
                attempt: 3,
                sameQueued.AddMinutes(2),
                ++sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "90000000-0000-0000-0000-000000000002",
                nullBoundaryInboxItemId,
                attempt: 2,
                queuedAt: null,
                ++sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "90000000-0000-0000-0000-000000000001",
                nullBoundaryInboxItemId,
                attempt: 2,
                queuedAt: null,
                ++sequence,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                "91000000-0000-0000-0000-000000000001",
                nullBoundaryInboxItemId,
                attempt: 1,
                sameQueued.AddMinutes(-2),
                ++sequence,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new InboxHistoryPagingSeed(
                targetInboxItemId,
                otherInboxItemId,
                malformedBoundaryInboxItemId,
                nullBoundaryInboxItemId,
                attemptTwoIds);
        }

        public async Task<UppercaseBoundaryPagingSeed>
            SeedUppercaseBoundaryPagingAsync(
                CancellationToken cancellationToken)
        {
            Guid targetInboxItemId = Guid.NewGuid();
            string[] attemptTenIds = Enumerable.Range(1, 49)
                .Select(index =>
                    $"A0000000-0000-0000-0000-{index:X12}")
                .ToArray();
            const string boundaryId =
                "B00B0000-0000-0000-0000-ABCDEFABCDEF";
            const string sameAttemptNullId =
                "C00C0000-0000-0000-0000-FEDCBAFEDCBA";
            const string lowerAttemptKnownId =
                "D00D0000-0000-0000-0000-AB12CD34EF56";

            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using var transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO inbox_items
                    (id, state, media_kind, actual_filename, grouping_rule,
                     required_capability, is_retryable, created_at_utc,
                     updated_at_utc)
                VALUES
                    ({targetInboxItemId}, {"failed"}, {"video"},
                     {"uppercase-boundary.mp4"}, {"direct"}, {(string?)null},
                     {false}, {Instant}, {Instant});
                """,
                cancellationToken);

            DateTimeOffset sameQueued =
                DateTimeOffset.Parse("2026-12-11T11:00:00Z");
            int sequence = 0;
            foreach (string jobId in attemptTenIds)
            {
                await InsertHistoryJobAsync(
                    context,
                    jobId,
                    targetInboxItemId,
                    attempt: 10,
                    sameQueued,
                    sequence++,
                    cancellationToken);
            }
            await InsertHistoryJobAsync(
                context,
                boundaryId,
                targetInboxItemId,
                attempt: 9,
                sameQueued.AddMinutes(-1),
                sequence++,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                sameAttemptNullId,
                targetInboxItemId,
                attempt: 9,
                queuedAt: null,
                sequence++,
                cancellationToken);
            await InsertHistoryJobAsync(
                context,
                lowerAttemptKnownId,
                targetInboxItemId,
                attempt: 8,
                sameQueued.AddMinutes(-2),
                sequence,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            string[] expectedOrder = attemptTenIds
                .OrderByDescending(
                    id => id,
                    StringComparer.Ordinal)
                .Append(boundaryId)
                .Append(sameAttemptNullId)
                .Append(lowerAttemptKnownId)
                .ToArray();
            return new(
                targetInboxItemId,
                expectedOrder);
        }

        private static async Task InsertHistoryJobAsync(
            MediaDesktopDbContext context,
            string jobIdText,
            Guid inboxItemId,
            int attempt,
            DateTimeOffset? queuedAt,
            int sequence,
            CancellationToken cancellationToken)
        {
            Guid planId = Guid.NewGuid();
            string planIdText = planId.ToString("D").ToUpperInvariant();
            string queuedText = queuedAt?.ToString(
                "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
                System.Globalization.CultureInfo.InvariantCulture)
                ?? string.Empty;
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO processing_plans
                    (id, inbox_item_id, processor_key, processor_version,
                     processor_display_name, capability, output_filename,
                     work_directory_relative_path, step_keys_json,
                     created_at_utc)
                VALUES
                    ({planIdText}, {inboxItemId}, {"synthetic"}, {"1"},
                     {"Synthetic processing"}, {"synthetic"},
                     {$"{planId:N}.mp4"}, {$"{planId:N}"},
                     {"[]"}, {Instant});

                INSERT INTO processing_jobs
                    (id, plan_id, inbox_item_id, active_inbox_item_id,
                     attempt, status, current_step_key, progress_percent,
                     error_code, is_retryable, correlation_id,
                     queued_at_utc, started_at_utc, finished_at_utc,
                     updated_at_utc)
                VALUES
                    ({jobIdText}, {planIdText}, {inboxItemId}, {(Guid?)null},
                     {attempt}, {"failed"}, {(string?)null}, {100},
                     {"synthetic_failure"}, {false},
                     {$"history-paging-{sequence:D4}"},
                     {queuedText}, {(DateTimeOffset?)null},
                     {queuedAt?.AddSeconds(1)}, {Instant});
                """,
                cancellationToken);
        }

        public async Task<int> CountAsync(string table)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync();
            DbConnection connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table};";
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        public async Task<int> ReadAttemptAsync(Guid jobId)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync();
            DbConnection connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using DbCommand command = connection.CreateCommand();
            command.CommandText =
                "SELECT attempt FROM processing_jobs WHERE id = $id;";
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = "$id";
            parameter.Value = jobId.ToString().ToUpperInvariant();
            command.Parameters.Add(parameter);
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        public async Task SetJobIdAsync(
            Guid currentJobId,
            Guid replacementJobId,
            CancellationToken cancellationToken,
            bool uppercase = true)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using DbCommand command =
                context.Database.GetDbConnection().CreateCommand();
            if (command.Connection?.State != ConnectionState.Open)
            {
                await command.Connection!.OpenAsync(cancellationToken);
            }
            command.CommandText = """
                UPDATE processing_jobs
                SET id = $replacement
                WHERE id = $current;
                """;
            DbParameter current = command.CreateParameter();
            current.ParameterName = "$current";
            current.Value = currentJobId.ToString("D").ToUpperInvariant();
            command.Parameters.Add(current);
            DbParameter replacement = command.CreateParameter();
            replacement.ParameterName = "$replacement";
            replacement.Value = uppercase
                ? replacementJobId.ToString("D").ToUpperInvariant()
                : replacementJobId.ToString("D").ToLowerInvariant();
            command.Parameters.Add(replacement);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(
                cancellationToken));
        }

        public async Task SetQueuedAtAsync(
            Guid jobId,
            DateTimeOffset queuedAt,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using DbCommand command =
                context.Database.GetDbConnection().CreateCommand();
            if (command.Connection?.State != ConnectionState.Open)
            {
                await command.Connection!.OpenAsync(cancellationToken);
            }
            command.CommandText = """
                UPDATE processing_jobs
                SET queued_at_utc = $queued_at
                WHERE id = $job_id;
                """;
            DbParameter queued = command.CreateParameter();
            queued.ParameterName = "$queued_at";
            queued.Value = queuedAt;
            command.Parameters.Add(queued);
            DbParameter id = command.CreateParameter();
            id.ParameterName = "$job_id";
            id.Value = jobId.ToString("D").ToUpperInvariant();
            command.Parameters.Add(id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(
                cancellationToken));
        }

        public async Task<string[]> ExplainLookupAsync(
            Guid jobId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using DbCommand command =
                context.Database.GetDbConnection().CreateCommand();
            if (command.Connection?.State != ConnectionState.Open)
            {
                await command.Connection!.OpenAsync(cancellationToken);
            }
            if (command.Connection is SqliteConnection sqlite)
            {
                sqlite.CreateFunction<string?, long?>(
                    EfPreprocessingHistoryQueryStore.UtcTicksFunction,
                    _ => null,
                    isDeterministic: true);
            }
            command.CommandText =
                "EXPLAIN QUERY PLAN\n"
                + EfPreprocessingHistoryQueryStore.ExactJobRowsSql;
            DbParameter upper = command.CreateParameter();
            upper.ParameterName = "$exact_job_id_upper";
            upper.Value = jobId.ToString("D").ToUpperInvariant();
            command.Parameters.Add(upper);
            DbParameter lower = command.CreateParameter();
            lower.ParameterName = "$exact_job_id_lower";
            lower.Value = jobId.ToString("D").ToLowerInvariant();
            command.Parameters.Add(lower);
            await using DbDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken);
            var details = new List<string>();
            while (await reader.ReadAsync(cancellationToken))
            {
                details.Add(reader.GetString(3));
            }
            return details.ToArray();
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private sealed class ContextFactory(
            DbContextOptions<MediaDesktopDbContext> options)
            : IDbContextFactory<MediaDesktopDbContext>
        {
            public MediaDesktopDbContext CreateDbContext() =>
                new(options);

            public Task<MediaDesktopDbContext> CreateDbContextAsync(
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new MediaDesktopDbContext(options));
        }

        private sealed class DiagnosticContextFactory(
            DbContextOptions<MediaDesktopDbContext> options)
            : IReadOnlyDiagnosticDbContextFactory
        {
            public ValueTask<MediaDesktopDbContext> CreateDbContextAsync(
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(
                    new MediaDesktopDbContext(options));
            }
        }
    }

    private sealed class FirstCallBlockingFactory(
        IDbContextFactory<MediaDesktopDbContext> inner)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        private int _calls;

        public TaskCompletionSource FirstEntered { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public MediaDesktopDbContext CreateDbContext() =>
            inner.CreateDbContext();

        public async Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstEntered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await inner.CreateDbContextAsync(cancellationToken);
        }
    }
}
