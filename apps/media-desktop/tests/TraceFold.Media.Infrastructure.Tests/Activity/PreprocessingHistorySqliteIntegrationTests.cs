using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Activity;

public sealed class PreprocessingHistorySqliteIntegrationTests
{
    [Fact]
    public async Task
        Mixed_state_page_uses_page_size_plus_one_and_binary_job_id_tiebreak()
    {
        await using HistoryFixture fixture =
            await HistoryFixture.CreateAsync();
        await using HistoryHost host =
            await HistoryHost.CreateAsync(fixture.Database);

        PreprocessingHistoryPage page = await host.History.ReadPageAsync(
            new PreprocessingHistoryPageRequest(PageSize: 2),
            TestContext.Current.CancellationToken);

        Assert.Same(host.History, host.ConcreteHistory);
        Assert.NotNull(host.Store);
        Assert.Equal(2, page.Rows.Count);
        Assert.True(page.HasMore);
        Assert.NotNull(page.NextCursor);
        Assert.Equal<Guid?>(
            [fixture.SucceededJobId, fixture.RunningJobId],
            page.Rows.Select(row => row.JobId));
        Assert.Equal<PreprocessingHistoryState>(
            [
                PreprocessingHistoryState.Succeeded,
                PreprocessingHistoryState.Running
            ],
            page.Rows.Select(row => row.State));
        Assert.All(
            page.Rows,
            row => Assert.Equal<Guid?>(
                fixture.InboxItemId,
                row.InboxItemId));

        PreprocessingHistoryRow offsetRow = page.Rows[0];
        PreprocessingHistoryRow utcRow = page.Rows[1];
        Assert.Equal(fixture.SucceededJobIdText, offsetRow.StoredJobId);
        Assert.Equal(fixture.RunningJobIdText, utcRow.StoredJobId);
        Assert.Equal<Guid?>(fixture.SucceededJobId, offsetRow.JobId);
        Assert.Equal<Guid?>(fixture.RunningJobId, utcRow.JobId);
        Assert.Equal(
            offsetRow.NormalizedQueuedAtUtcTicks,
            utcRow.NormalizedQueuedAtUtcTicks);
        Assert.Equal(TimeSpan.FromHours(2), offsetRow.QueuedAtUtc!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, utcRow.QueuedAtUtc!.Value.Offset);
        Assert.True(
            string.CompareOrdinal(
                offsetRow.StoredJobId,
                utcRow.StoredJobId) > 0);
        Assert.True(
            string.Compare(
                offsetRow.StoredJobId,
                utcRow.StoredJobId,
                StringComparison.OrdinalIgnoreCase) < 0);
        Assert.True(
            string.CompareOrdinal(
                offsetRow.StoredQueuedAtUtc,
                utcRow.StoredQueuedAtUtc) > 0);
    }

