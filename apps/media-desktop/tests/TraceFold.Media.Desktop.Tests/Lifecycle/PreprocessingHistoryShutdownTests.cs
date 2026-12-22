using System.Data;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class PreprocessingHistoryShutdownTests
{
    private static readonly TimeSpan SignalTimeout =
        TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CleanupTimeout =
        TimeSpan.FromSeconds(20);

    [Fact]
    public async Task StopAsync_keeps_open_history_query_owned_until_release_then_stops_host()
    {
        using CancellationTokenSource timeout =
            new(SignalTimeout);
        ShutdownHarness? harness = null;
        Task? refresh = null;
        Task<bool>? stopping = null;
        Exception? primaryFailure = null;
        Exception? cleanupFailure = null;
        try
        {
            harness = await ShutdownHarness.CreateAsync(
                timeout.Token);
            refresh = harness.Activity
                .RefreshHistoryCommand.ExecuteAsync(null);
            await harness.GatedContexts.ConnectionOpened.Task
                .WaitAsync(timeout.Token);

            Assert.Equal(
                ConnectionState.Open,
                harness.GatedContexts.ConnectionState);
            Assert.False(refresh.IsCompleted);
            Assert.Equal(0, harness.Host.StopCount);
            Assert.Equal(0, harness.Host.DisposeCount);

            stopping = harness.Coordinator.StopAsync(
                timeout.Token);
            await harness.ObservedStore.SealObserved.Task
                .WaitAsync(timeout.Token);

            Assert.False(stopping.IsCompleted);
            Assert.False(harness.ObservedStore.CloseStarted.Task.IsCompleted);
            Assert.False(harness.GatedContexts.ConnectionClosed.Task.IsCompleted);
            Assert.Equal(
                ConnectionState.Open,
                harness.GatedContexts.ConnectionState);
            Assert.Equal(0, harness.Host.StopCount);
            Assert.Equal(0, harness.Host.DisposeCount);
            await Assert.ThrowsAsync<PreprocessingHistorySealedException>(
                () => harness.History.ReadPageAsync(
                    new PreprocessingHistoryPageRequest(),
                    timeout.Token));

            harness.GatedContexts.ReleaseOpen();

            await refresh.WaitAsync(timeout.Token);
            Assert.True(await stopping.WaitAsync(timeout.Token));
            await harness.GatedContexts.ConnectionClosed.Task
                .WaitAsync(timeout.Token);
            await harness.ObservedStore.CloseCompleted.Task
                .WaitAsync(timeout.Token);

            IReadOnlyList<string> events =
                harness.Journal.Snapshot();
            AssertOrdered(
                events,
                "sqlite-open-before-execute-reader",
                "history-store-seal",
                "sqlite-close",
                "history-store-close-started",
                "history-store-close-completed",
                "host-library-preclose",
                "host-stop",
                "host-dispose");
            Assert.Equal(
                ConnectionState.Closed,
                harness.GatedContexts.ConnectionState);
            Assert.Equal(1, harness.Host.StopCount);
            Assert.Equal(1, harness.Host.DisposeCount);
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
        }
        finally
        {
            harness?.GatedContexts.ReleaseOpen();
            if (harness is not null)
            {
                bool allTasksEnded = await JoinCleanupTasksAsync(
                    harness.Journal,
                    ("refresh", refresh),
                    ("stop", stopping));
                if (!allTasksEnded)
                {
                    harness.Journal.Add(
                        "owned-harness-retained:in-flight-tasks");
                    cleanupFailure = CombineFailures(
                        cleanupFailure,
                        new TimeoutException(
                            "Stop cleanup tasks did not all end; "
                            + "the owned harness was retained."));
                }
                else
                {
                    try
                    {
                        await harness.DisposeAsync(
                            deleteDatabase: true);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }
            }
        }

        Rethrow(primaryFailure, cleanupFailure);
    }

    [Fact]
    public async Task DrainSourceForMaintenanceAsync_waits_for_history_release_but_does_not_stop_host()
    {
        using CancellationTokenSource timeout =
            new(SignalTimeout);
        using var firstDrainCancellation =
            new CancellationTokenSource();
        ShutdownHarness? harness = null;
        Task? refresh = null;
        Task<ManagedSpaceMigrationQuiescence>? firstDrain = null;
        Task<ManagedSpaceMigrationQuiescence>? retryDrain = null;
        Task? closeSource = null;
        Exception? primaryFailure = null;
        Exception? cleanupFailure = null;
        try
        {
            harness = await ShutdownHarness.CreateAsync(
                timeout.Token);
            IRootClaimLease sourceLease = harness.SourceLease;
            await harness.MigrationHost.SealSourceAdmissionAsync(
                timeout.Token);

            refresh = harness.Activity
                .RefreshHistoryCommand.ExecuteAsync(null);
            await harness.GatedContexts.ConnectionOpened.Task
                .WaitAsync(timeout.Token);

            firstDrain = harness.MigrationHost.DrainSourceAsync(
                firstDrainCancellation.Token);
            await harness.ObservedStore.SealObserved.Task
                .WaitAsync(timeout.Token);

            Assert.False(firstDrain.IsCompleted);
            Assert.False(harness.ObservedStore.CloseStarted.Task.IsCompleted);
            Assert.False(harness.GatedContexts.ConnectionClosed.Task.IsCompleted);
            Assert.Equal(
                ConnectionState.Open,
                harness.GatedContexts.ConnectionState);
            Assert.Equal(0, harness.Host.StopCount);
            Assert.Equal(0, harness.Host.DisposeCount);

            firstDrainCancellation.Cancel();
            ManagedSpaceMigrationQuiescence firstObservation =
                await firstDrain.WaitAsync(timeout.Token);
            Assert.Equal(
                ManagedSpaceMigrationQuiescenceState.Blocked,
                firstObservation.State);
            Assert.Contains(
                "activity-page",
                firstObservation.UnconfirmedResources);
            Assert.Contains(
                ActivityPageCloseCode.CallerCancelled,
                firstObservation.UnconfirmedResources);
            Assert.Contains(
                "activity-page:active-activity:0",
                firstObservation.UnconfirmedResources);
            Assert.Contains(
                "activity-page:active-history:1",
                firstObservation.UnconfirmedResources);
            Assert.Equal(
                sourceLease.Reference,
                firstObservation.SourceLease);
            Assert.Same(sourceLease, harness.MigrationHost.SourceLease);
            Assert.Equal(
                ConnectionState.Open,
                harness.GatedContexts.ConnectionState);
            Assert.Equal(0, harness.Host.StopCount);
            Assert.Equal(0, harness.Host.DisposeCount);
            InvalidOperationException beforeRelease =
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => harness.MigrationHost.CloseSourceAsync(
                        timeout.Token));
            Assert.Contains(
                "space.migration.source_close_precondition",
                beforeRelease.Message,
                StringComparison.Ordinal);

            harness.GatedContexts.ReleaseOpen();

            await refresh.WaitAsync(timeout.Token);
            await harness.GatedContexts.ConnectionClosed.Task
                .WaitAsync(timeout.Token);
            retryDrain = harness.MigrationHost.DrainSourceAsync(
                timeout.Token);
            await Task.WhenAll(
                    retryDrain,
                    harness.ObservedStore.CloseCompleted.Task)
                .WaitAsync(timeout.Token);
            ManagedSpaceMigrationQuiescence quiescence =
                await retryDrain.WaitAsync(timeout.Token);
            harness.Journal.Add("maintenance-drain-returned");

            Assert.Equal(
                ManagedSpaceMigrationQuiescenceState.Confirmed,
                quiescence.State);
            Assert.Equal(sourceLease.Reference, quiescence.SourceLease);
            Assert.Empty(quiescence.UnconfirmedResources);
            Assert.Same(sourceLease, harness.MigrationHost.SourceLease);
            Assert.Equal(0, harness.Host.StopCount);
            Assert.Equal(0, harness.Host.DisposeCount);

            InvalidOperationException beforeHandoff =
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => harness.MigrationHost.CloseSourceAsync(
                        timeout.Token));
            Assert.Contains(
                "space.migration.source_close_precondition",
                beforeHandoff.Message,
                StringComparison.Ordinal);
            Assert.Equal(0, harness.Host.StopCount);
            Assert.Equal(0, harness.Host.DisposeCount);
            await harness.MigrationHost.AcknowledgeSourceHandoffAsync(
                sourceLease,
                timeout.Token);
            closeSource = harness.MigrationHost.CloseSourceAsync(
                timeout.Token);
            await closeSource.WaitAsync(timeout.Token);

            AssertOrdered(
                harness.Journal.Snapshot(),
                "sqlite-open-before-execute-reader",
                "history-store-seal",
                "sqlite-close",
                "history-store-close-started",
                "history-store-close-completed",
                "host-library-preclose",
                "maintenance-drain-returned",
                "fixture-source-handoff");
            AssertOrdered(
                harness.Journal.Snapshot(),
                "maintenance-drain-returned",
                "fixture-source-handoff",
                "source-host-close-start",
                "host-stop",
                "host-dispose",
                "source-host-close-completed");
            Assert.Equal(
                ConnectionState.Closed,
                harness.GatedContexts.ConnectionState);

            await harness.Coordinator
                .ReleaseSoftwareLaunchMaintenanceAsync();
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
        }
        finally
        {
            firstDrainCancellation.Cancel();
            harness?.GatedContexts.ReleaseOpen();
            if (harness is not null)
            {
                bool allTasksEnded = await JoinCleanupTasksAsync(
                    harness.Journal,
                    ("refresh", refresh),
                    ("first-drain", firstDrain),
                    ("retry-drain", retryDrain),
                    ("close-source", closeSource));
                if (!allTasksEnded)
                {
                    harness.Journal.Add(
                        "owned-harness-retained:in-flight-tasks");
                    cleanupFailure = CombineFailures(
                        cleanupFailure,
                        new TimeoutException(
                            "D2 cleanup tasks did not all end; "
                            + "the owned harness was retained."));
                }
                else
                {
                    try
                    {
                        await harness.Coordinator
                            .ReleaseSoftwareLaunchMaintenanceAsync();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                    try
                    {
                        await harness.DisposeAsync(
                            deleteDatabase: true);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }
            }
        }

        Rethrow(primaryFailure, cleanupFailure);
    }

    private static async Task<bool> JoinCleanupTasksAsync(
        ObservationJournal journal,
        params (string Name, Task? Task)[] tasks)
    {
        using var timeout = new CancellationTokenSource(
            CleanupTimeout);
        bool allEnded = true;
        foreach ((string name, Task? task) in tasks)
        {
            if (task is null)
                continue;
            try
            {
                await task.WaitAsync(timeout.Token);
            }
            catch (Exception)
            {
                if (task.IsCompleted)
                {
                    journal.Add(
                        "cleanup-task-ended:"
                        + name
                        + ":"
                        + (task.IsCanceled
                            ? "canceled"
                            : task.IsFaulted
                                ? "faulted"
                                : "completed"));
                }
                else
                {
                    allEnded = false;
                    journal.Add("cleanup-join-timeout:" + name);
                }
            }
        }
        return allEnded;
    }

    private static void Rethrow(
        Exception? primaryFailure,
        Exception? cleanupFailure)
    {
        if (primaryFailure is not null && cleanupFailure is not null)
        {
            ExceptionDispatchInfo.Capture(
                new AggregateException(
                    primaryFailure,
                    cleanupFailure))
                .Throw();
        }
        if (primaryFailure is not null)
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        if (cleanupFailure is not null)
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
    }

    private static Exception CombineFailures(
        Exception? first,
        Exception second) =>
        first is null
            ? second
            : new AggregateException(first, second);

    private static void AssertOrdered(
        IReadOnlyList<string> events,
        params string[] expected)
    {
        int previous = -1;
        foreach (string token in expected)
        {
            int current = Array.IndexOf(events.ToArray(), token);
            Assert.True(
                current > previous,
                $"Expected '{token}' after index {previous}; observed: "
                + string.Join(",", events));
            previous = current;
        }
    }

    private sealed class ShutdownHarness : IAsyncDisposable
    {
        private ShutdownHarness(
            OwnedHistoryDatabase database,
            ObservationJournal journal,
            GatedReadOnlyDbContextFactory gatedContexts,
            ObservedHistoryQueryStore observedStore,
            PreprocessingHistoryService history,
            ActivityPageViewModel activity,
            RecordingHost host,
            FixtureRootClaimLease sourceLease,
            DesktopManagedSpaceMigrationHost migrationHost,
            AppShutdownCoordinator coordinator)
        {
            Database = database;
            Journal = journal;
            GatedContexts = gatedContexts;
            ObservedStore = observedStore;
            History = history;
            Activity = activity;
            Host = host;
            SourceLease = sourceLease;
            MigrationHost = migrationHost;
            Coordinator = coordinator;
        }

        public OwnedHistoryDatabase Database { get; }

        public ObservationJournal Journal { get; }

        public GatedReadOnlyDbContextFactory GatedContexts { get; }

        public ObservedHistoryQueryStore ObservedStore { get; }

        public PreprocessingHistoryService History { get; }

        public ActivityPageViewModel Activity { get; }

        public RecordingHost Host { get; }

        public FixtureRootClaimLease SourceLease { get; }

        public DesktopManagedSpaceMigrationHost MigrationHost { get; }

        public AppShutdownCoordinator Coordinator { get; }

        public static async Task<ShutdownHarness> CreateAsync(
            CancellationToken cancellationToken)
        {
            var journal = new ObservationJournal();
            OwnedHistoryDatabase database =
                await OwnedHistoryDatabase.CreateAsync(
                    journal,
                    cancellationToken);
            GatedReadOnlyDbContextFactory? gatedContexts = null;
            IHost? innerHost = null;
            RecordingHost? host = null;
            try
            {
                var pathProvider = new FixedAppDataPathProvider(
                    database.DatabasePath);
                gatedContexts =
                    new GatedReadOnlyDbContextFactory(
                        new ReadOnlyDiagnosticDbContextFactory(
                            pathProvider),
                        journal);
                var realStore =
                    new EfPreprocessingHistoryQueryStore(
                        gatedContexts);
                var observedStore =
                    new ObservedHistoryQueryStore(realStore, journal);
                var history =
                    new PreprocessingHistoryService(observedStore);
                ActivityPageViewModel activity =
                    CreateActivityPage(history);
                var libraryContexts =
                    new ReadOnlyTestDbContextFactory(
                        database.DatabasePath);
                var favoriteStore =
                    new EfLibraryFavoriteStore(
                        new UnusedLibraryLifecycleGrantFactory(),
                        libraryContexts);
                var missingStore =
                    new EfLibraryMissingRecordStore(
                        libraryContexts,
                        new UnknownLibraryAvailabilityProbe());

                innerHost = new HostBuilder()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton<
                            IDbContextFactory<MediaDesktopDbContext>>(
                            libraryContexts);
                        services.AddSingleton(favoriteStore);
                        services.AddSingleton<ILibraryFavoriteStore>(
                            favoriteStore);
                        services.AddSingleton(missingStore);
                        services.AddSingleton<ILibraryMissingRecordStore>(
                            missingStore);
                    })
                    .Build();
                host = new RecordingHost(
                    innerHost,
                    journal);
                await host.StartAsync(cancellationToken);

                var operations = new MediaOperationCoordinator();
                var hostStopper = new DesktopHostStopper(host);
                var coordinator = new AppShutdownCoordinator(
                    new NoopMetadataEditorRegistry(),
                    operations,
                    new UiWriteGate(operations),
                    new NoopComicReaderShutdown(),
                    hostStopper,
                    NullLogger<AppShutdownCoordinator>.Instance,
                    new ReadySoftwareLaunchAdmissionGate(),
                    timeout: SignalTimeout,
                    activityPage: activity,
                    mediaDrainObserver: operations);
                var sourceLease = new FixtureRootClaimLease();
                var migrationHost =
                    new DesktopManagedSpaceMigrationHost(sourceLease);
                migrationHost.Attach(
                    new FixtureMigrationHostOperations(
                        sourceLease,
                        coordinator,
                        hostStopper,
                        journal));
                return new ShutdownHarness(
                    database,
                    journal,
                    gatedContexts,
                    observedStore,
                    history,
                    activity,
                    host,
                    sourceLease,
                    migrationHost,
                    coordinator);
            }
            catch (Exception primaryFailure)
            {
                Exception? cleanupFailure = null;
                bool hostDisposed = host is null && innerHost is null;
                bool gateDisposed = gatedContexts is null;
                if (host is not null)
                {
                    try
                    {
                        await host.DisposeAsync();
                        hostDisposed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }
                else if (innerHost is IAsyncDisposable asyncHost)
                {
                    try
                    {
                        await asyncHost.DisposeAsync();
                        hostDisposed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }
                else if (innerHost is not null)
                {
                    try
                    {
                        innerHost.Dispose();
                        hostDisposed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }
                if (gatedContexts is not null)
                {
                    try
                    {
                        gatedContexts.Dispose();
                        gateDisposed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }
                if (hostDisposed && gateDisposed)
                {
                    try
                    {
                        await database.DisposeAsync();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure = CombineFailures(
                            cleanupFailure,
                            exception);
                    }
                }

                if (cleanupFailure is not null)
                {
                    journal.Add(
                        "harness-create-cleanup-failed:"
                        + cleanupFailure.GetType().FullName);
                }
                ExceptionDispatchInfo.Capture(primaryFailure).Throw();
                throw;
            }
        }

        public ValueTask DisposeAsync() =>
            DisposeAsync(deleteDatabase: true);

        public async ValueTask DisposeAsync(bool deleteDatabase)
        {
            Exception? cleanupFailure = null;
            bool hostDisposed = false;
            bool gateDisposed = false;
            GatedContexts.ReleaseOpen();
            try
            {
                Activity.CancelPendingOperation();
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(
                    cleanupFailure,
                    exception);
            }
            try
            {
                await Host.DisposeAsync();
                hostDisposed = true;
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(
                    cleanupFailure,
                    exception);
            }
            try
            {
                GatedContexts.Dispose();
                gateDisposed = true;
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(
                    cleanupFailure,
                    exception);
            }
            try
            {
                await SourceLease.DisposeAsync();
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(
                    cleanupFailure,
                    exception);
            }
            if (deleteDatabase && hostDisposed && gateDisposed)
            {
                try
                {
                    await Database.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure = CombineFailures(
                        cleanupFailure,
                        exception);
                }
            }
            if (cleanupFailure is not null)
            {
                ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
            }
        }

        private static ActivityPageViewModel CreateActivityPage(
            IPreprocessingHistoryService history)
        {
            var startup = new ReadyStartupCoordinator();
            return new ActivityPageViewModel(
                new EmptyCurrentActivityService(),
                new UnusedNavigationAdapter(),
                UiStringTestData.FromResources("en-US"),
                new ShellViewModel(startup),
                history);
        }
    }

    private sealed class OwnedHistoryDatabase : IAsyncDisposable
    {
        private bool _disposed;

        private OwnedHistoryDatabase(
            string rootDirectory,
            string databasePath)
        {
            RootDirectory = rootDirectory;
            DatabasePath = databasePath;
        }

        public string RootDirectory { get; }

        public string DatabasePath { get; }

        public static async Task<OwnedHistoryDatabase> CreateAsync(
            ObservationJournal journal,
            CancellationToken cancellationToken)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "tracefold-d4-history-shutdown-"
                + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string databasePath = Path.Combine(
                root,
                "history.db");
            try
            {
                var options =
                    new DbContextOptionsBuilder<MediaDesktopDbContext>()
                        .UseSqlite(
                            new SqliteConnectionStringBuilder
                            {
                                DataSource = databasePath,
                                Mode = SqliteOpenMode.ReadWriteCreate,
                                Pooling = false
                            }.ToString())
                        .Options;
                await using var context =
                    new MediaDesktopDbContext(options);
                await context.Database.MigrateAsync(cancellationToken);
                await SeedAsync(
                    context,
                    journal,
                    cancellationToken);
                return new OwnedHistoryDatabase(
                    root,
                    databasePath);
            }
            catch
            {
                Directory.Delete(root, recursive: true);
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                Directory.Delete(
                    RootDirectory,
                    recursive: true);
            }
            return ValueTask.CompletedTask;
        }

        private static async Task SeedAsync(
            MediaDesktopDbContext context,
            ObservationJournal journal,
            CancellationToken cancellationToken)
        {
            DateTimeOffset now = new(
                2026,
                11,
                20,
                13,
                0,
                0,
                TimeSpan.Zero);
            string storedNow = now.ToString(
                "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
                CultureInfo.InvariantCulture);
            Guid inboxId = Guid.NewGuid();
            Guid planId = Guid.NewGuid();
            Guid jobId = Guid.NewGuid();

            await context.Database.OpenConnectionAsync(
                cancellationToken);
            var connection =
                (SqliteConnection)context.Database.GetDbConnection();
            await using SqliteCommand command =
                connection.CreateCommand();
            command.CommandText = """
                PRAGMA foreign_keys=ON;

                INSERT INTO inbox_items
                    (id, state, media_kind, actual_filename,
                     grouping_rule, required_capability, error_code,
                     is_retryable, created_at_utc, updated_at_utc)
                VALUES
                    ($inbox_id, 'ready_to_tag', 'video',
                     'shutdown-history.mp4', 'direct_media', NULL,
                     NULL, 0, $now, $now);

                INSERT INTO processing_plans
                    (id, capability, created_at_utc, inbox_item_id,
                     output_filename, processor_display_name,
                     processor_key, processor_version, step_keys_json,
                     work_directory_relative_path)
                VALUES
                    ($plan_id, 'mp4_m4a_merge', $now, $inbox_id,
                     'shutdown-history-merged.mp4', 'Test processor',
                     'test.merge', '1', '[]', 'work/shutdown');

                INSERT INTO processing_jobs
                    (id, plan_id, inbox_item_id, active_inbox_item_id,
                     attempt, status, current_step_key, progress_percent,
                     error_code, is_retryable, correlation_id,
                     queued_at_utc, started_at_utc, finished_at_utc,
                     updated_at_utc)
                VALUES
                    ($job_id, $plan_id, $inbox_id, NULL, 1, 'succeeded',
                     'publish', 100, NULL, 0, 'shutdown-test',
                     $now, $now, $now, $now);

                INSERT INTO processed_outputs
                    (job_id, inbox_item_id, active_inbox_item_id,
                     relative_path, size, last_write_time_utc, sha256,
                     duration_ticks, has_video, has_audio, is_valid)
                VALUES
                    ($job_id, $inbox_id, NULL, 'outputs/shutdown-history.mp4',
                     1, $now, $sha256, 1, 1, 1, 1);
                """;
            command.Parameters.AddWithValue(
                "$inbox_id",
                inboxId.ToString("D"));
            command.Parameters.AddWithValue(
                "$plan_id",
                planId.ToString("D"));
            command.Parameters.AddWithValue(
                "$job_id",
                jobId.ToString("D"));
            command.Parameters.AddWithValue("$now", storedNow);
            command.Parameters.AddWithValue(
                "$sha256",
                new string('B', 64));
            int changed = await command.ExecuteNonQueryAsync(
                cancellationToken);
            Assert.Equal(4, changed);
            journal.Add("schema-seeded");
        }
    }

    private sealed class GatedReadOnlyDbContextFactory(
        IReadOnlyDiagnosticDbContextFactory inner,
        ObservationJournal journal)
        : IReadOnlyDiagnosticDbContextFactory, IDisposable
    {
        private readonly ManualResetEventSlim _releaseOpen = new(false);
        private int _heldOpen;
        private ConnectionState _connectionState =
            ConnectionState.Closed;

        public TaskCompletionSource ConnectionOpened { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ConnectionClosed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConnectionState ConnectionState
        {
            get
            {
                lock (journal)
                    return _connectionState;
            }
        }

        public async ValueTask<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            MediaDesktopDbContext context =
                await inner.CreateDbContextAsync(cancellationToken);
            var connection =
                (SqliteConnection)context.Database.GetDbConnection();
            connection.StateChange += (_, change) =>
            {
                lock (journal)
                {
                    _connectionState = change.CurrentState;
                }
                if (change.CurrentState == ConnectionState.Open
                    && Interlocked.Exchange(ref _heldOpen, 1) == 0)
                {
                    // The store resumes toward command creation and
                    // ExecuteReader only after this Open-state handler returns.
                    journal.Add("sqlite-open-before-execute-reader");
                    ConnectionOpened.TrySetResult();
                    _releaseOpen.Wait();
                }
                else if (change.CurrentState == ConnectionState.Closed)
                {
                    journal.Add("sqlite-close");
                    ConnectionClosed.TrySetResult();
                }
            };
            return context;
        }

        public void ReleaseOpen()
        {
            _releaseOpen.Set();
        }

        public void Dispose()
        {
            _releaseOpen.Set();
            _releaseOpen.Dispose();
        }
    }

    private sealed class ObservedHistoryQueryStore(
        IPreprocessingHistoryQueryStore inner,
        ObservationJournal journal)
        : IPreprocessingHistoryQueryStore
    {
        public TaskCompletionSource SealObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CloseStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CloseCompleted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PreprocessingHistoryStorePage> ReadPageAsync(
            PreprocessingHistoryPageRequest request,
            CancellationToken cancellationToken) =>
            inner.ReadPageAsync(request, cancellationToken);

        public Task<PreprocessingHistoryRow?> FindByJobIdAsync(
            Guid jobId,
            CancellationToken cancellationToken) =>
            inner.FindByJobIdAsync(jobId, cancellationToken);

        public Task<PreprocessingHistoryInboxItemHistory>
            FindByInboxItemIdAsync(
                Guid inboxItemId,
                int maximumAttempts,
                CancellationToken cancellationToken) =>
            inner.FindByInboxItemIdAsync(
                inboxItemId,
                maximumAttempts,
                cancellationToken);

        public Task<PreprocessingHistoryInboxItemStorePage>
            ReadInboxItemPageAsync(
                PreprocessingHistoryInboxItemPageRequest request,
                CancellationToken cancellationToken) =>
            inner.ReadInboxItemPageAsync(request, cancellationToken);

        public bool TrySealForShutdown()
        {
            bool result = inner.TrySealForShutdown();
            journal.Add("history-store-seal");
            SealObserved.TrySetResult();
            return result;
        }

        public async ValueTask<PreprocessingHistoryCloseObservation>
            CloseForShutdownAsync(CancellationToken cancellationToken)
        {
            CloseStarted.TrySetResult();
            journal.Add("history-store-close-started");
            PreprocessingHistoryCloseObservation observation =
                await inner.CloseForShutdownAsync(cancellationToken);
            journal.Add("history-store-close-completed");
            CloseCompleted.TrySetResult();
            return observation;
        }
    }

    private sealed class FixtureMigrationHostOperations(
        FixtureRootClaimLease sourceLease,
        AppShutdownCoordinator coordinator,
        DesktopHostStopper hostStopper,
        ObservationJournal journal) : IDesktopManagedSpaceMigrationHostOperations
    {
        public Task SealSourceAdmissionAsync(
            CancellationToken cancellationToken) =>
            coordinator.SealSourceAdmissionForMaintenanceAsync(
                cancellationToken);

        public Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(
            CancellationToken cancellationToken) =>
            coordinator.DrainSourceForMaintenanceAsync(
                sourceLease.Reference,
                cancellationToken);

        public Task AcknowledgeSourceHandoffAsync(
            IRootClaimLease actualSourceLease,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(actualSourceLease, sourceLease))
            {
                throw new InvalidOperationException(
                    "space.migration.source_lease_mismatch");
            }
            journal.Add("fixture-source-handoff");
            return Task.CompletedTask;
        }

        public async Task CloseSourceAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.Add("source-host-close-start");
            await hostStopper.StopAsync(CancellationToken.None);
            journal.Add("source-host-close-completed");
        }

        public Task ActivateTargetAsync(
            IRootClaimLease targetLease,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task CloseUnconfirmedTargetAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixtureRootClaimLease : IRootClaimLease
    {
        public FixtureRootClaimLease()
        {
            SpaceId spaceId = new(Guid.NewGuid());
            RootIdentity rootIdentity = new(
                1,
                new string('A', 32));
            Context = new SpaceContext(
                new SpaceDescriptor(
                    spaceId,
                    "Shutdown fixture space"),
                new RootIdentitySnapshot(
                    rootIdentity,
                    Path.Combine(
                        Path.GetTempPath(),
                        "tracefold-shutdown-source"),
                    [],
                    ancestryVerified: true),
                new string('D', 64));
            Reference = new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Context.SpaceId,
                rootIdentity);
        }

        public SpaceContext Context { get; }

        public RootClaimLeaseReference Reference { get; }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() =>
            ValueTask.CompletedTask;
    }

    private sealed class FixedAppDataPathProvider(string databasePath)
        : IAppDataPathProvider
    {
        public AppDataPaths GetPaths() => new(
            Path.GetDirectoryName(databasePath)!,
            databasePath,
            Path.Combine(Path.GetDirectoryName(databasePath)!, "logs"),
            Path.Combine(Path.GetDirectoryName(databasePath)!, "work"));
    }

    private sealed class ReadOnlyTestDbContextFactory
        : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext> _options;

        public ReadOnlyTestDbContextFactory(string databasePath)
        {
            _options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    new SqliteConnectionStringBuilder
                    {
                        DataSource = databasePath,
                        Mode = SqliteOpenMode.ReadOnly,
                        Pooling = false
                    }.ToString())
                .Options;
        }

        public MediaDesktopDbContext CreateDbContext() =>
            new(_options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class RecordingHost(
        IHost inner,
        ObservationJournal journal) : IHost
    {
        private readonly RecordingServiceProvider _services =
            new(inner.Services, journal);
        private int _stopped;
        private int _disposed;

        public IServiceProvider Services => _services;

        public int StopCount => Volatile.Read(ref _stopped);

        public int DisposeCount => Volatile.Read(ref _disposed);

        public Task StartAsync(CancellationToken cancellationToken)
        {
            journal.Add("host-start");
            return inner.StartAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 0)
                journal.Add("host-stop");
            return inner.StopAsync(cancellationToken);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                journal.Add("host-dispose");
                inner.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                journal.Add("host-dispose");
                if (inner is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync();
                else
                    inner.Dispose();
            }
        }
    }

    private sealed class RecordingServiceProvider(
        IServiceProvider inner,
        ObservationJournal journal) : IServiceProvider
    {
        private int _reportedSourceCloseGate;

        public object? GetService(Type serviceType)
        {
            if ((serviceType == typeof(ILibraryFavoriteStore)
                    || serviceType == typeof(EfLibraryFavoriteStore)
                    || serviceType == typeof(ILibraryMissingRecordStore)
                    || serviceType == typeof(EfLibraryMissingRecordStore))
                && Interlocked.Exchange(
                    ref _reportedSourceCloseGate,
                    1) == 0)
            {
                journal.Add("host-library-preclose");
            }
            return inner.GetService(serviceType);
        }
    }

    private sealed class ObservationJournal
    {
        private readonly List<string> _events = [];

        public void Add(string value)
        {
            lock (_events)
                _events.Add(value);
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_events)
                return Array.AsReadOnly(_events.ToArray());
        }
    }

    private sealed class EmptyCurrentActivityService
        : ICurrentActivityService
    {
        public Task<CurrentActivitySnapshot> RefreshAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new CurrentActivitySnapshot(
                CurrentActivityStatus.Succeeded,
                [],
                Summary: null,
                CurrentActivityReadStatus.Succeeded,
                CurrentActivityReadStatus.Succeeded,
                HasMoreInboxItems: false,
                Issues: []));
        }
    }

    private sealed class UnusedNavigationAdapter
        : ISearchNavigationAdapter
    {
        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ReadyStartupCoordinator
        : IStartupCoordinator
    {
        public StartupStatus Current { get; } =
            new(StartupState.Ready, "ready", []);

        public event EventHandler<StartupStatus>? StatusChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NoopMetadataEditorRegistry
        : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor)
        {
        }

        public Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class NoopComicReaderShutdown
        : IComicReaderShutdown
    {
        public Task<bool> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(true);
        }
    }

    private sealed class ReadySoftwareLaunchAdmissionGate
        : ISoftwareLaunchAdmissionGate
    {
        private static SoftwareLaunchAdmissionSealObservation Ready() =>
            new(
                SoftwareLaunchAdmissionState.Ready,
                new(
                    SoftwareLaunchLedgerActivityState.Clear,
                    []));

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ISoftwareLaunchMaintenanceLease>(
                new ReadyMaintenanceLease());
        }

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Ready());
        }
    }

    private sealed class ReadyMaintenanceLease
        : ISoftwareLaunchMaintenanceLease
    {
        public SoftwareLaunchAdmissionSealObservation Observation { get; } =
            new(
                SoftwareLaunchAdmissionState.Ready,
                new(
                    SoftwareLaunchLedgerActivityState.Clear,
                    []));

        public ValueTask DisposeAsync() =>
            ValueTask.CompletedTask;
    }

    private sealed class UnusedLibraryLifecycleGrantFactory
        : ILibraryLifecycleHostGrantFactory
    {
        public ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnknownLibraryAvailabilityProbe
        : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<string> relativePaths,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                relativePaths
                    .Select(_ => LibraryAssetAvailability.Unknown)
                    .ToArray());
        }
    }
}
