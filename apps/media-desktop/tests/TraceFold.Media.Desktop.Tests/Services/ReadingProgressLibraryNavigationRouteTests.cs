using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class ReadingProgressLibraryNavigationRouteTests
{
    [Fact]
    public async Task Current_open_result_activates_the_same_host_main_window()
    {
        Guid assetId = Guid.NewGuid();
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(
            () => OpenedResult(
                shell.BeginPageNavigation(),
                requestGeneration: 17,
                selectionGeneration: 23));
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                assetId,
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Opened,
            result);
        Assert.Equal(assetId, navigation.AssetId);
        Assert.Equal(1, activator.CallCount);
        Assert.True(activator.LastCurrentCheck);
        Assert.Equal(assetId, selections.LastCommittedAssetId);
        Assert.Equal(17, selections.LastCommittedRequestGeneration);
        Assert.Equal(23, selections.LastCommittedSelectionGeneration);
    }

    [Fact]
    public async Task Main_window_change_while_reading_progress_is_querying_prevents_navigation()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(
            () => OpenedResult(shell));
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();
        _ = shell.BeginPageNavigation();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Superseded,
            result);
        Assert.Null(navigation.AssetId);
        Assert.Equal(0, activator.CallCount);
    }

    [Fact]
    public async Task Main_window_selection_change_while_querying_prevents_navigation()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(
            () => OpenedResult(shell));
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();
        selections.Current = selections.Current with
        {
            SelectionGeneration = selections.Current.SelectionGeneration + 1,
            SelectionAssetId = Guid.NewGuid()
        };

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Superseded,
            result);
        Assert.Null(navigation.AssetId);
        Assert.Equal(0, activator.CallCount);
    }

    [Fact]
    public async Task Newer_main_window_navigation_prevents_foreground_activation()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(() =>
        {
            long committedVersion = shell.BeginPageNavigation();
            _ = shell.BeginPageNavigation();
            return OpenedResult(
                committedVersion,
                requestGeneration: 2,
                selectionGeneration: 2);
        });
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Superseded,
            result);
        Assert.Equal(0, activator.CallCount);
    }

    [Fact]
    public async Task Stale_progress_window_selection_cannot_activate_the_open_target()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        bool progressCurrent = true;
        var navigation = new RecordingNavigation(() =>
        {
            progressCurrent = false;
            return OpenedResult(shell);
        });
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                () => progressCurrent,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Superseded,
            result);
        Assert.Equal(0, activator.CallCount);
    }

    [Fact]
    public async Task Foreground_failure_reports_the_committed_navigation_without_success()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(
            () => OpenedResult(shell));
        var activator = new RecordingActivator(
            ReadingProgressMainWindowActivationOutcome.Unavailable);
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome
                .CommittedButActivationFailed,
            result);
        Assert.Equal(1, activator.CallCount);
    }

    [Fact]
    public async Task Selection_can_become_stale_after_restore_and_prevent_activate()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(
            () => OpenedResult(shell));
        var activator = new RecordingActivator(
            beforeActivate: current =>
            {
                _ = current();
                selections.Committed = false;
            });
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Superseded,
            result);
        Assert.Equal(1, activator.CallCount);
        Assert.False(activator.LastCurrentCheck);
        Assert.False(activator.Activated);
    }

    [Fact]
    public async Task Presentation_failure_after_page_commit_is_not_reported_as_opened()
    {
        var shell = ReadyShell();
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(
            () =>
            {
                long navigationVersion = shell.BeginPageNavigation();
                return new(
                    SearchNavigationOutcome.Failed,
                    "desktop.search.selection_presentation_failed",
                    navigationVersion);
            });
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome
                .CommittedWithPresentationFailure,
            result);
        Assert.Equal(0, activator.CallCount);
    }

    [Fact]
    public async Task Host_identity_change_prevents_activation_of_an_old_result()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        var shell = new ShellViewModel(startup);
        var selections = new RecordingSelectionInspector();
        var navigation = new RecordingNavigation(() =>
        {
            long navigationVersion = shell.BeginPageNavigation();
            startup.Publish(new StartupStatus(
                StartupState.Failed,
                "host changed",
                []));
            return new(
                SearchNavigationOutcome.Opened,
                NavigationVersion: navigationVersion,
                LibrarySelectionRequestGeneration: 2,
                LibrarySelectionGeneration: 2);
        });
        var activator = new RecordingActivator();
        var route = new ReadingProgressLibraryNavigationRoute(
            navigation,
            selections,
            activator,
            shell);
        ReadingProgressLibraryNavigationTicket ticket =
            route.Capture();

        ReadingProgressLibraryNavigationOutcome result =
            await route.OpenAsync(
                Guid.NewGuid(),
                ticket,
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressLibraryNavigationOutcome.Superseded,
            result);
        Assert.Equal(0, activator.CallCount);
    }

    [Fact]
    public async Task Activator_without_the_same_host_main_window_is_unavailable()
    {
        var activator = new ReadingProgressMainWindowActivator(
            new InlineUiDispatcher(),
            new WindowContext());

        ReadingProgressMainWindowActivationOutcome outcome =
            await activator.ActivateAsync(
                static () => true,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ReadingProgressMainWindowActivationOutcome.Unavailable,
            outcome);
    }

    private static SearchNavigationResult OpenedResult(
        ShellViewModel shell) =>
        OpenedResult(
            shell.BeginPageNavigation(),
            requestGeneration: 2,
            selectionGeneration: 2);

    private static SearchNavigationResult OpenedResult(
        long navigationVersion,
        long requestGeneration,
        long selectionGeneration) =>
        new(
            SearchNavigationOutcome.Opened,
            NavigationVersion: navigationVersion,
            LibrarySelectionRequestGeneration: requestGeneration,
            LibrarySelectionGeneration: selectionGeneration);

    private static ShellViewModel ReadyShell()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        return new ShellViewModel(startup);
    }

    private sealed class RecordingNavigation(
        Func<SearchNavigationResult> result)
        : ILibraryAssetNavigationAdapter
    {
        public Guid? AssetId { get; private set; }

        public Task<SearchNavigationResult> OpenLibraryAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssetId = assetId;
            return Task.FromResult(result());
        }
    }

    private sealed class RecordingSelectionInspector(
        ReadingProgressLibrarySelectionSnapshot? initial = null)
        : IReadingProgressLibrarySelectionInspector
    {
        public ReadingProgressLibrarySelectionSnapshot Current { get; set; } =
            initial ?? new(
                SelectionGeneration: 1,
                SearchTargetGeneration: 1,
                IsSingleSelection: false,
                SelectionAssetId: null,
                SelectedAssetId: null,
                InspectorAssetId: null);

        public bool Committed { get; set; } = true;

        public Guid? LastCommittedAssetId { get; private set; }

        public long LastCommittedRequestGeneration { get; private set; }

        public long LastCommittedSelectionGeneration { get; private set; }

        public ReadingProgressLibrarySelectionSnapshot Capture() =>
            Current;

        public bool IsUnchanged(
            ReadingProgressLibrarySelectionSnapshot snapshot) =>
            snapshot == Current;

        public bool IsCommitted(
            Guid assetId,
            long requestGeneration,
            long selectionGeneration)
        {
            LastCommittedAssetId = assetId;
            LastCommittedRequestGeneration = requestGeneration;
            LastCommittedSelectionGeneration = selectionGeneration;
            return Committed
                && assetId != Guid.Empty
                && requestGeneration > 0
                && selectionGeneration > 0;
        }
    }

    private sealed class RecordingActivator(
        ReadingProgressMainWindowActivationOutcome result =
            ReadingProgressMainWindowActivationOutcome.Activated,
        Action<Func<bool>>? beforeActivate = null)
        : IReadingProgressMainWindowActivator
    {
        public int CallCount { get; private set; }

        public bool LastCurrentCheck { get; private set; }

        public bool Activated { get; private set; }

        public Task<ReadingProgressMainWindowActivationOutcome> ActivateAsync(
            Func<bool> isCurrent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            beforeActivate?.Invoke(isCurrent);
            LastCurrentCheck = isCurrent();
            if (!LastCurrentCheck)
            {
                return Task.FromResult(
                    ReadingProgressMainWindowActivationOutcome.Superseded);
            }

            Activated =
                result == ReadingProgressMainWindowActivationOutcome.Activated;
            return Task.FromResult(result);
        }
    }

    private sealed class InlineUiDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }
}
