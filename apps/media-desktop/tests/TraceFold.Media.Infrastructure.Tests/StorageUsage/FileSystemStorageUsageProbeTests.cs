using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.StorageUsage;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.StorageUsage;

public sealed class FileSystemStorageUsageProbeTests
{
    private const string Root = @"T:\storage-usage-fixture";

    [Fact]
    public async Task Shared_path_keeps_roles_but_enumerates_once_and_queries_volume_once()
    {
        var files = new MemoryFiles();
        files.Directory(Root, Root + @"\one", Root + @"\two");
        files.File(Root + @"\one", 3, FileAttributes.Hidden);
        files.File(Root + @"\two", 7, FileAttributes.System);
        var volumes = new MemoryVolumes();
        var probe = Probe(files, volumes, Directory(StorageUsageRole.Inbox, Root), Directory(StorageUsageRole.Library, Root));

        StorageUsageProbeResult result = await probe.ObserveAsync(new(), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Observations.Count);
        Assert.All(result.Observations, row =>
        {
            Assert.Equal(StorageUsageStatus.Complete, row.Status);
            Assert.Equal(10, row.LogicalBytes);
            Assert.Equal(2, row.FileCount);
        });
        Assert.Equal(1, files.EnumerationCounts[Root]);
        Assert.Equal(1, volumes.Calls);
        Assert.Equal(StorageUsageOverlapKind.SameTarget, Assert.Single(result.Overlaps).Kind);
        Assert.Equal(1_000, Assert.Single(result.Volumes).TotalBytes);
    }

