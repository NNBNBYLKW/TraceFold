using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Activity;

public sealed class CurrentActivitySqliteIntegrationTests
{
    [Fact]
    public async Task Current_activity_uses_existing_sqlite_task_identities()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.SeedBackgroundWorkFixtureAsync(
            queued: 1,
            running: 1,
            interrupted: 1,
            failed: 1,
            recoveryBlocked: 1,
            cleanupPending: 1,
            completedProcessing: 0,
            cancelledProcessing: 0,
            completedIngest: 0,
            failedIngest: 0);
        await SeedMissingMetadataDraftsAsync(database);
        await using ActivityHost host = await ActivityHost.CreateAsync(database);

        CurrentActivitySnapshot snapshot = await host.Activity.RefreshAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
        Assert.Equal(
            CurrentActivityReadStatus.Succeeded,
            snapshot.InboxStatus);
        Assert.Equal(
            CurrentActivityReadStatus.Succeeded,
            snapshot.SummaryStatus);
        Assert.NotNull(snapshot.Summary);
        Assert.Equal(1, snapshot.Summary.QueuedCount);
        Assert.Equal(1, snapshot.Summary.RunningCount);
        Assert.Equal(1, snapshot.Summary.InterruptedCount);
        Assert.Equal(1, snapshot.Summary.FailedCount);
        Assert.Equal(2, snapshot.Summary.RecoveryPendingCount);
        Assert.Equal(6, snapshot.Rows.Count);
        Assert.Same(host.Activity, host.ConcreteActivity);

        CurrentActivityRow[] processing = snapshot.Rows
            .Where(row =>
                row.Key?.Kind == CurrentActivityKind.Processing)
            .ToArray();
        Assert.Equal(
            [
                CurrentActivityState.Failed,
                CurrentActivityState.Interrupted,
                CurrentActivityState.Running,
                CurrentActivityState.Queued
            ],
            processing.Select(row => row.State));
        Assert.All(
            processing,
            row =>
            {
                CurrentActivityKey key = Assert.IsType<CurrentActivityKey>(
                    row.Key);
                Assert.NotEqual(Guid.Empty, key.Id);
                Assert.NotEqual(row.InboxId, key.Id);
                Assert.NotNull(row.Processing);
                Assert.Equal(key.Id, row.Processing.JobId);
            });