    [Fact]
    public async Task
        Known_to_unknown_pages_walk_to_end_without_duplicates_or_loss()
    {
        await using HistoryFixture fixture =
            await HistoryFixture.CreateAsync();
        await using HistoryHost host =
            await HistoryHost.CreateAsync(fixture.Database);

        var rows = new List<PreprocessingHistoryRow>();
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pages = new List<PreprocessingHistoryPage>();
        PreprocessingHistoryCursor? cursor = null;
        for (int pageIndex = 0; pageIndex < 10; pageIndex++)
        {
            PreprocessingHistoryPage page = await host.History.ReadPageAsync(
                new PreprocessingHistoryPageRequest(
                    PageSize: 2,
                    Cursor: cursor),
                TestContext.Current.CancellationToken);
            pages.Add(page);
            Assert.InRange(page.Rows.Count, 1, 2);
            Assert.All(
                page.Rows,
                row => Assert.True(
                    identities.Add(row.StoredJobId),
                    $"Duplicate stored job identity: {row.StoredJobId}"));
            rows.AddRange(page.Rows);
            if (!page.HasMore)
            {
                Assert.Null(page.NextCursor);
                break;
            }

            cursor = Assert.IsType<PreprocessingHistoryCursor>(
                page.NextCursor);
        }

        Assert.Equal(3, pages.Count);
        Assert.Equal(6, rows.Count);
        Assert.Equal(
            [2, 2, 2],
            pages.Select(page => page.Rows.Count));
        Assert.Equal(
            PreprocessingHistoryCursorGroup.KnownEnqueueTime,
            Assert.IsType<PreprocessingHistoryCursor>(
                pages[0].NextCursor).Group);
        Assert.Equal(
            PreprocessingHistoryCursorGroup.UnknownEnqueueTime,
            Assert.IsType<PreprocessingHistoryCursor>(
                pages[1].NextCursor).Group);
        Assert.Null(pages[2].NextCursor);
        PreprocessingHistoryCursor firstCursor =
            Assert.IsType<PreprocessingHistoryCursor>(
                pages[0].NextCursor);
        Assert.Equal(
            firstCursor.NormalizedQueuedAtUtcTicks,
            rows[2].NormalizedQueuedAtUtcTicks);
        Assert.Equal(
            rows[0].NormalizedQueuedAtUtcTicks,
            rows[2].NormalizedQueuedAtUtcTicks);
        Assert.True(
            string.CompareOrdinal(
                rows[2].StoredQueuedAtUtc,
                rows[0].StoredQueuedAtUtc) > 0);
        Assert.Equal(
            TimeSpan.FromHours(3),
            rows[2].QueuedAtUtc!.Value.Offset);
        Assert.True(
            string.CompareOrdinal(
                rows[2].StoredJobId,
                firstCursor.StoredJobId) < 0);
        Assert.Equal<Guid?>(
            [
                fixture.SucceededJobId,
                fixture.RunningJobId,
                fixture.FailedJobId,
                fixture.InterruptedJobId,
                fixture.CancelledJobId,
                fixture.UnknownTimeJobId
            ],
            rows.Select(row => row.JobId));
        Assert.Equal<PreprocessingHistoryState>(
            [
                PreprocessingHistoryState.Succeeded,
                PreprocessingHistoryState.Running,
                PreprocessingHistoryState.Failed,
                PreprocessingHistoryState.Interrupted,
                PreprocessingHistoryState.Cancelled,
                PreprocessingHistoryState.Queued
            ],
            rows.Select(row => row.State));
        Assert.All(
            rows.Take(3),
            row => Assert.Equal(
                rows[0].NormalizedQueuedAtUtcTicks,
                row.NormalizedQueuedAtUtcTicks));
        Assert.All(
            rows.Skip(3),
            row =>
            {
                Assert.Null(row.NormalizedQueuedAtUtcTicks);
                Assert.Null(row.QueuedAtUtc);
                Assert.Contains(
                    PreprocessingHistoryIssueCode.InvalidEnqueueTime,
                    row.IssueCodes);
            });
        Assert.All(
            rows,
            row => Assert.Equal<Guid?>(
                fixture.InboxItemId,
                row.InboxItemId));
    }

    [Fact]
    public async Task
        History_reports_stored_output_metadata_without_probing_missing_file()
    {
        await using HistoryFixture fixture =
            await HistoryFixture.CreateAsync();
        await using HistoryHost host =
            await HistoryHost.CreateAsync(fixture.Database);

        PreprocessingHistoryPage page = await host.History.ReadPageAsync(
            new PreprocessingHistoryPageRequest(PageSize: 20),
            TestContext.Current.CancellationToken);
        PreprocessingHistoryRow outputRow = Assert.Single(
            page.Rows,
            row => row.JobId == fixture.SucceededJobId);
        PreprocessingHistoryRow noOutputRow = Assert.Single(
            page.Rows,
            row => row.JobId == fixture.FailedJobId);

        PreprocessingHistoryOutput output = Assert.IsType<
            PreprocessingHistoryOutput>(outputRow.Output);
        Assert.Equal("missing/history-output.mp4", output.RelativePath);
        Assert.Equal(12_345L, output.Size);
        Assert.Equal(98_765_432L, output.DurationTicks);
        Assert.True(output.HasVideo);
        Assert.False(output.HasAudio);
        Assert.True(output.IsValid);
        Assert.Equal<DateTimeOffset?>(
            HistoryFixture.OutputLastWriteTime,
            output.LastWriteTimeUtc);
        string outputPath = Path.Combine(
            Path.GetDirectoryName(fixture.Database.DatabasePath)!,
            output.RelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar));
        Assert.False(File.Exists(outputPath));