    [Theory]
    [InlineData(@"T:\", @"t:\")]
    [InlineData(@"t:\", @"T:\")]
    public async Task Mixed_case_role_roots_reference_the_exact_cached_volume_key_without_losing_roles(
        string databaseRoot, string directoryRoot)
    {
        string directory = Path.Combine(directoryRoot, "storage-usage-fixture");
        string database = Path.Combine(databaseRoot, "storage-usage-fixture", "space.db");
        var files = new MemoryFiles();
        files.Directory(directory, database, database + "-wal", database + "-shm");
        files.File(database, 11); files.File(database + "-wal", 7); files.File(database + "-shm", 3);
        var volumes = new MemoryVolumes { ReportedRoot = directoryRoot };
        StorageUsageTarget[] targets = Enum.GetValues<StorageUsageRole>().Select(role => role switch
        {
            StorageUsageRole.Database => File(role, database),
            StorageUsageRole.DatabaseWal => File(role, database + "-wal"),
            StorageUsageRole.DatabaseShm => File(role, database + "-shm"),
            _ => Directory(role, directory)
        }).ToArray();
        var service = new StorageUsageService(Probe(files, volumes, targets));

        StorageUsageSnapshot snapshot = await service.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StorageUsageSnapshotStatus.Complete, snapshot.Status);
        Assert.Empty(snapshot.Issues);
        StorageUsageVolume volume = Assert.Single(snapshot.Volumes);
        Assert.Equal(StorageUsageStatus.Complete, volume.Status);
        Assert.Equal(1, volumes.Calls);
        Assert.Equal(Enum.GetValues<StorageUsageRole>(), snapshot.Observations.Select(row => row.Role));
        Assert.All(snapshot.Observations, row =>
        {
            Assert.Equal(StorageUsageStatus.Complete, row.Status);
            Assert.True(StringComparer.Ordinal.Equals(volume.Key, row.VolumeKey));
        });
        Assert.Equal(11, Assert.Single(snapshot.Observations, row => row.Role == StorageUsageRole.Database).LogicalBytes);
    }

    [Fact]
    public async Task Different_requested_volume_roots_remain_separate_cached_records()
    {
        string database = @"T:\data\space.db";
        string library = @"U:\library";
        var files = new MemoryFiles();
        files.File(database, 11); files.Directory(library, library + @"\page"); files.File(library + @"\page", 7);
        var volumes = new MemoryVolumes();
        StorageUsageProbeResult result = await Probe(files, volumes,
            File(StorageUsageRole.Database, database), Directory(StorageUsageRole.Library, library))
            .ObserveAsync(new(), TestContext.Current.CancellationToken);

        Assert.Equal(2, volumes.Calls);
        Assert.Equal(2, result.Volumes.Count);
        Assert.NotEqual(Row(result, StorageUsageRole.Database).VolumeKey, Row(result, StorageUsageRole.Library).VolumeKey);
        Assert.All(result.Observations, row =>
        {
            StorageUsageVolume volume = Assert.Single(result.Volumes,
                item => StringComparer.Ordinal.Equals(item.Key, row.VolumeKey));
            Assert.Equal(StorageUsageStatus.Complete, volume.Status);
            Assert.Equal(StorageUsageStatus.Complete, row.Status);
        });
    }

    [Fact]
    public async Task Nested_roles_report_overlap_and_keep_independent_logical_measurements()
    {
        string child = Root + @"\nested";
        var files = new MemoryFiles();
        files.Directory(Root, Root + @"\a", child);
        files.Directory(child, child + @"\b");
        files.File(Root + @"\a", 2);
        files.File(child + @"\b", 5);
        StorageUsageProbeResult result = await Probe(files, new(), Directory(StorageUsageRole.Library, Root),
            Directory(StorageUsageRole.Cache, child)).ObserveAsync(new(), TestContext.Current.CancellationToken);

        Assert.Equal(7, Row(result, StorageUsageRole.Library).LogicalBytes);
        Assert.Equal(5, Row(result, StorageUsageRole.Cache).LogicalBytes);
        Assert.Equal(StorageUsageOverlapKind.FirstContainsSecond, Assert.Single(result.Overlaps).Kind);
        // The DTO has no total: overlapping role lengths are never added together.
    }

    [Fact]
    public async Task Database_wal_and_shm_are_separate_file_observations_before_directory_walks()
    {
        string database = Root + @"\space.db";
        var files = new MemoryFiles();
        files.Directory(Root);
        files.File(database, 100);
        files.File(database + "-wal", 9);
        files.File(database + "-shm", 4);
        StorageUsageProbeResult result = await Probe(files, new(), Directory(StorageUsageRole.Logs, Root),
            File(StorageUsageRole.Database, database), File(StorageUsageRole.DatabaseWal, database + "-wal"),
            File(StorageUsageRole.DatabaseShm, database + "-shm")).ObserveAsync(new(), TestContext.Current.CancellationToken);

        Assert.Equal(100, Row(result, StorageUsageRole.Database).LogicalBytes);
        Assert.Equal(9, Row(result, StorageUsageRole.DatabaseWal).LogicalBytes);
        Assert.Equal(4, Row(result, StorageUsageRole.DatabaseShm).LogicalBytes);
        Assert.Equal(database, files.Reads[0]);
        Assert.All(result.Observations.Where(row => row.Role != StorageUsageRole.Logs), row =>
        {
            Assert.Equal(1, row.FileCount);
            Assert.Equal(0, row.DirectoryCount);
        });
    }

    [Fact]
    public async Task Missing_denied_and_not_configured_are_not_successful_zero()
    {
        var files = new MemoryFiles { OnRead = path =>
        {
            if (path == Root + @"\denied") throw new UnauthorizedAccessException("do not expose this message");
        } };
        StorageUsageProbeResult result = await Probe(files, new(), Directory(StorageUsageRole.Inbox, Root + @"\missing"),
            Directory(StorageUsageRole.Library, Root + @"\denied"),
            new(StorageUsageRole.Software, StorageUsageTargetKind.Directory, null, StorageUsageTargetState.NotConfigured),
            new(StorageUsageRole.Cache, StorageUsageTargetKind.Directory, null, StorageUsageTargetState.Unknown))
            .ObserveAsync(new(), TestContext.Current.CancellationToken);

        Assert.Equal(StorageUsageStatus.Missing, Row(result, StorageUsageRole.Inbox).Status);
        Assert.Equal(StorageUsageStatus.Unreadable, Row(result, StorageUsageRole.Library).Status);
        Assert.Equal(StorageUsageStatus.NotConfigured, Row(result, StorageUsageRole.Software).Status);
        Assert.Equal(StorageUsageStatus.Unknown, Row(result, StorageUsageRole.Cache).Status);
        Assert.All(result.Observations, row => Assert.Null(row.LogicalBytes));
        Assert.DoesNotContain(result.Observations, row => row.ErrorCode?.Contains("expose", StringComparison.Ordinal) == true);
        Assert.Empty(result.Volumes);
    }

    [Fact]
    public async Task Denied_child_keeps_observed_lower_bound_and_marks_partial()
    {
        string denied = Root + @"\denied";
        var files = new MemoryFiles { OnRead = path =>
        { if (path == denied) throw new UnauthorizedAccessException(); } };
        files.Directory(Root, Root + @"\good", denied);
        files.File(Root + @"\good", 12);
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);

        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Equal(12, row.LogicalBytes);
        Assert.Equal(1, row.FileCount);
        Assert.Equal("storage_usage.path_unreadable", row.ErrorCode);
    }

    [Fact]
    public async Task Links_are_counted_as_skipped_and_never_descended()
    {
        string link = Root + @"\link";
        var files = new MemoryFiles();
        files.Directory(Root, link, Root + @"\good");
        files.Directory(link, link + @"\foreign");
        files.Entries[link] = new(FileAttributes.Directory | FileAttributes.ReparsePoint, null, default, default);
        files.File(Root + @"\good", 6);
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);

        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Equal(1, row.SkippedReparsePoints);
        Assert.Equal(6, row.LogicalBytes);
        Assert.False(files.EnumerationCounts.ContainsKey(link));
        Assert.DoesNotContain(link + @"\foreign", files.Reads);
    }

    [Fact]
    public async Task Reparse_in_target_ancestry_returns_no_measurement()
    {
        var files = new MemoryFiles { OnRead = _ => throw new StorageUsageReparseException() };
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Null(row.LogicalBytes);
        Assert.Equal(1, row.SkippedReparsePoints);
        Assert.Empty(files.EnumerationCounts);
    }

    [Fact]
    public async Task Changed_file_metadata_is_not_counted_as_a_completed_length()
    {
        string file = Root + @"\moving";
        var files = new MemoryFiles();
        files.Directory(Root, file);
        files.File(file, 5);
        int reads = 0;
        files.OnRead = path => { if (path == file && ++reads == 2) files.File(file, 8); };
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Equal("storage_usage.metadata_changed", row.ErrorCode);
        Assert.Equal(0, row.FileCount);
        Assert.Equal(0, row.LogicalBytes);
    }

    [Fact]
    public async Task Enumeration_failure_after_an_entry_keeps_partial_observed_bytes()
    {
        var files = new MemoryFiles { AfterYield = _ => throw new IOException() };
        files.Directory(Root, Root + @"\seen"); files.File(Root + @"\seen", 4);
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Equal(4, row.LogicalBytes);
        Assert.Equal(1, row.FileCount);
        Assert.Equal("storage_usage.metadata_unavailable", row.ErrorCode);
    }

    [Fact]
    public async Task Logical_length_overflow_preserves_observed_values_and_never_wraps_to_zero()
    {
        var files = new MemoryFiles();
        files.Directory(Root, Root + @"\large", Root + @"\overflow");
        files.File(Root + @"\large", long.MaxValue); files.File(Root + @"\overflow", 1);
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.Equal(long.MaxValue, row.LogicalBytes);
        Assert.Equal(1, row.FileCount);
        Assert.Equal("storage_usage.length_overflow", row.ErrorCode);
    }

    [Fact]
    public async Task File_budget_stops_dispatching_more_entry_reads()
    {
        var files = new MemoryFiles();
        files.Directory(Root, Root + @"\first", Root + @"\second");
        files.File(Root + @"\first", 5);
        files.File(Root + @"\second", 9);
        StorageUsageObservation row = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(maximumFiles: 1), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.True(row.LimitsReached.HasFlag(StorageUsageLimitsReached.FileCount));
        Assert.Equal(5, row.LogicalBytes);
        Assert.DoesNotContain(Root + @"\second", files.Reads);
    }

    [Fact]
    public async Task Directory_budget_and_depth_limit_are_reported_without_descending()
    {
        string child = Root + @"\nested";
        var files = new MemoryFiles();
        files.Directory(Root, child);
        files.Directory(child, child + @"\unseen");
        StorageUsageObservation depth = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(maximumDepth: 0), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, depth.Status);
        Assert.True(depth.LimitsReached.HasFlag(StorageUsageLimitsReached.Depth));
        Assert.False(files.EnumerationCounts.ContainsKey(child));
        Assert.DoesNotContain(child + @"\unseen", files.Reads);

        StorageUsageObservation count = Assert.Single((await Probe(files, new(), Directory(StorageUsageRole.Library, Root))
            .ObserveAsync(new(maximumDirectories: 1), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, count.Status);
        Assert.True(count.LimitsReached.HasFlag(StorageUsageLimitsReached.DirectoryCount));
    }

    [Fact]
    public async Task Elapsed_budget_stops_at_checkpoint_and_retains_a_partial_lower_bound()
    {
        var clock = new ManualClock();
        var files = new MemoryFiles();
        files.Directory(Root, Root + @"\first", Root + @"\second");
        files.File(Root + @"\first", 5);
        files.File(Root + @"\second", 9);
        files.AfterYield = path => { if (path.EndsWith("first", StringComparison.Ordinal)) clock.Advance(TimeSpan.FromSeconds(3)); };
        var probe = new FileSystemStorageUsageProbe(new Targets(Directory(StorageUsageRole.Library, Root)), new MemoryVolumes(), files, clock);
        StorageUsageObservation row = Assert.Single((await probe.ObserveAsync(new(), TestContext.Current.CancellationToken)).Observations);
        Assert.Equal(StorageUsageStatus.Partial, row.Status);
        Assert.True(row.LimitsReached.HasFlag(StorageUsageLimitsReached.Elapsed));
        Assert.Equal(5, row.LogicalBytes);
        Assert.DoesNotContain(Root + @"\second", files.Reads);
    }

    [Fact]
    public async Task Cancelled_inflight_volume_read_is_joined_before_the_next_probe_can_enter()
    {
        var files = new MemoryFiles(); files.Directory(Root);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var volumes = new MemoryVolumes { BeforeReturn = async call =>
        { if (call == 1) { entered.SetResult(); await release.Task; } } };
        var targets = new Targets(Directory(StorageUsageRole.Library, Root));
        var probe = new FileSystemStorageUsageProbe(targets, volumes, files, new ManualClock());
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<StorageUsageProbeResult> first = probe.ObserveAsync(new(), cancel.Token);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        cancel.Cancel();
        Task<StorageUsageProbeResult> next = probe.ObserveAsync(new(), TestContext.Current.CancellationToken);
        try
        {
            Assert.False(first.IsCompleted);
            Assert.False(next.IsCompleted);
            Assert.Equal(1, targets.Calls);
        }
        finally { release.TrySetResult(); }
        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await first);
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Equal(StorageUsageStatus.Complete, Assert.Single((await next).Observations).Status);
        Assert.Equal(2, targets.Calls);
    }

    [Fact]
    public async Task Precancellation_never_loads_targets_or_starts_io()
    {
        var targets = new Targets(); var files = new MemoryFiles(); var volumes = new MemoryVolumes();
        var probe = new FileSystemStorageUsageProbe(targets, volumes, files, new ManualClock());
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.ObserveAsync(new(), cancel.Token));
        Assert.Equal(0, targets.Calls); Assert.Empty(files.Reads); Assert.Equal(0, volumes.Calls);
    }

