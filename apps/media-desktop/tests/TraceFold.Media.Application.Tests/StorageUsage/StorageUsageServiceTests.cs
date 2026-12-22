using TraceFold.Media.Application.StorageUsage;
using Xunit;

namespace TraceFold.Media.Application.Tests.StorageUsage;

/// <summary>Supplied metadata results and controlled Tasks only; no paths are enumerated or opened.</summary>
public sealed class StorageUsageServiceTests
{
    [Fact]
    public void Construction_is_inert()
    {
        var probe = new Probe();
        _ = new StorageUsageService(probe);
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task Every_role_is_preserved_and_unconfigured_software_and_cache_are_separate_unknown_values()
    {
        var probe = new Probe();
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Enum.GetValues<StorageUsageRole>(), snapshot.Observations.Select(row => row.Role));
        Assert.Equal(StorageUsageSnapshotStatus.Complete, snapshot.Status);
        foreach (StorageUsageRole role in new[] { StorageUsageRole.Software, StorageUsageRole.Cache })
        {
            StorageUsageObservation row = snapshot.Observations.Single(item => item.Role == role);
            Assert.Equal(StorageUsageStatus.NotConfigured, row.Status);
            Assert.Null(row.LogicalBytes);
            Assert.Null(row.FileCount);
            Assert.Null(row.DisplayPath);
        }
    }

