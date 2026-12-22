using TraceFold.Media.Application.Comics;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

/// <summary>
/// Static source definitions only. These fakes do not create a real Window,
/// resolve the production Host or exercise WinUI activation.
/// </summary>
public sealed class ComicEditorWindowCoordinatorTests
{
    private static readonly Guid AssetId =
        Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid SourceVersionId =
        Guid.Parse("22222222-3333-4555-8666-777777777777");
    private static readonly string SourceSha256 = new('A', 64);
    private static readonly ComicLibraryBinding Binding = new(
        @"C:\TraceFold-Tests\library.db",
        @"C:\TraceFold-Tests\library");

    [Fact]
    public async Task Creating_and_repeated_open_share_one_window()
    {
        var admission = new ComicReaderWriteAdmission();
        var loadStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var loadRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModels = new FakeViewModelFactory(
            () => new FakeEditorSession(
                loadStarted,
                loadRelease.Task,
                closeSucceeds: true));
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Task<ComicEditorOpenResult> first =
            coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None);
        await loadStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task<ComicEditorOpenResult> repeated =
            coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None);

        Assert.False(repeated.IsCompleted);
        Assert.Empty(windows.Windows);
        loadRelease.TrySetResult(true);
        Assert.Equal(
            ComicEditorOpenResult.Opened,
            await first);
        Assert.Equal(
            ComicEditorOpenResult.ActivatedExisting,
            await repeated);
        Assert.Single(viewModels.Sessions);
        Assert.Single(windows.Windows);
        Assert.Equal(2, windows.Windows[0].ActivateCount);
    }

    [Fact]
    public async Task Different_comic_is_refused_without_closing_existing_editor()
    {
        var admission = new ComicReaderWriteAdmission();
        var viewModels = new FakeViewModelFactory(
            () => new FakeEditorSession(
                completedLoadStarted(),
                Task.CompletedTask,
                closeSucceeds: true));
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.Equal(
            ComicEditorOpenResult.Opened,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        Assert.Equal(
            ComicEditorOpenResult.AnotherEditorOpen,
            await coordinator.OpenAsync(
                Target(
                    assetId: Guid.Parse(
                        "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee")),
                "Other",
                CancellationToken.None));

        Assert.Single(viewModels.Sessions);
        Assert.Equal(0, windows.Windows[0].CloseCount);
    }

    [Fact]
    public async Task Editor_owns_all_writes_until_successful_close()
    {
        var admission = new ComicReaderWriteAdmission();
        var session = new FakeEditorSession(
            completedLoadStarted(),
            Task.CompletedTask,
            closeSucceeds: true);
        var viewModels = new FakeViewModelFactory(() => session);
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.Equal(
            ComicEditorOpenResult.Opened,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        await Assert.ThrowsAsync<
            ComicReaderWriteOwnershipConflictException>(async () =>
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None));
        await using (await admission.BeginWriteAsync(
            AssetId,
            ComicReaderWriteRole.Editor,
            CancellationToken.None))
        {
        }

        Assert.True(await windows.Windows[0].RequestCloseAsync());
        Assert.Equal(1, session.CloseCount);
        Assert.Equal(1, windows.Windows[0].CloseCount);

        await using (await admission.BeginWriteAsync(
            AssetId,
            ComicReaderWriteRole.Inspector,
            CancellationToken.None))
        {
        }
    }

    [Fact]
    public async Task Close_failure_retains_window_and_editor_ownership()
    {
        var admission = new ComicReaderWriteAdmission();
        var session = new FakeEditorSession(
            completedLoadStarted(),
            Task.CompletedTask,
            closeSucceeds: false);
        var viewModels = new FakeViewModelFactory(() => session);
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        await coordinator.OpenAsync(
            Target(),
            "Book",
            CancellationToken.None);
        Assert.False(await windows.Windows[0].RequestCloseAsync());
        Assert.Equal(0, windows.Windows[0].CloseCount);
        Assert.Equal(
            ComicEditorOpenResult.ActivatedExisting,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        await Assert.ThrowsAsync<
            ComicReaderWriteOwnershipConflictException>(async () =>
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None));
    }

    [Fact]
    public async Task Window_creation_cleanup_failure_retains_editor_ownership()
    {
        var admission = new ComicReaderWriteAdmission();
        var viewModels = new FakeViewModelFactory(
            () => new FakeEditorSession(
                completedLoadStarted(),
                Task.CompletedTask,
                closeSucceeds: false));
        var windows = new FakeWindowFactory
        {
            ThrowOnCreate = true
        };
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.Equal(
            ComicEditorOpenResult.CleanupFailed,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        Assert.Empty(windows.Windows);
        await Assert.ThrowsAsync<
            ComicReaderWriteOwnershipConflictException>(async () =>
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None));
    }

    [Fact]
    public async Task Native_window_close_failure_retains_editor_ownership()
    {
        var admission = new ComicReaderWriteAdmission();
        var session = new FakeEditorSession(
            completedLoadStarted(),
            Task.CompletedTask,
            closeSucceeds: true);
        var viewModels = new FakeViewModelFactory(() => session);
        var windows = new FakeWindowFactory
        {
            ThrowOnClose = true
        };
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        await coordinator.OpenAsync(
            Target(),
            "Book",
            CancellationToken.None);
        Assert.False(await windows.Windows[0].RequestCloseAsync());
        await Assert.ThrowsAsync<
            ComicReaderWriteOwnershipConflictException>(async () =>
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None));
    }

    [Fact]
    public async Task Native_closed_cleanup_failure_remains_owned_and_retryable()
    {
        var admission = new ComicReaderWriteAdmission();
        var session = new FakeEditorSession(
            completedLoadStarted(),
            Task.CompletedTask,
            closeSucceeds: true);
        var viewModels = new FakeViewModelFactory(() => session);
        var windows = new FakeWindowFactory
        {
            CloseFailuresBeforeSuccess = 1
        };
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.Equal(
            ComicEditorOpenResult.Opened,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        Assert.False(await windows.Windows[0].RequestCloseAsync());
        Assert.True(windows.Windows[0].IsClosed);
        Assert.Equal(1, windows.Windows[0].CloseAttemptCount);
        Assert.Equal(1, windows.Windows[0].NativeCloseCount);
        Assert.Equal(0, windows.Windows[0].CloseCount);
        await Assert.ThrowsAsync<
            ComicReaderWriteOwnershipConflictException>(async () =>
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None));

        Assert.True(await windows.Windows[0].RequestCloseAsync());
        Assert.Equal(2, windows.Windows[0].CloseAttemptCount);
        Assert.Equal(1, windows.Windows[0].NativeCloseCount);
        Assert.Equal(1, windows.Windows[0].CloseCount);
        await using (await admission.BeginWriteAsync(
            AssetId,
            ComicReaderWriteRole.Inspector,
            CancellationToken.None))
        {
        }
    }

    [Fact]
    public async Task Host_shutdown_seals_new_editor_admission()
    {
        var admission = new ComicReaderWriteAdmission();
        var viewModels = new FakeViewModelFactory(
            () => new FakeEditorSession(
                completedLoadStarted(),
                Task.CompletedTask,
                closeSucceeds: true));
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.True(await coordinator.CloseAllForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(
            ComicEditorOpenResult.Unavailable,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        await Assert.ThrowsAsync<
            ComicReaderWriteOwnershipConflictException>(async () =>
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None));
    }

    [Fact]
    public async Task Editor_ownership_waits_for_active_inspector_write()
    {
        var admission = new ComicReaderWriteAdmission();
        IAsyncDisposable inspectorWrite =
            await admission.BeginWriteAsync(
                AssetId,
                ComicReaderWriteRole.Inspector,
                CancellationToken.None);
        ValueTask<IAsyncDisposable> editorAdmission =
            admission.AcquireEditorAsync(
                AssetId,
                TestContext.Current.CancellationToken);

        Assert.False(editorAdmission.IsCompleted);
        await inspectorWrite.DisposeAsync();
        await using IAsyncDisposable ownership =
            await editorAdmission;
    }

    [Fact]
    public async Task Editor_close_waits_for_a_later_write_after_an_earlier_drain()
    {
        var admission = new ComicReaderWriteAdmission();
        await using IAsyncDisposable ownership =
            await admission.AcquireEditorAsync(
                AssetId,
                TestContext.Current.CancellationToken);
        IAsyncDisposable first = await admission.BeginWriteAsync(
            AssetId,
            ComicReaderWriteRole.Editor,
            CancellationToken.None);
        await first.DisposeAsync();
        IAsyncDisposable second = await admission.BeginWriteAsync(
            AssetId,
            ComicReaderWriteRole.Editor,
            CancellationToken.None);

        ValueTask releasing = ownership.DisposeAsync();

        Assert.False(releasing.IsCompleted);
        await second.DisposeAsync();
        await releasing;
    }

    [Fact]
    public async Task Same_asset_with_changed_source_requires_reload()
    {
        var admission = new ComicReaderWriteAdmission();
        var viewModels = new FakeViewModelFactory(
            () => new FakeEditorSession(
                completedLoadStarted(),
                Task.CompletedTask,
                closeSucceeds: true));
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.Equal(
            ComicEditorOpenResult.Opened,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        Assert.Equal(
            ComicEditorOpenResult.TargetChanged,
            await coordinator.OpenAsync(
                Target(
                    binding: new(
                        @"C:\TraceFold-Tests\other.db",
                        @"C:\TraceFold-Tests\other-library")),
                "Book",
                CancellationToken.None));
        Assert.Equal(
            ComicEditorOpenResult.TargetChanged,
            await coordinator.OpenAsync(
                Target(Guid.Parse(
                    "33333333-4444-4555-8666-777777777777")),
                "Book",
                CancellationToken.None));
        Assert.Equal(1, windows.Windows[0].ActivateCount);
    }

    [Fact]
    public async Task Loaded_session_must_match_captured_source_before_open_succeeds()
    {
        var admission = new ComicReaderWriteAdmission();
        var session = new FakeEditorSession(
            completedLoadStarted(),
            Task.CompletedTask,
            closeSucceeds: true,
            matchesTarget: false);
        var viewModels = new FakeViewModelFactory(() => session);
        var windows = new FakeWindowFactory();
        var coordinator = CreateCoordinator(
            admission,
            viewModels,
            windows);

        Assert.Equal(
            ComicEditorOpenResult.TargetChanged,
            await coordinator.OpenAsync(
                Target(),
                "Book",
                CancellationToken.None));
        Assert.Equal(1, session.CloseCount);
        Assert.Empty(windows.Windows);
        await using (await admission.BeginWriteAsync(
            AssetId,
            ComicReaderWriteRole.Inspector,
            CancellationToken.None))
        {
        }
    }

    private static ComicEditorWindowCoordinator CreateCoordinator(
        ComicReaderWriteAdmission admission,
        FakeViewModelFactory viewModels,
        FakeWindowFactory windows) =>
        new(
            new ImmediateUiDispatcher(),
            admission,
            viewModels,
            windows,
            new ComicReaderViewModel(
                UiStringTestData.FromResources("zh-Hans"),
                writeAdmission: admission));

    private static ComicEditorTarget Target(
        Guid? sourceVersionId = null,
        ComicLibraryBinding? binding = null,
        Guid? assetId = null) =>
        ComicEditorTarget.Create(
            binding ?? Binding,
            assetId ?? AssetId,
            ComicSourceKind.CbzArchive,
            sourceVersionId ?? SourceVersionId,
            SourceSha256);

    private static TaskCompletionSource<bool> completedLoadStarted()
    {
        var started = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        started.TrySetResult(true);
        return started;
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }

    private sealed class FakeViewModelFactory(
        Func<FakeEditorSession> create) : IComicEditorViewModelFactory
    {
        public List<FakeEditorSession> Sessions { get; } = [];

        public IComicEditorSession CreateEditor()
        {
            FakeEditorSession session = create();
            Sessions.Add(session);
            return session;
        }
    }

    private sealed class FakeEditorSession(
        TaskCompletionSource<bool> loadStarted,
        Task loadCompleted,
        bool closeSucceeds,
        bool matchesTarget = true) : IComicEditorSession
    {
        public Guid AssetId => Guid.Empty;
        public bool Matches(ComicEditorTarget target)
        {
            _ = target;
            return matchesTarget;
        }

        public int LoadCount { get; private set; }
        public int CloseCount { get; private set; }

        public async Task LoadAsync(CancellationToken cancellationToken)
        {
            LoadCount++;
            loadStarted.TrySetResult(true);
            await loadCompleted.WaitAsync(cancellationToken);
        }

        public Task<bool> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CloseCount++;
            return Task.FromResult(closeSucceeds);
        }
    }

    private sealed class FakeWindowFactory : IComicEditorWindowFactory
    {
        public List<FakeWindow> Windows { get; } = [];
        public bool ThrowOnCreate { get; init; }
        public bool ThrowOnClose { get; init; }
        public int CloseFailuresBeforeSuccess { get; init; }

        public IComicEditorWindow Create(
            IComicEditorSession session,
            string displayName,
            Func<Task<bool>> requestClose)
        {
            _ = session;
            _ = displayName;
            if (ThrowOnCreate)
            {
                throw new InvalidOperationException(
                    "fixture window creation failure");
            }

            var window = new FakeWindow(
                requestClose,
                ThrowOnClose,
                CloseFailuresBeforeSuccess);
            Windows.Add(window);
            return window;
        }
    }

    private sealed class FakeWindow(
        Func<Task<bool>> requestClose,
        bool throwOnClose,
        int closeFailuresBeforeSuccess) : IComicEditorWindow
    {
        private int _closeFailuresRemaining = closeFailuresBeforeSuccess;

        public int ActivateCount { get; private set; }
        public int CloseAttemptCount { get; private set; }
        public int NativeCloseCount { get; private set; }
        public int CloseCount { get; private set; }
        public bool IsClosed { get; private set; }

        public void InitializePresentation()
        {
        }

        public void Activate() => ActivateCount++;

        public Task CloseAfterOwnerApprovedAsync()
        {
            CloseAttemptCount++;
            if (throwOnClose)
            {
                return Task.FromException(
                    new InvalidOperationException(
                        "fixture native close failure"));
            }

            if (!IsClosed)
            {
                NativeCloseCount++;
                IsClosed = true;
            }

            if (_closeFailuresRemaining > 0)
            {
                _closeFailuresRemaining--;
                return Task.FromException(
                    new InvalidOperationException(
                        "fixture presentation cleanup failure"));
            }

            CloseCount++;
            return Task.CompletedTask;
        }

        public async Task<bool> RequestCloseAsync()
        {
            bool closed = await requestClose();
            return closed;
        }
    }
}