    [Fact]
    public async Task Volume_failure_is_unknown_and_separate_from_successful_logical_usage()
    {
        var files = new MemoryFiles(); files.File(Root + @"\space.db", 13);
        var volumes = new MemoryVolumes { BeforeReturn = _ => throw new IOException() };
        StorageUsageProbeResult result = await Probe(files, volumes, File(StorageUsageRole.Database, Root + @"\space.db"))
            .ObserveAsync(new(), TestContext.Current.CancellationToken);
        Assert.Equal(StorageUsageStatus.Complete, Assert.Single(result.Observations).Status);
        Assert.Equal(13, Assert.Single(result.Observations).LogicalBytes);
        StorageUsageVolume volume = Assert.Single(result.Volumes);
        Assert.Equal(StorageUsageStatus.Unknown, volume.Status);
        Assert.Null(volume.AvailableBytes); Assert.Null(volume.TotalBytes);
        Assert.Contains(result.Issues, issue => issue.Code == "storage_usage.volume_unavailable");
    }

    [Fact]
    public async Task Invalid_or_network_paths_never_reach_the_filesystem()
    {
        var files = new MemoryFiles();
        StorageUsageProbeResult result = await Probe(files, new(), Directory(StorageUsageRole.Library, "relative"),
            Directory(StorageUsageRole.Work, @"\\server\share\work"))
            .ObserveAsync(new(), TestContext.Current.CancellationToken);
        Assert.All(result.Observations, row => Assert.Equal(StorageUsageStatus.Unknown, row.Status));
        Assert.Empty(files.Reads); Assert.Empty(result.Volumes);
    }