    [Fact]
    public async Task Logical_directory_and_db_wal_shm_lengths_stay_separate_from_volume_capacity()
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Library, "library", 100),
            File(StorageUsageRole.Database, 4096), File(StorageUsageRole.DatabaseWal, 128), File(StorageUsageRole.DatabaseShm, 32))
            with { Volumes = [new("v", "volume", StorageUsageStatus.Complete, 1_000_000, 500_000)] } };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(100, snapshot.Observations.Single(row => row.Role == StorageUsageRole.Library).LogicalBytes);
        Assert.Equal(new long?[] { 4096, 128, 32 }, snapshot.Observations
            .Where(row => row.Role is StorageUsageRole.Database or StorageUsageRole.DatabaseWal or StorageUsageRole.DatabaseShm)
            .Select(row => row.LogicalBytes));
        StorageUsageVolume volume = Assert.Single(snapshot.Volumes);
        Assert.Equal(1_000_000, volume.TotalBytes);
        Assert.Equal(500_000, volume.AvailableBytes);
    }

    [Fact]
    public async Task Shared_target_preserves_both_roles_and_reports_overlap_without_combining_lengths()
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Inbox, "shared", 40),
            Directory(StorageUsageRole.Library, "shared", 40)) };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new long?[] { 40, 40 }, snapshot.Observations.Take(2).Select(row => row.LogicalBytes));
        Assert.Equal(new StorageUsageOverlap(StorageUsageRole.Inbox, StorageUsageRole.Library, StorageUsageOverlapKind.SameTarget),
            Assert.Single(snapshot.Overlaps));
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task Nested_relationship_is_retained_without_adding_a_subtree_to_its_parent()
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Library, "parent", 100),
            Directory(StorageUsageRole.Work, "child", 40)) with
            { Overlaps = [new(StorageUsageRole.Work, StorageUsageRole.Library, StorageUsageOverlapKind.SecondContainsFirst)] } };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(100, snapshot.Observations.Single(row => row.Role == StorageUsageRole.Library).LogicalBytes);
        Assert.Equal(40, snapshot.Observations.Single(row => row.Role == StorageUsageRole.Work).LogicalBytes);
        Assert.Equal(new StorageUsageOverlap(StorageUsageRole.Library, StorageUsageRole.Work, StorageUsageOverlapKind.FirstContainsSecond),
            Assert.Single(snapshot.Overlaps));
    }

    [Theory]
    [InlineData(StorageUsageLimitsReached.FileCount)]
    [InlineData(StorageUsageLimitsReached.DirectoryCount)]
    [InlineData(StorageUsageLimitsReached.Depth)]
    [InlineData(StorageUsageLimitsReached.Elapsed)]
    public async Task A_reached_budget_retains_only_observed_values_and_cannot_be_complete(StorageUsageLimitsReached reached)
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Inbox, "inbox", 12) with { LimitsReached = reached }) };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        StorageUsageObservation row = snapshot.Observations[0];
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Equal(StorageUsageSnapshotStatus.Partial, snapshot.Status);
        Assert.Equal(12, row.LogicalBytes);
        Assert.Equal(reached, row.LimitsReached);
    }

    [Fact]
    public async Task Reparse_skip_is_not_a_complete_empty_or_complete_total()
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Inbox, "inbox", 0) with { SkippedReparsePoints = 1 }) };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StorageUsageStatus.Partial, snapshot.Observations[0].Status);
        Assert.Equal(1, snapshot.Observations[0].SkippedReparsePoints);
        Assert.Equal(StorageUsageSnapshotStatus.Partial, snapshot.Status);
    }

    [Theory]
    [InlineData(StorageUsageStatus.Missing)]
    [InlineData(StorageUsageStatus.Unreadable)]
    [InlineData(StorageUsageStatus.Unknown)]
    public async Task Missing_unreadable_and_unknown_are_distinct_facts_without_successful_zero(StorageUsageStatus status)
    {
        var probe = new Probe { Result = Full(new StorageUsageObservation(StorageUsageRole.Inbox, "inbox", "display-only", status, null, null, null)) };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(status, snapshot.Observations[0].Status);
        Assert.Null(snapshot.Observations[0].LogicalBytes);
        Assert.Null(snapshot.Observations[0].FileCount);
        Assert.Equal(StorageUsageSnapshotStatus.Partial, snapshot.Status);
    }

    [Fact]
    public async Task Omitted_role_is_unknown_and_cannot_disappear_from_the_report()
    {
        StorageUsageProbeResult data = Full();
        var probe = new Probe { Result = data with { Observations = data.Observations.Where(row => row.Role != StorageUsageRole.Cache).ToArray() } };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        StorageUsageObservation cache = snapshot.Observations.Single(row => row.Role == StorageUsageRole.Cache);
        Assert.Equal(StorageUsageStatus.Unknown, cache.Status);
        Assert.Equal(StorageUsageIssueCode.MissingRole, cache.ErrorCode);
        Assert.Null(cache.LogicalBytes);
    }

    [Fact]
    public async Task Conflicting_measurements_for_one_shared_target_fail_closed_for_both_roles()
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Inbox, "same", 1), Directory(StorageUsageRole.Library, "same", 2)) };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.All(snapshot.Observations.Take(2), row =>
        {
            Assert.Equal(StorageUsageStatus.Unknown, row.Status);
            Assert.Null(row.LogicalBytes);
            Assert.Equal(StorageUsageIssueCode.ConflictingTarget, row.ErrorCode);
        });
    }

    [Fact]
    public async Task Duplicate_role_or_negative_lengths_do_not_choose_a_convenient_measurement()
    {
        StorageUsageProbeResult data = Full(Directory(StorageUsageRole.Inbox, "a", 1),
            Directory(StorageUsageRole.Library, "b", -1));
        var probe = new Probe { Result = data with { Observations = data.Observations.Append(Directory(StorageUsageRole.Inbox, "c", 2)).ToArray() } };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.All(snapshot.Observations.Take(2), row =>
        {
            Assert.Equal(StorageUsageStatus.Unknown, row.Status);
            Assert.Null(row.LogicalBytes);
            Assert.Equal(StorageUsageIssueCode.InvalidObservation, row.ErrorCode);
        });
    }

    [Fact]
    public async Task Inconsistent_volume_capacity_is_unknown_and_never_used_to_rewrite_role_usage()
    {
        var probe = new Probe { Result = Full(Directory(StorageUsageRole.Work, "work", 20)) with
            { Volumes = [new("v", "volume", StorageUsageStatus.Complete, 100, 200)] } };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StorageUsageStatus.Unknown, Assert.Single(snapshot.Volumes).Status);
        Assert.Null(snapshot.Volumes[0].AvailableBytes);
        Assert.Equal(20, snapshot.Observations.Single(row => row.Role == StorageUsageRole.Work).LogicalBytes);
    }

    [Fact]
    public async Task Configured_budget_is_forwarded_to_the_single_probe_call_without_reinterpreting_a_deadline()
    {
        var probe = new Probe();
        var budget = new StorageUsageBudget(5, 3, 1, TimeSpan.FromMilliseconds(1));
        await new StorageUsageService(probe, budget).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Same(budget, probe.Budget);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task Caller_cancelled_before_entry_does_not_probe()
    {
        var probe = new Probe();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new StorageUsageService(probe).RefreshAsync(cancel.Token));
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task Cancellation_does_not_abandon_an_inflight_probe_or_allow_the_next_refresh_to_overlap()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { OnObserve = async (number, _) =>
        {
            if (number == 1) { entered.SetResult(); await finish.Task; }
            return Full();
        } };
        var service = new StorageUsageService(probe);
        using var cancel = new CancellationTokenSource();
        Task<StorageUsageSnapshot> first = service.RefreshAsync(cancel.Token);
        await entered.Task;
        cancel.Cancel();
        Task<StorageUsageSnapshot> second = service.RefreshAsync(TestContext.Current.CancellationToken);
        bool firstStillWaiting = !first.IsCompleted, secondStillWaiting = !second.IsCompleted;
        int callsBeforeIoEnded = probe.Calls;
        finish.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await second;
        Assert.True(firstStillWaiting);
        Assert.True(secondStillWaiting);
        Assert.Equal(1, callsBeforeIoEnded);
        Assert.Equal(1, probe.MaximumActive);
        Assert.Equal(2, probe.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Probe_failure_or_its_own_cancellation_is_unknown_not_an_empty_success(bool ownCancellation)
    {
        var probe = new Probe { Error = ownCancellation ? new OperationCanceledException() : new IOException("private path") };
        StorageUsageSnapshot snapshot = await new StorageUsageService(probe).RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StorageUsageSnapshotStatus.Failed, snapshot.Status);
        Assert.Equal(Enum.GetValues<StorageUsageRole>(), snapshot.Observations.Select(row => row.Role));
        Assert.All(snapshot.Observations, row =>
        {
            Assert.Equal(StorageUsageStatus.Unknown, row.Status);
            Assert.Null(row.LogicalBytes);
            Assert.Null(row.FileCount);
        });
        Assert.Equal(StorageUsageIssueCode.ProbeFailed, Assert.Single(snapshot.Issues).Code);
    }

    private static StorageUsageObservation Directory(StorageUsageRole role, string key, long bytes) =>
        new(role, key, "display-only/" + key, StorageUsageStatus.Complete, bytes, 1, 1);
    private static StorageUsageObservation File(StorageUsageRole role, long bytes) =>
        new(role, role.ToString(), "display-only/" + role, StorageUsageStatus.Complete, bytes, 1, 0);
    private static StorageUsageProbeResult Full(params StorageUsageObservation[] observations)
    {
        var provided = observations.ToDictionary(row => row.Role);
        return new(Enum.GetValues<StorageUsageRole>().Select(role => provided.GetValueOrDefault(role)
            ?? new StorageUsageObservation(role, null, null, StorageUsageStatus.NotConfigured, null, null, null)).ToArray(), [], [], []);
    }

    private sealed class Probe : IStorageUsageProbe
    {
        public StorageUsageProbeResult Result = Full();
        public Exception? Error;
        public Func<int, CancellationToken, Task<StorageUsageProbeResult>>? OnObserve;
        public StorageUsageBudget? Budget;
        public int Calls, MaximumActive;
        private int _active;
        public async Task<StorageUsageProbeResult> ObserveAsync(StorageUsageBudget budget, CancellationToken cancellationToken)
        {
            Budget = budget;
            int number = Interlocked.Increment(ref Calls);
            int active = Interlocked.Increment(ref _active);
            MaximumActive = Math.Max(MaximumActive, active);
            try
            {
                if (Error is not null) throw Error;
                return OnObserve is null ? Result : await OnObserve(number, cancellationToken);
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
