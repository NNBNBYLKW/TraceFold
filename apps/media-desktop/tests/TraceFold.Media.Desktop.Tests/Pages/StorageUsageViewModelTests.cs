using Microsoft.UI.Xaml;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class StorageUsageViewModelTests
{
    [Fact]
    public async Task Page_does_not_probe_until_explicit_refresh()
    {
        var storage = new RecordingStorageUsageService(Snapshot());
        StorageUsageViewModel viewModel = CreateViewModel(storage);

        Assert.Equal(0, storage.CallCount);
        Assert.Equal(
            "Refresh to inspect current storage usage.",
            viewModel.StatusMessage);
        Assert.False(viewModel.HasSnapshot);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(1, storage.CallCount);
        Assert.True(viewModel.HasSnapshot);
    }

    [Fact]
    public async Task Snapshot_keeps_one_row_for_each_role_including_software_and_cache()
    {
        StorageUsageObservation[] observations =
        [
            .. Enum.GetValues<StorageUsageRole>()
                .Select(role => Observation(role))
        ];
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot(observations)));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(9, viewModel.Rows.Count);
        Assert.Equal(
            Enum.GetValues<StorageUsageRole>(),
            viewModel.Rows.Select(row => row.Role));
        Assert.Contains(
            viewModel.Rows,
            row => row.Role == StorageUsageRole.Software);
        Assert.Contains(
            viewModel.Rows,
            row => row.Role == StorageUsageRole.Cache);
        Assert.All(
            viewModel.Rows.Where(row =>
                row.Role is StorageUsageRole.Database
                    or StorageUsageRole.DatabaseWal
                    or StorageUsageRole.DatabaseShm),
            row => Assert.Equal("File", row.KindText));
        Assert.All(
            viewModel.Rows.Where(row =>
                row.Role is not (StorageUsageRole.Database
                    or StorageUsageRole.DatabaseWal
                    or StorageUsageRole.DatabaseShm)),
            row => Assert.Equal("Directory", row.KindText));
        Assert.DoesNotContain(
            viewModel.Rows,
            row => string.Equals(
                row.RoleText,
                "SoftwareCache",
                StringComparison.Ordinal));
        Assert.DoesNotContain(
            typeof(StorageUsageViewModel).GetProperties(),
            property => property.Name.Contains(
                "Total",
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Logical_usage_and_volume_capacity_remain_separate()
    {
        StorageUsageObservation directory = Observation(
            StorageUsageRole.Library,
            logicalBytes: 12_345,
            fileCount: 7,
            directoryCount: 3,
            path: @"T:\fixture\library");
        StorageUsageVolume volume = new(
            "volume-1",
            "Fixture volume",
            StorageUsageStatus.Complete,
            TotalBytes: 1_000_000,
            AvailableBytes: 250_000);
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot([directory], volumes: [volume])));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        StorageUsageRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal("Logical bytes: 12345", row.LogicalBytesText);
        Assert.Equal(
            "Files: 7; directories: 3.",
            row.CountsText);
        StorageUsageVolumeViewModel displayedVolume =
            Assert.Single(viewModel.Volumes);
        Assert.Equal(
            "Total capacity bytes: 1000000",
            displayedVolume.CapacityText);
        Assert.Equal(
            "Available bytes: 250000",
            displayedVolume.AvailableText);
    }

    [Fact]
    public async Task Complete_refreshes_same_target_show_signed_delta_and_zero()
    {
        var storage = new RecordingStorageUsageService(
            Snapshot([Observation(logicalBytes: 100)]),
            Snapshot([Observation(logicalBytes: 125)]),
            Snapshot([Observation(logicalBytes: 125)]),
            Snapshot([Observation(logicalBytes: 75)]));
        StorageUsageViewModel viewModel = CreateViewModel(storage);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +25 bytes",
            Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: 0 bytes",
            Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: -50 bytes",
            Assert.Single(viewModel.Rows).DeltaText);
    }

    [Fact]
    public async Task Partial_refresh_breaks_the_delta_chain_until_next_complete()
    {
        var storage = new RecordingStorageUsageService(
            Snapshot([Observation(logicalBytes: 100)]),
            Snapshot(
                [Observation(
                    status: StorageUsageStatus.Partial,
                    logicalBytes: 150)],
                status: StorageUsageSnapshotStatus.Partial),
            Snapshot([Observation(logicalBytes: 180)]),
            Snapshot([Observation(logicalBytes: 200)]));
        StorageUsageViewModel viewModel = CreateViewModel(storage);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +20 bytes",
            Assert.Single(viewModel.Rows).DeltaText);
    }

    [Fact]
    public async Task Per_role_complete_deltas_survive_two_overall_partial_snapshots()
    {
        var storage = new RecordingStorageUsageService(
            Snapshot(
                [
                    Observation(
                        StorageUsageRole.Software,
                        status: StorageUsageStatus.Complete,
                        logicalBytes: 100),
                    Observation(
                        StorageUsageRole.Cache,
                        status: StorageUsageStatus.Missing,
                        hasMetrics: false)
                ],
                status: StorageUsageSnapshotStatus.Partial),
            Snapshot(
                [
                    Observation(
                        StorageUsageRole.Software,
                        status: StorageUsageStatus.Complete,
                        logicalBytes: 160),
                    Observation(
                        StorageUsageRole.Cache,
                        status: StorageUsageStatus.Missing,
                        hasMetrics: false)
                ],
                status: StorageUsageSnapshotStatus.Partial));
        StorageUsageViewModel viewModel = CreateViewModel(storage);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            "Delta since previous refresh: +60 bytes",
            viewModel.Rows.Single(row =>
                row.Role == StorageUsageRole.Software).DeltaText);
        Assert.Empty(viewModel.Rows.Single(row =>
            row.Role == StorageUsageRole.Cache).DeltaText);
    }

    [Fact]
    public async Task Missing_and_failed_refreshes_clear_the_delta_baseline()
    {
        var storage = new RecordingStorageUsageService(
            Snapshot([Observation(logicalBytes: 100)]),
            Snapshot(
                [Observation(
                    status: StorageUsageStatus.Missing,
                    hasMetrics: false)],
                status: StorageUsageSnapshotStatus.Partial),
            Snapshot([Observation(logicalBytes: 140)]),
            Snapshot([Observation(logicalBytes: 170)]),
            Snapshot(
                [Observation(
                    status: StorageUsageStatus.Unknown,
                    hasMetrics: false)],
                status: StorageUsageSnapshotStatus.Failed),
            Snapshot([Observation(logicalBytes: 200)]));
        StorageUsageViewModel viewModel = CreateViewModel(storage);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +30 bytes",
            Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);
    }

    [Fact]
    public async Task Changed_or_missing_target_key_never_carries_a_delta()
    {
        var storage = new RecordingStorageUsageService(
            Snapshot([Observation(logicalBytes: 100, targetKey: "target-a")]),
            Snapshot([Observation(logicalBytes: 140, targetKey: "target-b")]),
            Snapshot([Observation(logicalBytes: 170, targetKey: "target-b")]),
            Snapshot([Observation(
                logicalBytes: 220,
                targetKey: "target-b",
                volumeKey: "volume-b")]),
            Snapshot([Observation(
                logicalBytes: 260,
                targetKey: "target-b",
                volumeKey: "volume-b")]),
            Snapshot([Observation(logicalBytes: 300, targetKey: " ") ]),
            Snapshot([Observation(logicalBytes: 340, targetKey: " ") ]));
        StorageUsageViewModel viewModel = CreateViewModel(storage);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +30 bytes",
            Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +40 bytes",
            Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(Assert.Single(viewModel.Rows).DeltaText);
    }

    [Fact]
    public async Task Deltas_are_independent_per_role_and_target()
    {
        StorageUsageObservation[] first =
        [
            Observation(
                StorageUsageRole.Inbox,
                logicalBytes: 100,
                targetKey: "inbox-target"),
            Observation(
                StorageUsageRole.Library,
                logicalBytes: 900,
                targetKey: "library-target")
        ];
        StorageUsageObservation[] second =
        [
            Observation(
                StorageUsageRole.Inbox,
                logicalBytes: 130,
                targetKey: "inbox-target"),
            Observation(
                StorageUsageRole.Library,
                logicalBytes: 850,
                targetKey: "library-target")
        ];
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot(first),
                Snapshot(second)));

        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            "Delta since previous refresh: +30 bytes",
            viewModel.Rows.Single(row =>
                row.Role == StorageUsageRole.Inbox).DeltaText);
        Assert.Equal(
            "Delta since previous refresh: -50 bytes",
            viewModel.Rows.Single(row =>
                row.Role == StorageUsageRole.Library).DeltaText);
        Assert.DoesNotContain(
            typeof(StorageUsageViewModel).GetProperties(),
            property => property.Name.Contains(
                "Total",
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Shared_targets_and_nested_overlaps_stay_separate_without_a_total()
    {
        StorageUsageObservation inbox = Observation(
            StorageUsageRole.Inbox,
            path: @"T:\fixture\shared");
        StorageUsageObservation library = Observation(
            StorageUsageRole.Library,
            path: @"T:\fixture\shared");
        StorageUsageOverlap overlap = new(
            StorageUsageRole.Inbox,
            StorageUsageRole.Library,
            StorageUsageOverlapKind.SameTarget);
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot(
                    [inbox, library],
                    overlaps: [overlap],
                    status: StorageUsageSnapshotStatus.Partial)));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Rows.Count);
        Assert.Contains(
            viewModel.Rows,
            row => row.Role == StorageUsageRole.Inbox);
        Assert.Contains(
            viewModel.Rows,
            row => row.Role == StorageUsageRole.Library);
        StorageUsageOverlapViewModel displayedOverlap =
            Assert.Single(viewModel.Overlaps);
        Assert.Equal(
            "Inbox and Library: same target",
            displayedOverlap.Text);
        Assert.DoesNotContain(
            typeof(StorageUsageViewModel).GetProperties(),
            property => property.Name.Contains(
                "Total",
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Partial_links_and_budget_limits_remain_visible()
    {
        StorageUsageObservation observation = Observation(
            StorageUsageRole.Cache,
            status: StorageUsageStatus.Partial,
            fileCount: 10,
            directoryCount: 2,
            skippedReparsePoints: 4,
            limits: StorageUsageLimitsReached.FileCount
                | StorageUsageLimitsReached.DirectoryCount
                | StorageUsageLimitsReached.Depth
                | StorageUsageLimitsReached.Elapsed,
            errorCode: "storage_usage.partial");
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot(
                    [observation],
                    issues:
                    [
                        new StorageUsageIssue(
                            "storage_usage.issue",
                            StorageUsageRole.Cache)
                    ],
                    status: StorageUsageSnapshotStatus.Partial)));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        StorageUsageRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal("Partial", row.StatusText);
        Assert.Contains("Skipped links: 4.", row.CompletenessText);
        Assert.Contains("file count", row.CompletenessText);
        Assert.Contains("directory count", row.CompletenessText);
        Assert.Contains("depth", row.CompletenessText);
        Assert.Contains("elapsed time", row.CompletenessText);
        Assert.Equal(
            Visibility.Visible,
            row.CompletenessVisibility);
        Assert.Equal(
            "storage_usage.partial",
            row.ErrorCode);
        Assert.Equal(
            Visibility.Visible,
            row.ErrorVisibility);
        Assert.Contains(
            "storage_usage.issue",
            Assert.Single(viewModel.Issues).Text);
        Assert.Equal(
            Visibility.Visible,
            viewModel.IssuesVisibility);
        Assert.Equal(
            "Current storage usage is partial; incomplete values remain visible.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Partial_metrics_keep_known_lower_bounds_visible()
    {
        var observation = new StorageUsageObservation(
            StorageUsageRole.Library,
            "library-target",
            @"T:\fixture\library",
            StorageUsageStatus.Partial,
            LogicalBytes: 50,
            FileCount: 6,
            DirectoryCount: null,
            VolumeKey: "fixture-volume");
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot(
                    [observation],
                    status: StorageUsageSnapshotStatus.Partial)));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        StorageUsageRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal("Logical bytes: 50", row.LogicalBytesText);
        Assert.Equal(
            "Files: 6; directories: Unknown.",
            row.CountsText);
    }

    [Theory]
    [InlineData(StorageUsageStatus.Missing, "Missing")]
    [InlineData(StorageUsageStatus.Unreadable, "Unreadable")]
    [InlineData(StorageUsageStatus.NotConfigured, "Not configured")]
    [InlineData(StorageUsageStatus.Unknown, "Unknown")]
    public async Task Incomplete_states_do_not_become_zero(
        StorageUsageStatus status,
        string expectedStatus)
    {
        StorageUsageViewModel viewModel = CreateViewModel(
            new RecordingStorageUsageService(
                Snapshot(
                    [
                        Observation(
                            StorageUsageRole.Logs,
                            status: status,
                            hasMetrics: false)
                    ])));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        StorageUsageRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal(expectedStatus, row.StatusText);
        Assert.Equal(
            "Logical bytes: Unknown",
            row.LogicalBytesText);
        Assert.Equal(
            "Files: Unknown; directories: Unknown.",
            row.CountsText);
    }

    [Fact]
    public async Task Read_exception_clears_an_older_snapshot()
    {
        var storage = new RecordingStorageUsageService(
            _ => Task.FromResult(Snapshot([Observation()])),
            _ => Task.FromException<StorageUsageSnapshot>(
                new InvalidOperationException("probe failed")));
        StorageUsageViewModel viewModel = CreateViewModel(storage);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasSnapshot);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasSnapshot);
        Assert.Empty(viewModel.Rows);
        Assert.Equal(
            "Current storage usage could not be read.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Cancel_keeps_busy_until_real_probe_finishes_and_suppresses_late_result()
    {
        var delayedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedRelease = new TaskCompletionSource<StorageUsageSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new RecordingStorageUsageService(
            _ => Task.FromResult(
                Snapshot([Observation(displayPath: "stable")])),
            _ =>
            {
                delayedStarted.TrySetResult();
                return delayedRelease.Task;
            });
        StorageUsageViewModel viewModel = CreateViewModel(storage);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        StorageUsageRowViewModel stableRow = Assert.Single(viewModel.Rows);
        Task refresh = viewModel.RefreshCommand.ExecuteAsync(null);
        await delayedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<Exception?> cancellation =
            viewModel.CancelPendingOperationAsync();
        Assert.False(cancellation.IsCompleted);
        Assert.True(viewModel.IsBusy);
        Assert.Same(stableRow, Assert.Single(viewModel.Rows));

        delayedRelease.TrySetResult(
            Snapshot([Observation(displayPath: "late")]));
        Exception? cancellationFailure = await cancellation.WaitAsync(
            TestContext.Current.CancellationToken);
        await refresh.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Null(cancellationFailure);
        Assert.False(viewModel.IsBusy);
        Assert.Same(stableRow, Assert.Single(viewModel.Rows));
        Assert.Equal(
            "The storage usage refresh was canceled; prior values were kept.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Cancel_does_not_commit_canceled_measurement_into_delta_chain()
    {
        var delayedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedRelease = new TaskCompletionSource<StorageUsageSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new RecordingStorageUsageService(
            _ => Task.FromResult(Snapshot(
                [Observation(logicalBytes: 100)])),
            _ => Task.FromResult(Snapshot(
                [Observation(logicalBytes: 140)])),
            _ =>
            {
                delayedStarted.TrySetResult();
                return delayedRelease.Task;
            },
            _ => Task.FromResult(Snapshot(
                [Observation(logicalBytes: 160)])));
        StorageUsageViewModel viewModel = CreateViewModel(storage);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +40 bytes",
            Assert.Single(viewModel.Rows).DeltaText);

        Task refresh = viewModel.RefreshCommand.ExecuteAsync(null);
        await delayedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task<Exception?> cancellation =
            viewModel.CancelPendingOperationAsync();
        delayedRelease.TrySetResult(Snapshot(
            [Observation(logicalBytes: 500)]));
        Assert.Null(await cancellation.WaitAsync(
            TestContext.Current.CancellationToken));
        await refresh.WaitAsync(TestContext.Current.CancellationToken);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(
            "Delta since previous refresh: +20 bytes",
            Assert.Single(viewModel.Rows).DeltaText);
    }

    [Fact]
    public async Task Closing_retains_cancel_failure_and_blocks_new_work_until_probe_ends()
    {
        var delayedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedRelease = new TaskCompletionSource<StorageUsageSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new RecordingStorageUsageService(
            _ => Task.FromResult(
                Snapshot([Observation(displayPath: "stable")])),
            cancellationToken =>
            {
                cancellationToken.Register(
                    () => throw new InvalidOperationException(
                        "storage cancel callback failed"));
                delayedStarted.TrySetResult();
                return delayedRelease.Task;
            });
        StorageUsageViewModel viewModel = CreateViewModel(storage);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        StorageUsageRowViewModel stableRow = Assert.Single(viewModel.Rows);
        Task refresh = viewModel.RefreshCommand.ExecuteAsync(null);
        await delayedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<Exception?> closing = viewModel.CloseForShutdownAsync();
        Assert.Same(closing, viewModel.CloseForShutdownAsync());
        Assert.False(closing.IsCompleted);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CanRefresh);
        Assert.Same(stableRow, Assert.Single(viewModel.Rows));

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, storage.CallCount);

        delayedRelease.TrySetResult(
            Snapshot([Observation(displayPath: "late")]));
        Exception? closingFailure =
            await closing.WaitAsync(TestContext.Current.CancellationToken);
        AggregateException cancellationFailure =
            Assert.IsType<AggregateException>(closingFailure);
        Assert.Contains(
            cancellationFailure.InnerExceptions,
            exception => exception is InvalidOperationException
                && exception.Message
                    == "storage cancel callback failed");
        await refresh.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.IsBusy);
        Assert.Same(stableRow, Assert.Single(viewModel.Rows));
        Assert.Equal(
            "TraceFold is closing; storage usage cannot be refreshed.",
            viewModel.StatusMessage);
    }

    private static StorageUsageViewModel CreateViewModel(
        IStorageUsageService storage) =>
        new(storage, UiStringTestData.FromResources("en-US"));

    private static StorageUsageObservation Observation(
        StorageUsageRole role = StorageUsageRole.Inbox,
        StorageUsageStatus status = StorageUsageStatus.Complete,
        long? logicalBytes = 0,
        long? fileCount = 0,
        long? directoryCount = 0,
        long skippedReparsePoints = 0,
        StorageUsageLimitsReached limits =
            StorageUsageLimitsReached.None,
        string? path = null,
        string? displayPath = null,
        bool hasMetrics = true,
        string? errorCode = null,
        string? targetKey = null,
        string? volumeKey = "fixture-volume") =>
        new(
            role,
            targetKey ?? role.ToString(),
            path ?? displayPath,
            status,
            hasMetrics ? logicalBytes : null,
            hasMetrics ? fileCount : null,
            hasMetrics ? directoryCount : null,
            skippedReparsePoints,
            limits,
            VolumeKey: volumeKey,
            ErrorCode: errorCode);

    private static StorageUsageSnapshot Snapshot(
        IReadOnlyList<StorageUsageObservation>? observations = null,
        IReadOnlyList<StorageUsageVolume>? volumes = null,
        IReadOnlyList<StorageUsageOverlap>? overlaps = null,
        IReadOnlyList<StorageUsageIssue>? issues = null,
        StorageUsageSnapshotStatus status =
            StorageUsageSnapshotStatus.Complete) =>
        new(
            status,
            observations ?? [],
            volumes ?? [],
            overlaps ?? [],
            issues ?? []);

    private sealed class RecordingStorageUsageService(
        params Func<CancellationToken, Task<StorageUsageSnapshot>>[] reads)
        : IStorageUsageService
    {
        private readonly IReadOnlyList<
            Func<CancellationToken, Task<StorageUsageSnapshot>>> _reads =
            reads;
        private int _calls;

        public int CallCount => Volatile.Read(ref _calls);

        public RecordingStorageUsageService(
            params StorageUsageSnapshot[] snapshots)
            : this(snapshots.Select(snapshot =>
                (Func<CancellationToken, Task<StorageUsageSnapshot>>)(
                    _ => Task.FromResult(snapshot))).ToArray())
        {
        }

        public Task<StorageUsageSnapshot> RefreshAsync(
            CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _calls) - 1;
            if ((uint)index >= (uint)_reads.Count)
            {
                throw new InvalidOperationException(
                    "Unexpected storage usage refresh.");
            }
            return _reads[index](cancellationToken);
        }
    }
}
