using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

/// <summary>
/// Owned SQLite definitions only. No process is created, observed or signalled,
/// and no software payload or host root is opened.
/// </summary>
public sealed class SoftwareLaunchLedgerStoreTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 30, 21, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Empty_activity_observation_is_complete()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());

        SoftwareLaunchLedgerActivityObservation observation =
            await store.ReadNonterminalAsync(
                new SoftwareLaunchLedgerActivityQuery(),
                TestContext.Current.CancellationToken);

        Assert.True(observation.ObservationComplete);
        Assert.Empty(observation.Records);
    }

    [Fact]
    public async Task Activity_observation_orders_mixed_offsets_by_utc_instant()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid laterId = Guid.NewGuid();
        Guid earlierId = Guid.NewGuid();
        Guid middleId = Guid.NewGuid();
        DateTimeOffset later =
            new(2026, 1, 1, 4, 0, 0, TimeSpan.FromHours(-5));
        DateTimeOffset earlier =
            new(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(2));
        DateTimeOffset middle =
            new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        (Guid LaunchId, DateTimeOffset RecordedAtUtc)[] starts =
        [
            (laterId, later),
            (earlierId, earlier),
            (middleId, middle)
        ];

        foreach (var (launchId, recordedAtUtc) in starts)
        {
            await store.RecordStartingAsync(
                new(
                    SoftwareLaunchLedgerIntent.FromPlan(launchId, plan),
                    recordedAtUtc),
                TestContext.Current.CancellationToken);
        }

        SoftwareLaunchLedgerActivityObservation observation =
            await store.ReadNonterminalAsync(
                new(plan.PackageId, plan.MediaAssetId),
                TestContext.Current.CancellationToken);

        Assert.True(observation.ObservationComplete);
        Assert.Equal(
            new[] { earlierId, middleId, laterId },
            observation.Records
                .Select(record => record.Intent.LaunchId)
                .ToArray());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(65536, true)]
    [InlineData(65537, false)]
    public void Activity_observation_limit_remains_fail_closed(
        int rowCount,
        bool complete)
    {
        Assert.Equal(
            complete,
            EfSoftwareLaunchLedgerStore
                .IsActivityObservationComplete(rowCount));
    }

    [Fact]
    public async Task Starting_persists_both_fingerprints_and_exact_intent()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);

        SoftwareLaunchLedgerWriteResult result =
            await store.RecordStartingAsync(
                new(intent, Now),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SoftwareLaunchLedgerWriteDisposition.Created,
            result.Disposition);
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            result.Record.State);
        Assert.Equal(intent, result.Record.Intent);
        SoftwareLaunchLedgerRecord loaded =
            Assert.IsType<SoftwareLaunchLedgerRecord>(
                await store.FindAsync(
                    launchId,
                    TestContext.Current.CancellationToken));
        Assert.Equal(intent, loaded.Intent);
        Assert.NotEqual(
            loaded.Intent.ConfigFingerprint,
            loaded.Intent.ImportFingerprint);
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        SoftwareLaunchOperationRow row =
            await context.SoftwareLaunchOperations.SingleAsync(
                item => item.LaunchId == launchId,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            intent.ConfigFingerprint,
            row.ConfigFingerprint);
        Assert.Equal(
            intent.ImportFingerprint,
            row.ImportFingerprint);
        SoftwareLaunchTransitionRow start =
            await context.SoftwareLaunchTransitions.SingleAsync(
                item => item.LaunchId == launchId,
                TestContext.Current.CancellationToken);
        Assert.Equal(intent.ConfigFingerprint,
            start.ConfigFingerprint);
    }

    [Fact]
    public async Task Created_suspended_persists_process_metadata_and_is_nonterminal()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);
        Guid transitionId = Guid.NewGuid();
        var metadata = new SoftwareLaunchProcessMetadata(
            1234,
            638000000000000000,
            "job-created-suspended");
        var createdTransition =
            new SoftwareLaunchCreatedSuspendedTransition(
                transitionId,
                launchId,
                0,
                Now.AddSeconds(1),
                metadata);

        SoftwareLaunchLedgerWriteResult created =
            await store.AppendTransitionAsync(
                createdTransition,
                TestContext.Current.CancellationToken);
        SoftwareLaunchLedgerWriteResult repeated =
            await store.AppendTransitionAsync(
                createdTransition,
                TestContext.Current.CancellationToken);
        SoftwareLaunchLedgerActivityObservation activity =
            await store.ReadNonterminalAsync(
                new(plan.PackageId, plan.MediaAssetId),
                TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.CreatedSuspended,
            created.Record.State);
        Assert.Equal(1, created.Record.Revision);
        Assert.Equal(metadata, created.Record.ProcessMetadata);
        Assert.Equal(SoftwareLaunchLedgerWriteDisposition.Idempotent,
            repeated.Disposition);
        Assert.Equal(created.Record, repeated.Record);
        SoftwareLaunchLedgerRecord observed =
            Assert.Single(activity.Records);
        Assert.True(activity.ObservationComplete);
        Assert.Equal(SoftwareLaunchLedgerState.CreatedSuspended,
            observed.State);
        Assert.Equal(metadata, observed.ProcessMetadata);

        SoftwareLaunchLedgerWriteResult running =
            await store.AppendTransitionAsync(
                new SoftwareLaunchRunningTransition(
                    Guid.NewGuid(),
                    launchId,
                    1,
                    Now.AddSeconds(2)),
                TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchLedgerState.Running,
            running.Record.State);
        Assert.Equal(2, running.Record.Revision);
        Assert.Equal(metadata, running.Record.ProcessMetadata);

        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        SoftwareLaunchOperationRow operation =
            await context.SoftwareLaunchOperations.SingleAsync(
                item => item.LaunchId == launchId,
                TestContext.Current.CancellationToken);
        SoftwareLaunchTransitionRow transition =
            await context.SoftwareLaunchTransitions.SingleAsync(
                item => item.TransitionId == transitionId,
                TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchLedgerState.Running, operation.State);
        Assert.Equal(metadata.ProcessId, operation.ProcessId);
        Assert.Equal(metadata.ProcessCreationTimeUtcFileTime,
            operation.ProcessCreationTimeUtcFileTime);
        Assert.Equal(metadata.JobReference, operation.JobReference);
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            transition.PreviousState);
        Assert.Equal(SoftwareLaunchLedgerState.CreatedSuspended,
            transition.TargetState);
        Assert.Equal(metadata.ProcessId, transition.ProcessId);
        Assert.Equal(metadata.ProcessCreationTimeUtcFileTime,
            transition.ProcessCreationTimeUtcFileTime);
        Assert.Equal(metadata.JobReference, transition.JobReference);
    }

    [Fact]
    public async Task Database_rejects_created_suspended_with_null_pid_or_birth()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);
        Guid missingPidTransitionId = Guid.NewGuid();
        Guid missingBirthTransitionId = Guid.NewGuid();

        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            database.ExecuteSqlAsync(
                $"""
                UPDATE software_launch_operations
                SET state = 'createdsuspended',
                    revision = 1,
                    process_id = NULL,
                    process_creation_time_utc_file_time = 638000000000000000,
                    job_reference = 'launch:test',
                    updated_at_utc = '{Now.AddSeconds(1):O}'
                WHERE launch_id = '{launchId:D}'
                """));
        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            database.ExecuteSqlAsync(
                $"""
                UPDATE software_launch_operations
                SET state = 'createdsuspended',
                    revision = 1,
                    process_id = 1234,
                    process_creation_time_utc_file_time = NULL,
                    job_reference = 'launch:test',
                    updated_at_utc = '{Now.AddSeconds(1):O}'
                WHERE launch_id = '{launchId:D}'
                """));
        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            database.ExecuteSqlAsync(
                $"""
                INSERT INTO software_launch_transitions (
                    transition_id,
                    launch_id,
                    config_fingerprint,
                    previous_state,
                    target_state,
                    expected_revision,
                    result_revision,
                    recorded_at_utc,
                    process_id,
                    process_creation_time_utc_file_time,
                    job_reference)
                VALUES (
                    '{missingPidTransitionId:D}',
                    '{launchId:D}',
                    '{intent.ConfigFingerprint}',
                    'starting',
                    'createdsuspended',
                    0,
                    1,
                    '{Now.AddSeconds(1):O}',
                    NULL,
                    638000000000000000,
                    'launch:test')
                """));
        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            database.ExecuteSqlAsync(
                $"""
                INSERT INTO software_launch_transitions (
                    transition_id,
                    launch_id,
                    config_fingerprint,
                    previous_state,
                    target_state,
                    expected_revision,
                    result_revision,
                    recorded_at_utc,
                    process_id,
                    process_creation_time_utc_file_time,
                    job_reference)
                VALUES (
                    '{missingBirthTransitionId:D}',
                    '{launchId:D}',
                    '{intent.ConfigFingerprint}',
                    'starting',
                    'createdsuspended',
                    0,
                    1,
                    '{Now.AddSeconds(1):O}',
                    1234,
                    NULL,
                    'launch:test')
                """));

        SoftwareLaunchLedgerRecord unchanged =
            Assert.IsType<SoftwareLaunchLedgerRecord>(
                await store.FindAsync(
                    launchId,
                    TestContext.Current.CancellationToken));
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            unchanged.State);
        Assert.Equal(0, unchanged.Revision);
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        Assert.False(await context.SoftwareLaunchTransitions.AnyAsync(
            item => item.TransitionId == missingPidTransitionId
                || item.TransitionId == missingBirthTransitionId,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Database_forbids_starting_to_running_without_suspended_ack()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);
        Guid rejectedTransitionId = Guid.NewGuid();

        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            database.ExecuteSqlAsync(
                $"""
                INSERT INTO software_launch_transitions (
                    transition_id,
                    launch_id,
                    config_fingerprint,
                    previous_state,
                    target_state,
                    expected_revision,
                    result_revision,
                    recorded_at_utc)
                VALUES (
                    '{rejectedTransitionId:D}',
                    '{launchId:D}',
                    '{intent.ConfigFingerprint}',
                    'starting',
                    'running',
                    0,
                    1,
                    '{Now.AddSeconds(1):O}')
                """));

        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        Assert.False(await context.SoftwareLaunchTransitions.AnyAsync(
            item => item.TransitionId == rejectedTransitionId,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Exact_start_repeats_idempotently_and_each_fingerprint_conflicts()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        SoftwareLaunchLedgerStart start = new(intent, Now);
        await store.RecordStartingAsync(
            start,
            TestContext.Current.CancellationToken);

        SoftwareLaunchLedgerWriteResult repeat =
            await store.RecordStartingAsync(
                start,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            SoftwareLaunchLedgerWriteDisposition.Idempotent,
            repeat.Disposition);

        foreach (SoftwareLaunchLedgerIntent changed in
                 new[]
                 {
                     intent with
                     {
                         ConfigFingerprint = new string('1', 64)
                     },
                     intent with
                     {
                         ImportFingerprint = new string('2', 64)
                     }
                 })
        {
            SoftwareLaunchLedgerException error =
                await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
                    () => store.RecordStartingAsync(
                        new(changed, Now.AddSeconds(1)),
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.IntentConflict,
                error.Code);
        }
    }

    [Fact]
    public async Task Terminal_evidence_must_bind_to_the_current_launch_and_config()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);

        foreach (SoftwareLaunchControlledTreeExitEvidence evidence in
                 new SoftwareLaunchControlledTreeExitEvidence[]
                 {
                     new(
                         Guid.NewGuid(),
                         Guid.NewGuid(),
                         intent.ConfigFingerprint,
                         0),
                     new(
                         Guid.NewGuid(),
                         launchId,
                         new string('3', 64),
                         0)
                 })
        {
            SoftwareLaunchLedgerException error =
                await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
                    () => store.AppendTransitionAsync(
                        new SoftwareLaunchExitedTransition(
                            Guid.NewGuid(),
                            launchId,
                            0,
                            Now.AddSeconds(1),
                            evidence),
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidTransition,
                error.Code);
        }

        Guid evidenceId = Guid.NewGuid();
        Guid transitionId = Guid.NewGuid();
        SoftwareLaunchLedgerWriteResult exited =
            await store.AppendTransitionAsync(
                new SoftwareLaunchExitedTransition(
                    transitionId,
                    launchId,
                    0,
                    Now.AddSeconds(1),
                    new(
                        evidenceId,
                        launchId,
                        intent.ConfigFingerprint,
                        ExitCode: 0)),
                TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchLedgerState.Exited,
            exited.Record.State);
        Assert.Equal(evidenceId,
            exited.Record.TreeExitEvidence!.EvidenceId);
        Assert.Equal(launchId,
            exited.Record.TreeExitEvidence.LaunchId);
        Assert.Equal(intent.ConfigFingerprint,
            exited.Record.TreeExitEvidence.ConfigFingerprint);
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        SoftwareLaunchOperationRow operation =
            await context.SoftwareLaunchOperations.SingleAsync(
                item => item.LaunchId == launchId,
                TestContext.Current.CancellationToken);
        SoftwareLaunchTransitionRow transition =
            await context.SoftwareLaunchTransitions.SingleAsync(
                item => item.TransitionId == transitionId,
                TestContext.Current.CancellationToken);
        Assert.Equal(launchId,
            operation.TreeExitEvidenceLaunchId);
        Assert.Equal(intent.ConfigFingerprint,
            operation.TreeExitEvidenceConfigFingerprint);
        Assert.Equal(launchId,
            transition.TreeExitEvidenceLaunchId);
        Assert.Equal(intent.ConfigFingerprint,
            transition.TreeExitEvidenceConfigFingerprint);
    }

    [Fact]
    public async Task No_process_evidence_is_bound_and_persisted_durably()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);
        Guid evidenceId = Guid.NewGuid();

        SoftwareLaunchLedgerWriteResult result =
            await store.AppendTransitionAsync(
                new SoftwareLaunchNotStartedTransition(
                    Guid.NewGuid(),
                    launchId,
                    0,
                    Now.AddSeconds(1),
                    new(
                        evidenceId,
                        launchId,
                        intent.ConfigFingerprint,
                        SoftwareLaunchNotStartedReason
                            .RejectedBeforeProcessCreation)),
                TestContext.Current.CancellationToken);
        SoftwareLaunchLedgerRecord loaded =
            Assert.IsType<SoftwareLaunchLedgerRecord>(
                await store.FindAsync(
                    launchId,
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwareLaunchLedgerState.NotStarted,
            result.Record.State);
        Assert.Equal(evidenceId,
            loaded.NoProcessEvidence!.EvidenceId);
        Assert.Equal(launchId,
            loaded.NoProcessEvidence.LaunchId);
        Assert.Equal(intent.ConfigFingerprint,
            loaded.NoProcessEvidence.ConfigFingerprint);
    }

    [Fact]
    public async Task Transition_id_is_idempotent_only_for_identical_payload()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);
        var metadata = new SoftwareLaunchProcessMetadata(
            1234,
            638000000000000000,
            "job-test");
        await store.AppendTransitionAsync(
            new SoftwareLaunchCreatedSuspendedTransition(
                Guid.NewGuid(),
                launchId,
                0,
                Now.AddSeconds(1),
                metadata),
            TestContext.Current.CancellationToken);
        Guid transitionId = Guid.NewGuid();
        var running = new SoftwareLaunchRunningTransition(
            transitionId,
            launchId,
            1,
            Now.AddSeconds(2),
            metadata);

        SoftwareLaunchLedgerWriteResult first =
            await store.AppendTransitionAsync(
                running,
                TestContext.Current.CancellationToken);
        SoftwareLaunchLedgerWriteResult repeat =
            await store.AppendTransitionAsync(
                running,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            SoftwareLaunchLedgerWriteDisposition.Transitioned,
            first.Disposition);
        Assert.Equal(
            SoftwareLaunchLedgerWriteDisposition.Idempotent,
            repeat.Disposition);

        SoftwareLaunchLedgerException conflict =
            await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
                () => store.AppendTransitionAsync(
                    running with
                    {
                        ProcessMetadata =
                            new(5678, 638000000000000001, "job-other")
                    },
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            SoftwareLaunchLedgerErrorCode.TransitionConflict,
            conflict.Code);
    }

    [Fact]
    public async Task Activity_query_is_pair_filtered_and_revision_is_a_concurrency_token()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);

        SoftwareLaunchLedgerActivityObservation observation =
            await store.ReadNonterminalAsync(
                new(plan.PackageId, plan.MediaAssetId),
                TestContext.Current.CancellationToken);

        Assert.True(observation.ObservationComplete);
        Assert.Equal(launchId,
            Assert.Single(observation.Records).Intent.LaunchId);
        await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
            () => store.ReadNonterminalAsync(
                new(plan.PackageId, null),
                TestContext.Current.CancellationToken));
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        IProperty revision = context.Model
            .FindEntityType(typeof(SoftwareLaunchOperationRow))!
            .FindProperty(nameof(SoftwareLaunchOperationRow.Revision))!;
        Assert.True(revision.IsConcurrencyToken);
    }

    [Fact]
    public async Task Database_rejects_cross_launch_terminal_evidence_binding()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        SoftwareLaunchPlan plan = await SeedLaunchablePlanAsync(database);
        var store = new EfSoftwareLaunchLedgerStore(
            database.CreateContextFactory());
        Guid launchId = Guid.NewGuid();
        SoftwareLaunchLedgerIntent intent =
            SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
        await store.RecordStartingAsync(
            new(intent, Now),
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            database.ExecuteSqlAsync(
                $"""
                UPDATE software_launch_operations
                SET state = 'exited',
                    revision = 1,
                    tree_exit_evidence_id = '{Guid.NewGuid():D}',
                    tree_exit_evidence_launch_id = '{Guid.NewGuid():D}',
                    tree_exit_evidence_config_fingerprint =
                        '{intent.ConfigFingerprint}',
                    updated_at_utc = '{Now.AddSeconds(1):O}'
                WHERE launch_id = '{launchId:D}'
                """));

        SoftwareLaunchLedgerRecord unchanged =
            Assert.IsType<SoftwareLaunchLedgerRecord>(
                await store.FindAsync(
                    launchId,
                    TestContext.Current.CancellationToken));
        Assert.Equal(SoftwareLaunchLedgerState.Starting,
            unchanged.State);
        Assert.Equal(0, unchanged.Revision);
    }

    private static async Task<SoftwareLaunchPlan> SeedLaunchablePlanAsync(
        TestMediaDatabase database)
    {
        Guid assetId = Guid.NewGuid();
        Guid importOperationId = Guid.NewGuid();
        Guid publicationId = Guid.NewGuid();
        string payloadRelative =
            ".tracefold-software-publication-"
            + publicationId.ToString("N")
            + "/payload";
        string executableSha = new string('A', 64);
        string importFingerprint = new string('F', 64);
        SoftwareLaunchManifestEntry[] manifestEntries =
        [
            new(
                0,
                "bin",
                SoftwareEntryKind.Directory,
                0,
                null),
            new(
                1,
                "bin/app.exe",
                SoftwareEntryKind.File,
                3,
                executableSha)
        ];
        string payloadSha =
            SoftwareTargetPayloadPlanner.ComputePayloadSha256(
                manifestEntries
                    .Select(entry => new SoftwareTargetPayloadEntry(
                        entry.RelativePath,
                        entry.Kind,
                        entry.Length,
                        entry.Sha256))
                    .ToArray());
        await using (MediaDesktopDbContext context =
                     database.CreateContextFactory().CreateDbContext())
        {
            var asset = new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.Software,
                ActualFilename = "app.exe",
                RelativePath = payloadRelative + "/bin/app.exe",
                NormalizedRelativePath =
                    (payloadRelative + "/bin/app.exe")
                    .ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Software,
                DisplayName = "Example",
                Size = 3,
                Sha256 = executableSha,
                MetadataVersion = 0,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now,
            };
            var import = new SoftwareImportOperationRow
            {
                ImportOperationId = importOperationId,
                PackageId = assetId,
                IntentFingerprint = importFingerprint,
                IntentJson = "{}",
                State = SoftwareImportState.Committed,
                CommitKnowledge =
                    SoftwareImportCommitKnowledge.Confirmed,
                PublicationId = publicationId,
                ContainerRelativePath = payloadRelative[
                    ..payloadRelative.IndexOf('/')],
                PlannedPayloadRelativePath = payloadRelative,
                NormalizedPayloadRelativePath =
                    payloadRelative.ToUpperInvariant(),
                ObservedPayloadRelativePath = payloadRelative,
                PayloadSha256 = payloadSha,
                PayloadVersion = 1,
                PublishedVerifiedAtUtc = Now,
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now,
                CommittedAtUtc = Now,
            };
            var package = new SoftwarePackageRow
            {
                AssetId = assetId,
                ImportOperationId = importOperationId,
                StageOperationId = Guid.NewGuid(),
                PublicationId = publicationId,
                SourceKind = SoftwarePackageSourceKind.Directory,
                SourceFullPath = @"T:\fixture\software",
                SourceInventorySha256 = new string('D', 64),
                RelativePayloadPath = payloadRelative,
                NormalizedRelativePath =
                    payloadRelative.ToUpperInvariant(),
                PayloadSha256 = payloadSha,
                PayloadVersion = 1,
                TotalFileBytes = 3,
                FileCount = 1,
                DirectoryCount = 1,
                ContainerVolumeSerialNumber =
                    "0000000000001234",
                ContainerFileId = new string('1', 32),
                TargetPayloadVolumeSerialNumber =
                    "0000000000001234",
                TargetPayloadFileId = new string('2', 32),
                PublishedAtUtc = Now,
                Asset = asset,
            };
            package.Entries.Add(new()
            {
                AssetId = assetId,
                RawOrdinal = 0,
                RelativePath = "bin",
                CollisionKey = "BIN",
                Kind = SoftwareEntryKind.Directory,
            });
            package.Entries.Add(new()
            {
                AssetId = assetId,
                RawOrdinal = 1,
                RelativePath = "bin/app.exe",
                CollisionKey = "BIN/APP.EXE",
                Kind = SoftwareEntryKind.File,
                Length = 3,
                Sha256 = executableSha,
            });
            package.LaunchEntries.Add(new()
            {
                AssetId = assetId,
                Ordinal = 0,
                RelativeFile = "bin/app.exe",
                ArgumentsJson = JsonSerializer.Serialize(
                    new[] { "--read-only", "two words" }),
                RelativeWorkingDirectory = "bin",
            });
            context.SoftwareImportOperations.Add(import);
            context.SoftwarePackages.Add(package);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var snapshot = new SoftwareLaunchCatalogSnapshot(
            assetId,
            assetId,
            isActive: true,
            metadataVersion: 0,
            lifecycleVersion: 1,
            importOperationId,
            publicationId,
            importFingerprint,
            payloadRelative,
            payloadSha,
            payloadVersion: 1,
            manifestEntries: manifestEntries,
            launchEntries:
            [
                new SoftwareLaunchCatalogEntry(
                    0,
                    "bin/app.exe",
                    ["--read-only", "two words"],
                    "bin")
            ]);
        return SoftwareLaunchPlanner.Create(
            snapshot,
            new(
                assetId,
                assetId,
                ExpectedMetadataVersion: 0,
                ExpectedLifecycleVersion: 1,
                LaunchOrdinal: 0));
    }
}