        Assert.Null(noOutputRow.Output);
        Assert.DoesNotContain(
            PreprocessingHistoryIssueCode.InvalidOutput,
            noOutputRow.IssueCodes);
    }

    [Fact]
    public async Task
        Explicit_databases_are_isolated_and_reject_foreign_service_cursor()
    {
        await using HistoryFixture firstFixture =
            await HistoryFixture.CreateAsync();
        await using HistoryFixture secondFixture =
            await HistoryFixture.CreateAsync(idBase: 1_000);
        await using HistoryHost firstHost =
            await HistoryHost.CreateAsync(firstFixture.Database);
        await using HistoryHost secondHost =
            await HistoryHost.CreateAsync(secondFixture.Database);

        Assert.NotEqual(
            firstHost.RegisteredPaths.DatabasePath,
            secondHost.RegisteredPaths.DatabasePath);
        Assert.NotEqual(
            firstHost.History.ServiceBinding,
            secondHost.History.ServiceBinding);
        Assert.NotSame(firstHost.Store, secondHost.Store);

        PreprocessingHistoryPage firstRows =
            await firstHost.History.ReadPageAsync(
                new PreprocessingHistoryPageRequest(PageSize: 20),
                TestContext.Current.CancellationToken);
        PreprocessingHistoryPage secondRows =
            await secondHost.History.ReadPageAsync(
                new PreprocessingHistoryPageRequest(PageSize: 20),
                TestContext.Current.CancellationToken);
        Assert.False(firstRows.HasMore);
        Assert.False(secondRows.HasMore);
        Assert.Equal(
            firstFixture.ExpectedJobIds,
            firstRows.Rows.Select(row => row.JobId!.Value));
        Assert.Equal(
            secondFixture.ExpectedJobIds,
            secondRows.Rows.Select(row => row.JobId!.Value));
        Assert.Equal(
            firstFixture.ExpectedStoredJobIds,
            firstRows.Rows.Select(row => row.StoredJobId));
        Assert.Equal(
            secondFixture.ExpectedStoredJobIds,
            secondRows.Rows.Select(row => row.StoredJobId));
        PreprocessingHistoryPage firstCursorPage =
            await firstHost.History.ReadPageAsync(
                new PreprocessingHistoryPageRequest(PageSize: 1),
                TestContext.Current.CancellationToken);
        Assert.True(firstCursorPage.HasMore);
        PreprocessingHistoryCursor foreignCursor =
            Assert.IsType<PreprocessingHistoryCursor>(
                firstCursorPage.NextCursor);

        Action requestForeignCursor = () =>
            _ = secondHost.History.ReadPageAsync(
                new PreprocessingHistoryPageRequest(
                    PageSize: 1,
                    Cursor: foreignCursor),
                TestContext.Current.CancellationToken);
        ArgumentException error = Assert.Throws<ArgumentException>(
            requestForeignCursor);
        Assert.Equal("cursor", error.ParamName);
    }

    private sealed class HistoryFixture : IAsyncDisposable
    {
        private readonly int _idBase;

        private HistoryFixture(TestMediaDatabase database, int idBase)
        {
            Database = database;
            _idBase = idBase;
            InboxItemId = Id(100);
            SucceededJobIdText = JobIdText('a');
            RunningJobIdText = JobIdText('B');
            FailedJobIdText = JobIdText('9');
            InterruptedJobIdText = JobIdText('7');
            CancelledJobIdText = JobIdText('6');
            UnknownTimeJobIdText = JobIdText('5');
            SucceededJobId = Guid.Parse(SucceededJobIdText);
            RunningJobId = Guid.Parse(RunningJobIdText);
            FailedJobId = Guid.Parse(FailedJobIdText);
            InterruptedJobId = Guid.Parse(InterruptedJobIdText);
            CancelledJobId = Guid.Parse(CancelledJobIdText);
            UnknownTimeJobId = Guid.Parse(UnknownTimeJobIdText);
        }

        internal static DateTimeOffset OutputLastWriteTime { get; } =
            new(2026, 11, 20, 12, 1, 0, TimeSpan.Zero);

        internal TestMediaDatabase Database { get; }

        internal Guid InboxItemId { get; }

        internal string SucceededJobIdText { get; }

        internal string RunningJobIdText { get; }

        internal string FailedJobIdText { get; }

        internal string InterruptedJobIdText { get; }

        internal string CancelledJobIdText { get; }

        internal string UnknownTimeJobIdText { get; }

        internal Guid SucceededJobId { get; }

        internal Guid RunningJobId { get; }

        internal Guid FailedJobId { get; }

        internal Guid CancelledJobId { get; }

        internal Guid InterruptedJobId { get; }

        internal Guid UnknownTimeJobId { get; }

        internal Guid[] ExpectedJobIds =>
        [
            SucceededJobId,
            RunningJobId,
            FailedJobId,
            InterruptedJobId,
            CancelledJobId,
            UnknownTimeJobId
        ];

        internal string[] ExpectedStoredJobIds =>
        [
            SucceededJobIdText,
            RunningJobIdText,
            FailedJobIdText,
            InterruptedJobIdText,
            CancelledJobIdText,
            UnknownTimeJobIdText
        ];

        internal static async Task<HistoryFixture> CreateAsync(
            int idBase = 0)
        {
            TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
            var fixture = new HistoryFixture(database, idBase);
            try
            {
                await database.MigrateAsync();
                await fixture.SeedAsync();
                return fixture;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        private async Task SeedAsync()
        {
            DateTimeOffset createdAt = new(
                2026,
                11,
                20,
                9,
                0,
                0,
                TimeSpan.Zero);
            DateTimeOffset sameInstantUtc = new(
                2026,
                11,
                20,
                12,
                0,
                0,
                TimeSpan.Zero);
            DateTimeOffset sameInstantOffset = new(
                2026,
                11,
                20,
                14,
                0,
                0,
                TimeSpan.FromHours(2));
            DateTimeOffset sameInstantLastOffset = new(
                2026,
                11,
                20,
                15,
                0,
                0,
                TimeSpan.FromHours(3));
            Guid[] jobIds =
            [
                SucceededJobId,
                RunningJobId,
                FailedJobId,
                InterruptedJobId,
                CancelledJobId,
                UnknownTimeJobId
            ];
            var jobs = new[]
            {
                new SeedJob(
                    SucceededJobId,
                    SucceededJobIdText,
                    "succeeded",
                    Format(sameInstantOffset),
                    sameInstantOffset,
                    OutputLastWriteTime,
                    null,
                    100,
                    false),
                new SeedJob(
                    RunningJobId,
                    RunningJobIdText,
                    "running",
                    Format(sameInstantUtc),
                    sameInstantUtc,
                    null,
                    null,
                    40,
                    false),
                new SeedJob(
                    FailedJobId,
                    FailedJobIdText,
                    "failed",
                    Format(sameInstantLastOffset),
                    sameInstantLastOffset,
                    sameInstantUtc.AddSeconds(2),
                    "synthetic_failure",
                    80,
                    true),
                new SeedJob(
                    InterruptedJobId,
                    InterruptedJobIdText,
                    "interrupted",
                    "interrupted-time",
                    null,
                    null,
                    null,
                    60,
                    true),
                new SeedJob(
                    CancelledJobId,
                    CancelledJobIdText,
                    "cancelled",
                    "cancelled-time",
                    null,
                    null,
                    null,
                    20,
                    false),
                new SeedJob(
                    UnknownTimeJobId,
                    UnknownTimeJobIdText,
                    "queued",
                    "queued-time",
                    null,
                    null,
                    null,
                    0,
                    false)
            };

            await using MediaDesktopDbContext context =
                Database.CreateContextFactory().CreateDbContext();
            await using var transaction =
                await context.Database.BeginTransactionAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO inbox_items
                    (id, state, media_kind, actual_filename, grouping_rule,
                     required_capability, is_retryable, created_at_utc,
                     updated_at_utc)
                VALUES
                    ({InboxItemId}, {"completed"}, {"video"}, {"history.mp4"},
                     {"direct"}, {"merge-mp4-m4a"}, {false}, {createdAt},
                     {createdAt})
                """);

            for (int index = 0; index < jobs.Length; index++)
            {
                SeedJob job = jobs[index];
                Guid planId = Id(500 + index);
                string planIdText = planId.ToString("D");
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO processing_plans
                        (id, inbox_item_id, processor_key, processor_version,
                         processor_display_name, capability, output_filename,
                         work_directory_relative_path, step_keys_json,
                         created_at_utc)
                    VALUES
                        ({planIdText}, {InboxItemId}, {"merge-mp4-m4a"}, {"1"},
                         {"Synthetic processing"}, {"merge-mp4-m4a"},
                         {$"{job.JobId:N}.mp4"}, {$"{job.JobId:N}"},
                         {"[]"}, {createdAt})
                    """);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO processing_jobs
                        (id, plan_id, inbox_item_id, active_inbox_item_id,
                         attempt, status, current_step_key, progress_percent,
                         error_code, is_retryable, correlation_id,
                         queued_at_utc, started_at_utc, finished_at_utc,
                         updated_at_utc)
                    VALUES
                        ({job.JobIdText}, {planIdText}, {InboxItemId},
                         {(Guid?)null},
                         {1}, {job.Status}, {"synthetic_step"},
                         {job.ProgressPercent}, {job.ErrorCode},
                         {job.IsRetryable}, {job.JobId.ToString("N")},
                         {job.QueuedAtUtc}, {job.StartedAtUtc},
                         {job.FinishedAtUtc}, {createdAt})
                    """);
            }

            Assert.Equal(6, jobIds.Distinct().Count());
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO processed_outputs
                    (job_id, inbox_item_id, active_inbox_item_id,
                     relative_path, size, last_write_time_utc, sha256,
                     duration_ticks, has_video, has_audio, is_valid)
                VALUES
                    ({SucceededJobIdText}, {InboxItemId}, {(Guid?)null},
                     {"missing/history-output.mp4"}, {12_345L},
                     {OutputLastWriteTime}, {new string('A', 64)},
                     {98_765_432L}, {true}, {false}, {true})
                """);
            await transaction.CommitAsync();
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();

        private Guid Id(int value) =>
            Guid.Parse($"00000000-0000-0000-0000-{value + _idBase:D12}");

        private string JobIdText(char terminal) =>
            $"00000000-0000-0000-0000-{0xB00 + _idBase:X11}{terminal}";

        private static string Format(DateTimeOffset value) =>
            value.ToString(
                "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
                CultureInfo.InvariantCulture);
    }

    private sealed record SeedJob(
        Guid JobId,
        string JobIdText,
        string Status,
        string QueuedAtUtc,
        DateTimeOffset? StartedAtUtc,
        DateTimeOffset? FinishedAtUtc,
        string? ErrorCode,
        int ProgressPercent,
        bool IsRetryable);

    private sealed class HistoryHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private HistoryHost(ServiceProvider provider)
        {
            _provider = provider;
            RegisteredPaths = provider
                .GetRequiredService<IAppDataPathProvider>()
                .GetPaths();
            History = provider
                .GetRequiredService<IPreprocessingHistoryService>();
            ConcreteHistory =
                provider.GetRequiredService<PreprocessingHistoryService>();
            Store = provider
                .GetRequiredService<EfPreprocessingHistoryQueryStore>();
        }

        internal AppDataPaths RegisteredPaths { get; }

        internal IPreprocessingHistoryService History { get; }

        internal PreprocessingHistoryService ConcreteHistory { get; }

        internal EfPreprocessingHistoryQueryStore Store { get; }

        internal static Task<HistoryHost> CreateAsync(
            TestMediaDatabase database)
        {
            string root = Path.GetDirectoryName(database.DatabasePath)!;
            var paths = new AppDataPaths(
                root,
                database.DatabasePath,
                Path.Combine(root, "logs"),
                Path.Combine(root, "work"));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<
                IHostApplicationLifetime,
                TestHostLifetime>();
            services.AddMediaApplication();
            services.AddMediaInfrastructureWithPaths(paths);
            return Task.FromResult(new HistoryHost(
                services.BuildServiceProvider(
                    new ServiceProviderOptions
                    {
                        ValidateScopes = true
                    })));
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }

    private sealed class TestHostLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();
        private readonly CancellationTokenSource _stopped = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => _stopped.Token;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose()
        {
            _stopping.Dispose();
            _stopped.Dispose();
        }
    }
}