        CurrentActivityRow[] recovery = snapshot.Rows
            .Where(row =>
                row.Key?.Kind == CurrentActivityKind.IngestRecovery)
            .ToArray();
        Assert.Equal(
            [
                CurrentActivityState.RecoveryBlocked,
                CurrentActivityState.CleanupPending
            ],
            recovery.Select(row => row.State));
        Assert.All(
            recovery,
            row =>
            {
                CurrentActivityKey key = Assert.IsType<CurrentActivityKey>(
                    row.Key);
                Assert.NotEqual(Guid.Empty, key.Id);
                Assert.NotEqual(row.InboxId, key.Id);
                Assert.NotNull(row.Recovery);
                Assert.Equal(key.Id, row.Recovery.OperationId);
            });
    }

    [Fact]
    public async Task Current_activity_excludes_completed_and_hidden_comic_items()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.SeedBackgroundWorkFixtureAsync(
            queued: 1,
            running: 0,
            interrupted: 0,
            failed: 0,
            recoveryBlocked: 0,
            cleanupPending: 0,
            completedProcessing: 0,
            cancelledProcessing: 0,
            completedIngest: 0,
            failedIngest: 0);
        await SeedMissingMetadataDraftsAsync(database);
        await using ActivityHost host = await ActivityHost.CreateAsync(database);
        InboxCardDto visible = Assert.Single(await host.Inbox.SearchAsync(
            new InboxQuery(null, null),
            TestContext.Current.CancellationToken));
        Guid completedId = await database.SeedInboxItemAsync(
            InboxItemState.Completed,
            metadataVersion: 11);
        Guid hiddenComicId = await database.SeedInboxItemAsync(
            InboxItemState.RequiresProcessing,
            metadataVersion: 12,
            mediaKind: MediaKind.Comic);
        await MarkAsExplicitComicAsync(database, hiddenComicId);
        string groupingRule = await database.ScalarAsync<string>(
            "SELECT grouping_rule FROM inbox_items WHERE id = $id",
            ("$id", hiddenComicId));
        Assert.Equal(
            ExplicitComicFolderImportIdentity.GroupingRule,
            groupingRule);
        IReadOnlyList<InboxCardDto> inboxRows =
            await host.Inbox.SearchAsync(
                new InboxQuery(null, null),
                TestContext.Current.CancellationToken);
        Assert.Contains(inboxRows, item => item.Id == visible.Id);
        Assert.DoesNotContain(inboxRows, item => item.Id == completedId);
        Assert.DoesNotContain(inboxRows, item => item.Id == hiddenComicId);

        CurrentActivitySnapshot snapshot = await host.Activity.RefreshAsync(
            TestContext.Current.CancellationToken);

        CurrentActivityRow row = Assert.Single(snapshot.Rows);
        Assert.Equal(visible.Id, row.InboxId);
        Assert.DoesNotContain(
            snapshot.Rows,
            item => item.InboxId == completedId);
        Assert.DoesNotContain(
            snapshot.Rows,
            item => item.InboxId == hiddenComicId);
    }

    [Fact]
    public async Task Detail_budget_keeps_summary_wider_than_observed_rows()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.SeedBackgroundWorkFixtureAsync(
            queued: 3,
            running: 0,
            interrupted: 0,
            failed: 0,
            recoveryBlocked: 0,
            cleanupPending: 0,
            completedProcessing: 0,
            cancelledProcessing: 0,
            completedIngest: 0,
            failedIngest: 0);
        await SeedMissingMetadataDraftsAsync(database);
        await using ActivityHost host = await ActivityHost.CreateAsync(
            database,
            new CurrentActivityLimits(inboxDetails: 2));

        CurrentActivitySnapshot snapshot = await host.Activity.RefreshAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(CurrentActivityStatus.Succeeded, snapshot.Status);
        Assert.NotNull(snapshot.Summary);
        Assert.Equal(3, snapshot.Summary.QueuedCount);
        Assert.Equal(2, snapshot.Rows.Count);
        Assert.NotNull(snapshot.HasMoreInboxItems);
        Assert.True(snapshot.HasMoreInboxItems.Value);
        Assert.All(
            snapshot.Rows,
            row =>
            {
                Assert.NotNull(row.Key);
                Assert.Equal(
                    CurrentActivityKind.Processing,
                    row.Key.Kind);
            });
    }

    [Fact]
    public async Task Active_task_is_not_starved_by_alphabetical_mass_drafts()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid firstDraft = await database.SeedInboxItemAsync(
            InboxItemState.RequiresProcessing,
            metadataVersion: 1,
            displayName: "000 Draft A");
        Guid secondDraft = await database.SeedInboxItemAsync(
            InboxItemState.RequiresProcessing,
            metadataVersion: 2,
            displayName: "001 Draft B");
        Guid thirdDraft = await database.SeedInboxItemAsync(
            InboxItemState.RequiresProcessing,
            metadataVersion: 3,
            displayName: "002 Draft C");
        await database.SeedBackgroundWorkFixtureAsync(
            queued: 1,
            running: 0,
            interrupted: 0,
            failed: 0,
            recoveryBlocked: 0,
            cleanupPending: 0,
            completedProcessing: 0,
            cancelledProcessing: 0,
            completedIngest: 0,
            failedIngest: 0);
        await SeedMissingMetadataDraftsAsync(database);
        await using ActivityHost host = await ActivityHost.CreateAsync(
            database,
            new CurrentActivityLimits(inboxDetails: 1));

        CurrentActivitySnapshot snapshot = await host.Activity.RefreshAsync(
            TestContext.Current.CancellationToken);

        CurrentActivityRow row = Assert.Single(snapshot.Rows);
        Assert.Equal(CurrentActivityState.Queued, row.State);
        Assert.NotNull(row.Key);
        Assert.Equal(CurrentActivityKind.Processing, row.Key.Kind);
        Assert.DoesNotContain(
            row.InboxId,
            new[] { firstDraft, secondDraft, thirdDraft });
        Assert.NotNull(snapshot.Summary);
        Assert.Equal(1, snapshot.Summary.QueuedCount);
        Assert.NotNull(snapshot.HasMoreInboxItems);
        Assert.True(snapshot.HasMoreInboxItems.Value);
    }

    [Fact]
    public async Task Explicit_path_hosts_do_not_share_current_activity()
    {
        await using TestMediaDatabase firstDatabase =
            await TestMediaDatabase.CreateAsync();
        await using TestMediaDatabase secondDatabase =
            await TestMediaDatabase.CreateAsync();
        await firstDatabase.MigrateAsync();
        await secondDatabase.MigrateAsync();
        await firstDatabase.SeedBackgroundWorkFixtureAsync(
            1, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        await SeedMissingMetadataDraftsAsync(firstDatabase);
        await secondDatabase.SeedBackgroundWorkFixtureAsync(
            1, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        await SeedMissingMetadataDraftsAsync(secondDatabase);
        await using ActivityHost firstHost =
            await ActivityHost.CreateAsync(firstDatabase);
        await using ActivityHost secondHost =
            await ActivityHost.CreateAsync(secondDatabase);
        InboxCardDto firstCard = Assert.Single(await firstHost.Inbox.SearchAsync(
            new InboxQuery(null, null),
            TestContext.Current.CancellationToken));
        InboxCardDto secondCard = Assert.Single(
            await secondHost.Inbox.SearchAsync(
                new InboxQuery(null, null),
                TestContext.Current.CancellationToken));
        Assert.NotNull(firstCard.Processing);
        Assert.NotNull(secondCard.Processing);
        Assert.NotEqual(
            firstCard.Processing.JobId,
            secondCard.Processing.JobId);

        Task<CurrentActivitySnapshot> firstTask =
            firstHost.Activity.RefreshAsync(
                TestContext.Current.CancellationToken);
        Task<CurrentActivitySnapshot> secondTask =
            secondHost.Activity.RefreshAsync(
                TestContext.Current.CancellationToken);
        CurrentActivitySnapshot[] snapshots =
            await Task.WhenAll(firstTask, secondTask);

        CurrentActivityRow firstRow = Assert.Single(snapshots[0].Rows);
        CurrentActivityRow secondRow = Assert.Single(snapshots[1].Rows);
        Assert.Equal(firstCard.Id, firstRow.InboxId);
        Assert.Equal(firstCard.Processing.JobId, firstRow.Key!.Id);
        Assert.Equal(secondCard.Id, secondRow.InboxId);
        Assert.Equal(secondCard.Processing.JobId, secondRow.Key!.Id);
        Assert.NotEqual(firstRow.InboxId, secondRow.InboxId);
        Assert.NotEqual(firstRow.Key.Id, secondRow.Key.Id);
        Assert.Equal(
            firstDatabase.DatabasePath,
            firstHost.RegisteredPaths.DatabasePath);
        Assert.Equal(
            secondDatabase.DatabasePath,
            secondHost.RegisteredPaths.DatabasePath);
        Assert.NotEqual(
            firstHost.RegisteredPaths.DatabasePath,
            secondHost.RegisteredPaths.DatabasePath);
    }

    private static async Task MarkAsExplicitComicAsync(
        TestMediaDatabase database,
        Guid inboxId)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE inbox_items
            SET grouping_rule = {ExplicitComicFolderImportIdentity.GroupingRule}
            WHERE id = {inboxId}
            """);
    }

    private static Task SeedMissingMetadataDraftsAsync(
        TestMediaDatabase database) =>
        database.ExecuteSqlAsync("""
            INSERT INTO metadata_drafts
                (inbox_item_id, display_name, series_id, version, updated_at_utc)
            SELECT item.id, NULL, NULL, 0, item.updated_at_utc
            FROM inbox_items AS item
            WHERE NOT EXISTS
            (
                SELECT 1
                FROM metadata_drafts AS draft
                WHERE draft.inbox_item_id = item.id
            )
            """);

    private sealed class ActivityHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private ActivityHost(ServiceProvider provider)
        {
            _provider = provider;
            RegisteredPaths = provider
                .GetRequiredService<IAppDataPathProvider>()
                .GetPaths();
            Activity = provider.GetRequiredService<ICurrentActivityService>();
            ConcreteActivity =
                provider.GetRequiredService<CurrentActivityService>();
            Inbox = provider.GetRequiredService<IInboxQueryService>();
        }

        public AppDataPaths RegisteredPaths { get; }

        public ICurrentActivityService Activity { get; }

        public CurrentActivityService ConcreteActivity { get; }

        public IInboxQueryService Inbox { get; }

        public static Task<ActivityHost> CreateAsync(
            TestMediaDatabase database,
            CurrentActivityLimits? limits = null)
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
            if (limits is not null)
            {
                services.AddSingleton(limits);
            }

            services.AddMediaInfrastructureWithPaths(paths);
            return Task.FromResult(new ActivityHost(
                services.BuildServiceProvider(
                    new ServiceProviderOptions
                    {
                        ValidateOnBuild = true,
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