    [Fact]
    public void Enumeration_explicitly_includes_hidden_system_and_does_not_ignore_denials()
    {
        EnumerationOptions options = StorageUsageFileSystem.CreateEnumerationOptions();
        Assert.Equal((FileAttributes)0, options.AttributesToSkip);
        Assert.False(options.IgnoreInaccessible);
        Assert.False(options.RecurseSubdirectories);
        Assert.False(options.ReturnSpecialDirectories);
    }

    private static StorageUsageTarget Directory(StorageUsageRole role, string path) =>
        new(role, StorageUsageTargetKind.Directory, path, StorageUsageTargetState.Configured);
    private static StorageUsageTarget File(StorageUsageRole role, string path) =>
        new(role, StorageUsageTargetKind.File, path, StorageUsageTargetState.Configured);
    private static StorageUsageObservation Row(StorageUsageProbeResult result, StorageUsageRole role) =>
        Assert.Single(result.Observations, row => row.Role == role);
    private static FileSystemStorageUsageProbe Probe(MemoryFiles files, MemoryVolumes volumes, params StorageUsageTarget[] targets)
        => new(new Targets(targets), volumes, files, new ManualClock());

    private sealed class Targets(params StorageUsageTarget[] values) : IStorageUsageTargetProvider
    {
        public int Calls;
        public Task<IReadOnlyList<StorageUsageTarget>> LoadCurrentAsync(CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); Calls++; return Task.FromResult<IReadOnlyList<StorageUsageTarget>>(values); }
    }

    private sealed class MemoryVolumes : IVolumeSpaceReader
    {
        public int Calls;
        public string? ReportedRoot;
        public Func<int, Task>? BeforeReturn;
        public async ValueTask<VolumeSpace> ReadAsync(string volumeRoot, CancellationToken cancellationToken)
        {
            int call = ++Calls;
            if (BeforeReturn is not null) await BeforeReturn(call);
            return new(ReportedRoot ?? volumeRoot, 1_000, 400);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
    }

    private sealed class MemoryFiles : IStorageUsageFileSystem
    {
        public readonly Dictionary<string, StorageUsageEntry> Entries = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string[]> Children = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> EnumerationCounts = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Reads = [];
        public Action<string>? OnRead;
        public Action<string>? AfterYield;
        public void Directory(string path, params string[] children)
        { Entries[path] = new(FileAttributes.Directory, null, DateTime.UnixEpoch, DateTime.UnixEpoch); Children[path] = children; }
        public void File(string path, long length, FileAttributes attributes = FileAttributes.Normal)
            => Entries[path] = new(attributes, length, DateTime.UnixEpoch, DateTime.UnixEpoch);
        public StorageUsageEntry ReadEntry(string path, Action checkpoint)
        {
            checkpoint(); Reads.Add(path); OnRead?.Invoke(path);
            return Entries.TryGetValue(path, out StorageUsageEntry value) ? value : throw new FileNotFoundException();
        }
        public IEnumerable<string> EnumerateChildren(string directory, Action checkpoint)
        {
            checkpoint();
            EnumerationCounts[directory] = EnumerationCounts.GetValueOrDefault(directory) + 1;
            foreach (string path in Children[directory]) { yield return path; AfterYield?.Invoke(path); }
        }
    }
}
