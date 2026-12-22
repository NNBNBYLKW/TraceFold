using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class MetadataEditorViewModelTests
{
    private static readonly MetadataOwner FirstOwner =
        new(MetadataOwnerKind.InboxItem, Guid.Parse("11111111-1111-1111-1111-111111111111"));

    private static readonly MetadataOwner SecondOwner =
        new(MetadataOwnerKind.InboxItem, Guid.Parse("22222222-2222-2222-2222-222222222222"));

    [Fact]
    public async Task Edit_saves_once_after_500_milliseconds()
    {
        var gateway = new RecordingMetadataGateway();
        var scheduler = new ManualDebounceScheduler();
        var viewModel = new MetadataEditorViewModel(
            gateway,
            scheduler,
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);

        viewModel.DisplayName = "A";
        viewModel.DisplayName = "AB";
        scheduler.AdvanceBy(TimeSpan.FromMilliseconds(499));
        await scheduler.DrainAsync();
        Assert.Equal(0, gateway.SaveCount);
        scheduler.AdvanceBy(TimeSpan.FromMilliseconds(1));
        await scheduler.DrainAsync();

        Assert.Equal(1, gateway.SaveCount);
        Assert.Equal("AB", gateway.LastUpdate!.DisplayName);
    }

    [Fact]
    public async Task Switching_selection_flushes_old_owner_before_loading_new()
    {
        var gateway = new RecordingMetadataGateway();
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        viewModel.DisplayName = "unsaved";

        await viewModel.LoadAsync(SecondOwner, TestContext.Current.CancellationToken);

        Assert.Equal(FirstOwner, Assert.Single(gateway.SavedOwners));
        Assert.Equal(SecondOwner, viewModel.Owner);
    }

    [Fact]
    public async Task Version_conflict_reloads_latest_document_and_shows_message()
    {
        var gateway = new RecordingMetadataGateway { ConflictOnSave = true };
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        viewModel.DisplayName = "stale";
        gateway.LatestDisplayName = "latest";

        MetadataFlushFailedException error =
            await Assert.ThrowsAsync<MetadataFlushFailedException>(
                () => viewModel.FlushAsync(
                    TestContext.Current.CancellationToken));

        Assert.Equal("metadata.version_conflict", error.ErrorCode);
        Assert.Equal("latest", viewModel.DisplayName);
        Assert.Equal("资料已在其他位置更新，请重新确认。", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Flush_surfaces_a_successful_task_with_failed_save_result()
    {
        var gateway = new RecordingMetadataGateway { FailOnSave = true };
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        viewModel.DisplayName = "unsaved";

        MetadataFlushFailedException error =
            await Assert.ThrowsAsync<MetadataFlushFailedException>(
                () => viewModel.FlushAsync(
                    TestContext.Current.CancellationToken));

        Assert.Equal("metadata.write_failed", error.ErrorCode);
        Assert.True(viewModel.HasPendingChanges);
        Assert.Equal("资料保存失败，请重试。", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Failed_flush_keeps_the_current_owner_and_draft()
    {
        var gateway = new RecordingMetadataGateway { FailOnSave = true };
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        viewModel.DisplayName = "unsaved";

        MetadataFlushFailedException error =
            await Assert.ThrowsAsync<MetadataFlushFailedException>(
                () => viewModel.LoadAsync(
                    SecondOwner,
                    TestContext.Current.CancellationToken));

        Assert.Equal("metadata.write_failed", error.ErrorCode);
        Assert.Equal(FirstOwner, viewModel.Owner);
        Assert.Equal("unsaved", viewModel.DisplayName);
        Assert.True(viewModel.HasPendingChanges);
    }

    [Fact]
    public async Task Explicit_reload_refreshes_the_same_owner()
    {
        var gateway = new RecordingMetadataGateway
        {
            LatestDisplayName = "initial"
        };
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        gateway.LatestDisplayName = "remote update";

        await viewModel.ReloadAsync(
            FirstOwner,
            TestContext.Current.CancellationToken);

        Assert.Equal("remote update", viewModel.DisplayName);
        Assert.False(viewModel.HasPendingChanges);
    }

    [Fact]
    public async Task Blocked_reload_does_not_overwrite_a_draft_saved_while_waiting()
    {
        var gateway = new BlockingMetadataGateway();
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        gateway.BlockNextLoad();

        Task reload = viewModel.ReloadAsync(
            FirstOwner,
            TestContext.Current.CancellationToken);
        await gateway.LoadStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        viewModel.DisplayName = "draft";
        gateway.CompleteBlockedLoad("stale remote");
        await reload;

        Assert.Equal("draft", viewModel.DisplayName);
        Assert.True(viewModel.HasPendingChanges);
        Assert.Equal(FirstOwner, viewModel.Owner);
    }

    [Fact]
    public async Task Blocked_reload_null_result_does_not_clear_a_draft()
    {
        var gateway = new BlockingMetadataGateway();
        var viewModel = new MetadataEditorViewModel(
            gateway,
            new ManualDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);
        gateway.BlockNextLoad();

        Task reload = viewModel.ReloadAsync(
            FirstOwner,
            TestContext.Current.CancellationToken);
        await gateway.LoadStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        viewModel.DisplayName = "draft";
        gateway.CompleteBlockedLoad(null);
        await reload;

        Assert.Equal("draft", viewModel.DisplayName);
        Assert.True(viewModel.HasPendingChanges);
        Assert.Equal(FirstOwner, viewModel.Owner);
    }

    [Fact]
    public async Task Dirty_edit_reports_pending_changes_until_saved()
    {
        var gateway = new RecordingMetadataGateway();
        var scheduler = new ManualDebounceScheduler();
        var viewModel = new MetadataEditorViewModel(
            gateway,
            scheduler,
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(FirstOwner, TestContext.Current.CancellationToken);

        viewModel.DisplayName = "draft";

        Assert.True(viewModel.HasPendingChanges);
        scheduler.AdvanceBy(TimeSpan.FromMilliseconds(500));
        await scheduler.DrainAsync();
        Assert.False(viewModel.HasPendingChanges);
    }

    [Fact]
    public async Task Reapplying_unchanged_taxonomy_selection_does_not_schedule_a_save()
    {
        var author = new TaxonomyTermDto(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            TaxonomyKind.Author,
            "Author",
            "author",
            1);
        var gateway = new RecordingMetadataGateway
        {
            Authors = [author]
        };
        var scheduler = new ManualDebounceScheduler();
        var viewModel = new MetadataEditorViewModel(
            gateway,
            scheduler,
            UiStringTestData.MetadataEditor());
        await viewModel.LoadAsync(
            FirstOwner,
            TestContext.Current.CancellationToken);

        viewModel.ApplyTaxonomySelection(TaxonomyKind.Author, [author]);
        scheduler.AdvanceBy(TimeSpan.FromMilliseconds(500));
        await scheduler.DrainAsync();

        Assert.Equal(0, gateway.SaveCount);
        Assert.False(viewModel.HasPendingChanges);
        Assert.Equal(0, viewModel.CurrentVersion);
    }

    private sealed class RecordingMetadataGateway : IMetadataEditorService
    {
        public int SaveCount { get; private set; }

        public MetadataUpdate? LastUpdate { get; private set; }

        public List<MetadataOwner> SavedOwners { get; } = [];

        public bool ConflictOnSave { get; init; }

        public bool FailOnSave { get; init; }

        public string? LatestDisplayName { get; set; }

        public IReadOnlyList<TaxonomyTermDto> Authors { get; init; } = [];

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken) =>
            Task.FromResult<MetadataDocument?>(new MetadataDocument(
                owner,
                LatestDisplayName,
                Authors,
                null,
                [],
                ConflictOnSave ? 2 : 0));

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            SaveCount++;
            LastUpdate = update;
            SavedOwners.Add(owner);
            if (ConflictOnSave)
            {
                return Task.FromResult(new MetadataSaveResult(
                    false,
                    2,
                    "metadata.version_conflict"));
            }

            if (FailOnSave)
            {
                return Task.FromResult(new MetadataSaveResult(
                    false,
                    update.ExpectedVersion,
                    "metadata.write_failed"));
            }

            return Task.FromResult(new MetadataSaveResult(
                true,
                update.ExpectedVersion + 1,
                null));
        }
    }

    private sealed class BlockingMetadataGateway : IMetadataEditorService
    {
        private TaskCompletionSource _loadStarted = CreateSignal();
        private TaskCompletionSource<MetadataDocument?>? _blockedLoad;
        private MetadataOwner? _blockedOwner;
        private bool _blockNextLoad;

        public Task LoadStarted => _loadStarted.Task;

        public void BlockNextLoad()
        {
            _blockNextLoad = true;
            _loadStarted = CreateSignal();
            _blockedLoad = new TaskCompletionSource<MetadataDocument?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void CompleteBlockedLoad(string? displayName)
        {
            MetadataOwner owner = _blockedOwner
                ?? throw new InvalidOperationException("No blocked load.");
            _blockedLoad?.TrySetResult(displayName is null
                ? null
                : new MetadataDocument(
                    owner,
                    displayName,
                    [],
                    null,
                    [],
                    0));
        }

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            if (!_blockNextLoad)
            {
                return Task.FromResult<MetadataDocument?>(new MetadataDocument(
                    owner,
                    "initial",
                    [],
                    null,
                    [],
                    0));
            }

            _blockNextLoad = false;
            _blockedOwner = owner;
            _loadStarted.TrySetResult();
            return _blockedLoad!.Task;
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            _ = owner;
            _ = cancellationToken;
            return Task.FromResult(new MetadataSaveResult(
                true,
                update.ExpectedVersion + 1,
                null));
        }

        private static TaskCompletionSource CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ManualDebounceScheduler : IDebounceScheduler
    {
        private readonly List<ScheduledDelay> _delays = [];
        private TimeSpan _elapsed;

        public Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource();
            CancellationTokenRegistration registration = cancellationToken.Register(
                () => completion.TrySetCanceled(cancellationToken));
            _delays.Add(new ScheduledDelay(
                _elapsed + delay,
                completion,
                registration));
            return completion.Task;
        }

        public void AdvanceBy(TimeSpan duration)
        {
            _elapsed += duration;
            foreach (ScheduledDelay delay in _delays.Where(
                         item => item.DueAt <= _elapsed).ToArray())
            {
                delay.Registration.Dispose();
                delay.Completion.TrySetResult();
                _delays.Remove(delay);
            }
        }

        public async Task DrainAsync()
        {
            for (int iteration = 0; iteration < 8; iteration++)
            {
                await Task.Yield();
            }
        }

        private sealed record ScheduledDelay(
            TimeSpan DueAt,
            TaskCompletionSource Completion,
            CancellationTokenRegistration Registration);
    }
}
