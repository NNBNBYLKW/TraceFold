using System.Xml.Linq;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class RecentSoftwareImportActivityViewModelTests
{
    [Fact]
    public async Task Explicit_refresh_projects_all_result_states_and_missing_name()
    {
        Guid committedId = Guid.NewGuid();
        Guid packageId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    committedId,
                    packageId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package"),
                Row(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    SoftwareImportState.Prepared,
                    SoftwareImportCommitKnowledge.NotAttempted,
                    RecentSoftwareImportResultState.NonTerminal),
                Row(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    SoftwareImportState.Blocked,
                    SoftwareImportCommitKnowledge.NotAttempted,
                    RecentSoftwareImportResultState.Blocked,
                    errorCode: "software.import.failed"),
                Row(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Unknown,
                    RecentSoftwareImportResultState.Unconfirmed)
            ],
            HasMore: true)));
        ActivityPageViewModel viewModel = CreateViewModel(service);

        Assert.Equal(0, service.CallCount);
        Assert.True(viewModel.CanRefreshSoftwareImports);

        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Equal(1, service.CallCount);
        Assert.True(viewModel.HasSoftwareImportsSnapshot);
        Assert.True(viewModel.HasMoreSoftwareImports);
        Assert.Equal(4, viewModel.SoftwareImportRows.Count);
        Assert.Equal(
            "Imported and confirmed",
            viewModel.SoftwareImportRows[0].StatusText);
        Assert.Equal(
            "No confirmed import result yet",
            viewModel.SoftwareImportRows[1].StatusText);
        Assert.Equal(
            "Import blocked",
            viewModel.SoftwareImportRows[2].StatusText);
        Assert.Equal(
            "Import result unconfirmed",
            viewModel.SoftwareImportRows[3].StatusText);
        Assert.Contains(
            "Registered name: Imported package",
            viewModel.SoftwareImportRows[0].NameText,
            StringComparison.Ordinal);
        Assert.Contains(
            "Registered name: unavailable",
            viewModel.SoftwareImportRows[1].NameText,
            StringComparison.Ordinal);
        Assert.Contains(
            "4 import records are loaded",
            viewModel.SoftwareImportsCoverageText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.SoftwareImportRows[1].ObservationVisibility);
    }

    [Fact]
    public async Task Load_older_appends_uses_the_exact_cursor_and_refresh_restarts()
    {
        RecentSoftwareImportRow[] firstRows = Enumerable.Range(1, 20)
            .Select(index => Row(
                Guid.Parse($"10000000-0000-0000-0000-{index:D12}"),
                Guid.NewGuid(),
                SoftwareImportState.Prepared,
                SoftwareImportCommitKnowledge.NotAttempted,
                RecentSoftwareImportResultState.NonTerminal,
                name: $"First page {index}"))
            .ToArray();
        var cursor = new RecentSoftwareImportPageCursor(
            638900000000000000,
            firstRows[^1].StoredImportOperationId);
        RecentSoftwareImportRow[] olderRows =
        [
            Row(
                Guid.Parse("20000000-0000-0000-0000-000000000001"),
                Guid.NewGuid(),
                SoftwareImportState.Prepared,
                SoftwareImportCommitKnowledge.NotAttempted,
                RecentSoftwareImportResultState.NonTerminal,
                name: "Older 1"),
            Row(
                Guid.Parse("20000000-0000-0000-0000-000000000002"),
                Guid.NewGuid(),
                SoftwareImportState.Prepared,
                SoftwareImportCommitKnowledge.NotAttempted,
                RecentSoftwareImportResultState.NonTerminal,
                name: "Older 2")
        ];
        RecentSoftwareImportRow refreshed =
            Row(
                Guid.Parse("30000000-0000-0000-0000-000000000001"),
                Guid.NewGuid(),
                SoftwareImportState.Prepared,
                SoftwareImportCommitKnowledge.NotAttempted,
                RecentSoftwareImportResultState.NonTerminal,
                name: "Refreshed");
        var service = new RecordingPagedRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportPage(
                firstRows,
                HasMore: true,
                cursor)),
            Task.FromResult(new RecentSoftwareImportPage(
                olderRows,
                HasMore: false,
                NextCursor: null)),
            Task.FromResult(new RecentSoftwareImportPage(
                [refreshed],
                HasMore: false,
                NextCursor: null)));
        ActivityPageViewModel viewModel = CreateViewModel(service);

        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Equal(20, viewModel.SoftwareImportRows.Count);
        Assert.True(viewModel.HasMoreSoftwareImports);
        Assert.True(viewModel.CanLoadOlderSoftwareImports);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.SoftwareImportsLoadMoreVisibility);

        await viewModel.LoadOlderSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Equal(22, viewModel.SoftwareImportRows.Count);
        Assert.Equal(
            new RecentSoftwareImportPageCursor?[] { null, cursor },
            service.RequestedCursors);
        Assert.False(viewModel.HasMoreSoftwareImports);
        Assert.False(viewModel.CanLoadOlderSoftwareImports);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.SoftwareImportsLoadMoreVisibility);

        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Equal(
            "Refreshed",
            Assert.Single(viewModel.SoftwareImportRows)
                .Source.RegisteredDisplayName);
        Assert.Equal(
            new RecentSoftwareImportPageCursor?[] { null, cursor, null },
            service.RequestedCursors);
    }

    [Fact]
    public async Task Failed_older_page_keeps_rows_and_cursor_for_retry()
    {
        RecentSoftwareImportRow first = Row(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SoftwareImportState.Prepared,
            SoftwareImportCommitKnowledge.NotAttempted,
            RecentSoftwareImportResultState.NonTerminal);
        var cursor = new RecentSoftwareImportPageCursor(
            638900000000000000,
            first.StoredImportOperationId);
        RecentSoftwareImportRow older = Row(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SoftwareImportState.Prepared,
            SoftwareImportCommitKnowledge.NotAttempted,
            RecentSoftwareImportResultState.NonTerminal);
        var service = new RecordingPagedRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportPage(
                [first],
                HasMore: true,
                cursor)),
            Task.FromException<RecentSoftwareImportPage>(
                new IOException("older read failed")),
            Task.FromResult(new RecentSoftwareImportPage(
                [older],
                HasMore: false,
                NextCursor: null)));
        ActivityPageViewModel viewModel = CreateViewModel(service);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel original =
            Assert.Single(viewModel.SoftwareImportRows);

        await viewModel.LoadOlderSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Same(original, Assert.Single(viewModel.SoftwareImportRows));
        Assert.True(viewModel.CanLoadOlderSoftwareImports);
        Assert.Contains(
            "loaded rows and continuation position are unchanged",
            viewModel.SoftwareImportsStatusMessage,
            StringComparison.Ordinal);

        await viewModel.LoadOlderSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.SoftwareImportRows.Count);
        Assert.Equal(
            new RecentSoftwareImportPageCursor?[] { null, cursor, cursor },
            service.RequestedCursors);
    }

    [Fact]
    public async Task Leaving_activity_discards_a_late_older_page()
    {
        RecentSoftwareImportRow first = Row(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SoftwareImportState.Prepared,
            SoftwareImportCommitKnowledge.NotAttempted,
            RecentSoftwareImportResultState.NonTerminal);
        var cursor = new RecentSoftwareImportPageCursor(
            638900000000000000,
            first.StoredImportOperationId);
        var olderStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var olderCompletion =
            new TaskCompletionSource<RecentSoftwareImportPage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingPagedRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportPage(
                [first],
                HasMore: true,
                cursor)),
            OldPage(olderStarted, olderCompletion));
        (ActivityPageViewModel viewModel, ShellViewModel shell) =
            CreateViewModelWithShell(service);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        Task load =
            viewModel.LoadOlderSoftwareImportsCommand.ExecuteAsync(null);
        await olderStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        shell.SelectedPageKey = "inbox";
        viewModel.SuspendForNavigation();
        olderCompletion.SetResult(new RecentSoftwareImportPage(
            [
                Row(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    SoftwareImportState.Prepared,
                    SoftwareImportCommitKnowledge.NotAttempted,
                    RecentSoftwareImportResultState.NonTerminal)
            ],
            HasMore: false,
            NextCursor: null));
        await load.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.SoftwareImportRows);
        Assert.False(viewModel.HasSoftwareImportsSnapshot);
        Assert.False(viewModel.CanLoadOlderSoftwareImports);
    }

    [Fact]
    public async Task Source_cleanup_projection_keeps_default_recorded_and_zip_states_distinct()
    {
        Guid keptOperationId = Guid.NewGuid();
        Guid declinedOperationId = Guid.NewGuid();
        Guid zipOperationId = Guid.NewGuid();
        Guid unknownOperationId = Guid.NewGuid();
        RecentSoftwareImportRow keptDirectory = Row(
            keptOperationId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            name: "Directory package",
            sourceCleanupState: SoftwareSourceCleanupState.Kept,
            sourceKind: SoftwarePackageSourceKind.Directory);
        RecentSoftwareImportRow declinedDirectory = Row(
            declinedOperationId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            name: "Declined package",
            sourceCleanupState: SoftwareSourceCleanupState.Declined,
            sourceKind: SoftwarePackageSourceKind.Directory);
        RecentSoftwareImportRow zip = Row(
            zipOperationId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            name: "ZIP package",
            sourceCleanupState: SoftwareSourceCleanupState.Kept,
            sourceKind: SoftwarePackageSourceKind.ZipArchive);
        RecentSoftwareImportRow unknown = Row(
            unknownOperationId,
            Guid.NewGuid(),
            SoftwareImportState.Prepared,
            SoftwareImportCommitKnowledge.NotAttempted,
            RecentSoftwareImportResultState.NonTerminal,
            sourceCleanupState: null,
            sourceKind: null);
        var service = new RecordingRecentSoftwareImportService(
            (operationId, _) => Task.FromResult<
                RecentSoftwareImportRow?>(
                operationId == declinedOperationId
                    ? declinedDirectory
                    : null),
            Task.FromResult(new RecentSoftwareImportSnapshot(
                [keptDirectory, declinedDirectory, zip, unknown],
                HasMore: false)));
        ActivityPageViewModel viewModel = CreateViewModel(service);

        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        RecentSoftwareImportRowViewModel keptRow =
            viewModel.SoftwareImportRows.Single(row =>
                row.Source.ImportOperationId == keptOperationId);
        RecentSoftwareImportRowViewModel declinedRow =
            viewModel.SoftwareImportRows.Single(row =>
                row.Source.ImportOperationId == declinedOperationId);
        RecentSoftwareImportRowViewModel zipRow =
            viewModel.SoftwareImportRows.Single(row =>
                row.Source.ImportOperationId == zipOperationId);
        RecentSoftwareImportRowViewModel unknownRow =
            viewModel.SoftwareImportRows.Single(row =>
                row.Source.ImportOperationId == unknownOperationId);
        Assert.Contains(
            "no cleanup decision",
            keptRow.SourceCleanupText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "persisted decision",
            keptRow.SourceCleanupText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "persisted decision",
            declinedRow.SourceCleanupText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "ZIP",
            zipRow.SourceCleanupText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "unknown",
            unknownRow.SourceCleanupText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            keptRow.SourceCleanupText,
            keptRow.AccessibleName,
            StringComparison.Ordinal);

        viewModel.SoftwareImportLookupIdText =
            declinedOperationId.ToString("D");
        await viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);

        RecentSoftwareImportRowViewModel lookup =
            Assert.Single(viewModel.SoftwareImportLookupRows);
        Assert.Equal(
            declinedRow.SourceCleanupText,
            lookup.SourceCleanupText);
    }

    [Fact]
    public async Task Read_failure_does_not_rewrite_existing_rows_as_import_failures()
    {
        Guid operationId = Guid.NewGuid();
        RecentSoftwareImportSnapshot success = new(
            [
                Row(
                    operationId,
                    Guid.NewGuid(),
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Stable package")
            ],
            HasMore: false);
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(success),
            Task.FromException<RecentSoftwareImportSnapshot>(
                new IOException("read failed")));
        ActivityPageViewModel viewModel = CreateViewModel(service);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel stable =
            Assert.Single(viewModel.SoftwareImportRows);

        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        Assert.Same(stable, Assert.Single(viewModel.SoftwareImportRows));
        Assert.True(viewModel.HasSoftwareImportsSnapshot);
        Assert.Contains(
            "not treated as an import failure",
            viewModel.SoftwareImportsStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            "Imported and confirmed",
            stable.StatusText);
    }

    [Fact]
    public async Task Leaving_activity_discards_a_late_import_result()
    {
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var completion =
            new TaskCompletionSource<RecentSoftwareImportSnapshot>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingRecentSoftwareImportService(
            DelayedRead(started, completion));
        (ActivityPageViewModel viewModel, ShellViewModel shell) =
            CreateViewModelWithShell(service);

        Task refresh =
            viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        shell.SelectedPageKey = "inbox";
        viewModel.SuspendForNavigation();
        completion.SetResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Late package")
            ],
            HasMore: false));
        await refresh.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.SoftwareImportRows);
        Assert.False(viewModel.HasSoftwareImportsSnapshot);
        Assert.False(viewModel.CanRefreshSoftwareImports);
        Assert.False(viewModel.IsSoftwareImportsBusy);
    }

    [Fact]
    public async Task Closing_drains_inflight_import_read_without_publishing_it()
    {
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var completion =
            new TaskCompletionSource<RecentSoftwareImportSnapshot>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingRecentSoftwareImportService(
            DelayedRead(started, completion));
        ActivityPageViewModel viewModel = CreateViewModel(service);
        Task refresh =
            viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<ActivityPageCloseObservation> close =
            viewModel.CloseForShutdownAsync(
                TestContext.Current.CancellationToken);
        completion.SetResult(new RecentSoftwareImportSnapshot([], false));
        await refresh.WaitAsync(TestContext.Current.CancellationToken);
        ActivityPageCloseObservation observation =
            await close.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(observation.Confirmed);
        Assert.Empty(viewModel.SoftwareImportRows);
        Assert.False(viewModel.HasSoftwareImportsSnapshot);
        Assert.False(viewModel.CanRefreshSoftwareImports);
    }

    [Fact]
    public void Missing_read_service_is_explicitly_unavailable()
    {
        ActivityPageViewModel viewModel = CreateViewModel(null);

        Assert.True(viewModel.IsSoftwareImportsUnavailable);
        Assert.False(viewModel.CanRefreshSoftwareImports);
        Assert.Contains(
            "unavailable on this host",
            viewModel.SoftwareImportsStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Navigation_id_is_hidden_without_a_software_import_adapter()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false)));
        ActivityPageViewModel viewModel = CreateViewModel(service);

        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);

        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);
        Assert.False(row.CanOpenInLibrary);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            row.OpenLibraryVisibility);
    }

    [Fact]
    public async Task Committed_import_action_forwards_only_the_exact_operation_and_asset()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false)));
        var navigation = new RecordingSoftwareImportNavigationAdapter(
            _ => Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened)));
        ActivityPageViewModel viewModel = CreateViewModel(
            service,
            navigation);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);

        Assert.True(row.CanOpenInLibrary);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            row.OpenLibraryVisibility);
        Assert.Contains(
            "Open this software package",
            row.OpenLibraryLabel,
            StringComparison.Ordinal);

        await viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Equal(operationId, navigation.LastOperationId);
        Assert.Equal(assetId, navigation.LastAssetId);
        Assert.Same(row, Assert.Single(viewModel.SoftwareImportRows));
    }

    [Fact]
    public async Task Failed_revalidation_preserves_row_facts_and_reports_target_unavailable()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false)));
        var navigation = new RecordingSoftwareImportNavigationAdapter(
            _ => Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing)));
        ActivityPageViewModel viewModel = CreateViewModel(
            service,
            navigation);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);
        string originalStatus = row.StatusText;
        string originalName = row.NameText;

        await viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Same(row, Assert.Single(viewModel.SoftwareImportRows));
        Assert.Equal(originalStatus, row.StatusText);
        Assert.Equal(originalName, row.NameText);
        Assert.Contains(
            "no longer available",
            viewModel.SoftwareImportsStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaving_activity_discards_a_late_import_navigation_result()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false)));
        var navigation = new DeferredSoftwareImportNavigationAdapter();
        (ActivityPageViewModel viewModel, ShellViewModel shell) =
            CreateViewModelWithShell(service, navigation);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);

        Task opening = viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        shell.SelectedPageKey = "inbox";
        viewModel.SuspendForNavigation();
        navigation.Release.TrySetResult(
            new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing));
        await opening.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.SoftwareImportRows);
        Assert.False(viewModel.HasSoftwareImportsSnapshot);
        Assert.DoesNotContain(
            "no longer available",
            viewModel.SoftwareImportsStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_drains_inflight_import_navigation_without_publishing_it()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false)));
        var navigation = new DeferredSoftwareImportNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            service,
            navigation);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);
        Task opening = viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<ActivityPageCloseObservation> close =
            viewModel.CloseForShutdownAsync(
                TestContext.Current.CancellationToken);
        navigation.Release.TrySetResult(
            new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing));
        await opening.WaitAsync(
            TestContext.Current.CancellationToken);
        ActivityPageCloseObservation observation =
            await close.WaitAsync(
                TestContext.Current.CancellationToken);

        Assert.True(observation.Confirmed);
        Assert.Same(row, Assert.Single(viewModel.SoftwareImportRows));
        Assert.True(viewModel.HasSoftwareImportsSnapshot);
        Assert.Contains(
            "closing",
            viewModel.SoftwareImportsStatusMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Double_click_does_not_start_a_second_import_navigation()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false)));
        var navigation = new DeferredSoftwareImportNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            service,
            navigation);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);

        Task first = viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task second = viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);
        await second.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, navigation.CallCount);
        navigation.Release.TrySetResult(
            new SearchNavigationResult(
                SearchNavigationOutcome.Opened));
        await first.WaitAsync(
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Refreshing_import_rows_cancels_the_inflight_navigation_before_replacement()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        RecentSoftwareImportSnapshot initial = new(
            [
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Imported package",
                    navigableAssetId: assetId)
            ],
            HasMore: false);
        var service = new RecordingRecentSoftwareImportService(
            Task.FromResult(initial),
            Task.FromResult(new RecentSoftwareImportSnapshot([], false)));
        var navigation = new CancellationObservingSoftwareImportNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            service,
            navigation);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportRows);

        Task opening = viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        await opening.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, navigation.CallCount);
        Assert.True(navigation.CancellationObserved.Task
            .IsCompletedSuccessfully);
        Assert.Empty(viewModel.SoftwareImportRows);
        Assert.Equal(2, service.CallCount);
    }

    [Fact]
    public async Task Exact_lookup_distinguishes_invalid_not_found_and_found_without_replacing_recent_rows()
    {
        Guid recentOperationId = Guid.NewGuid();
        Guid foundOperationId = Guid.NewGuid();
        Guid missingOperationId = Guid.NewGuid();
        RecentSoftwareImportRow found = Row(
            foundOperationId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            name: "Historical package");
        var service = new RecordingRecentSoftwareImportService(
            (operationId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<RecentSoftwareImportRow?>(
                    operationId == foundOperationId ? found : null);
            },
            Task.FromResult(new RecentSoftwareImportSnapshot(
                [
                    Row(
                        recentOperationId,
                        Guid.NewGuid(),
                        SoftwareImportState.Prepared,
                        SoftwareImportCommitKnowledge.NotAttempted,
                        RecentSoftwareImportResultState.NonTerminal)
                ],
                HasMore: false)));
        ActivityPageViewModel viewModel = CreateViewModel(service);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel recent =
            Assert.Single(viewModel.SoftwareImportRows);

        viewModel.SoftwareImportLookupIdText = "not-a-uuid";
        await viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);

        Assert.Equal(0, service.LookupCallCount);
        Assert.Empty(viewModel.SoftwareImportLookupRows);
        Assert.Contains(
            "valid nonempty import-operation UUID",
            viewModel.SoftwareImportLookupStatusMessage,
            StringComparison.Ordinal);
        Assert.Same(recent, Assert.Single(viewModel.SoftwareImportRows));

        viewModel.SoftwareImportLookupIdText =
            missingOperationId.ToString("D");
        await viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);

        Assert.Equal(1, service.LookupCallCount);
        Assert.Equal(
            missingOperationId,
            service.LastLookupOperationId);
        Assert.Empty(viewModel.SoftwareImportLookupRows);
        Assert.Contains(
            "No software import operation",
            viewModel.SoftwareImportLookupStatusMessage,
            StringComparison.Ordinal);
        Assert.Same(recent, Assert.Single(viewModel.SoftwareImportRows));

        viewModel.SoftwareImportLookupIdText =
            foundOperationId.ToString("D").ToUpperInvariant();
        await viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);

        Assert.Equal(2, service.LookupCallCount);
        Assert.Equal(
            foundOperationId,
            service.LastLookupOperationId);
        RecentSoftwareImportRowViewModel lookup =
            Assert.Single(viewModel.SoftwareImportLookupRows);
        Assert.Equal(foundOperationId, lookup.Source.ImportOperationId);
        Assert.True(viewModel.HasSoftwareImportLookupResult);
        Assert.Contains(
            "exact software import operation was found",
            viewModel.SoftwareImportLookupStatusMessage,
            StringComparison.Ordinal);
        Assert.Same(recent, Assert.Single(viewModel.SoftwareImportRows));
    }

    [Fact]
    public async Task Lookup_failure_and_input_change_do_not_report_a_result()
    {
        Guid operationId = Guid.NewGuid();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var completion =
            new TaskCompletionSource<RecentSoftwareImportRow?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingRecentSoftwareImportService(
            async (_, cancellationToken) =>
            {
                started.TrySetResult();
                return await completion.Task.WaitAsync(cancellationToken);
            });
        ActivityPageViewModel viewModel = CreateViewModel(service);
        viewModel.SoftwareImportLookupIdText = operationId.ToString("D");

        Task lookup =
            viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.SoftwareImportLookupIdText = Guid.NewGuid().ToString("D");
        completion.SetResult(Row(
            operationId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            name: "Stale result"));
        await lookup.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.SoftwareImportLookupRows);
        Assert.False(viewModel.HasSoftwareImportLookupResult);
        Assert.Contains(
            "Enter one software import operation ID",
            viewModel.SoftwareImportLookupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(viewModel.IsSoftwareImportsBusy);
    }

    [Theory]
    [InlineData("changed-failure")]
    [InlineData("restored-success")]
    [InlineData("restored-empty")]
    [InlineData("cancelled")]
    public async Task Exact_lookup_ignores_stale_results_and_allows_a_new_explicit_lookup(string change)
    {
        var token = TestContext.Current.CancellationToken;
        Guid operationId = Guid.NewGuid();
        var pending = new TaskCompletionSource<RecentSoftwareImportRow?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken requestToken = default;
        var expected = Row(operationId, Guid.NewGuid(),
            SoftwareImportState.Committed, SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed, name: "Expected package");
        int calls = 0;
        var service = new RecordingRecentSoftwareImportService((_, ct) =>
        {
            if (++calls > 1)
                return Task.FromResult<RecentSoftwareImportRow?>(expected);
            requestToken = ct;
            return pending.Task;
        });
        var vm = CreateViewModel(service);
        string original = operationId.ToString("D");
        vm.SoftwareImportLookupIdText = original;
        string prompt = vm.SoftwareImportLookupStatusMessage;
        Task lookup = vm.LookupSoftwareImportCommand.ExecuteAsync(null);
        Assert.True(vm.IsSoftwareImportsBusy);
        if (change == "cancelled")
            vm.LookupSoftwareImportCommand.Cancel();
        else
        {
            vm.SoftwareImportLookupIdText = Guid.NewGuid().ToString("D");
            if (change != "changed-failure")
                vm.SoftwareImportLookupIdText = original;
        }

        if (change == "changed-failure")
            pending.SetException(new IOException("late read failure"));
        else
            pending.SetResult(change == "restored-empty" ? null : expected);
        await lookup.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.False(vm.IsSoftwareImportsBusy);
        Assert.Empty(vm.SoftwareImportLookupRows);
        Assert.Equal(prompt, vm.SoftwareImportLookupStatusMessage);
        Assert.True(requestToken.IsCancellationRequested);
        Assert.Equal(1, service.LookupCallCount);
        vm.SoftwareImportLookupIdText = original;
        Assert.True(vm.LookupSoftwareImportCommand.CanExecute(null));
        await vm.LookupSoftwareImportCommand.ExecuteAsync(null);
        Assert.Equal(operationId, Assert.Single(vm.SoftwareImportLookupRows).Source.ImportOperationId);
        Assert.Equal(2, service.LookupCallCount);
    }

    [Fact]
    public async Task Exact_lookup_rejects_an_unrelated_operation_instead_of_publishing_a_navigation_target()
    {
        var assetId = Guid.NewGuid();
        RecentSoftwareImportRow other = Row(Guid.NewGuid(), assetId,
            SoftwareImportState.Committed, SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed, name: "Different operation",
            navigableAssetId: assetId);
        var service = new RecordingRecentSoftwareImportService((_, _) =>
            Task.FromResult<RecentSoftwareImportRow?>(other));
        var navigation = new RecordingSoftwareImportNavigationAdapter(
            _ => Task.FromResult(new SearchNavigationResult(SearchNavigationOutcome.Opened)));
        var vm = CreateViewModel(service, navigation);
        vm.SoftwareImportLookupIdText = Guid.NewGuid().ToString("D");
        await vm.LookupSoftwareImportCommand.ExecuteAsync(null);
        Assert.Empty(vm.SoftwareImportLookupRows);
        Assert.False(vm.HasSoftwareImportLookupResult);
        Assert.Contains("not treated as an import failure",
            vm.SoftwareImportLookupStatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Editing_the_exact_lookup_does_not_cancel_refresh_of_the_recent_imports()
    {
        var token = TestContext.Current.CancellationToken;
        var pending = new TaskCompletionSource<RecentSoftwareImportSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingRecentSoftwareImportService(pending.Task);
        var vm = CreateViewModel(service);
        Task refresh = vm.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        Assert.True(vm.IsSoftwareImportsBusy);
        vm.SoftwareImportLookupIdText = Guid.NewGuid().ToString("D");
        var row = Row(Guid.NewGuid(), Guid.NewGuid(),
            SoftwareImportState.Prepared, SoftwareImportCommitKnowledge.NotAttempted,
            RecentSoftwareImportResultState.NonTerminal);
        pending.SetResult(new RecentSoftwareImportSnapshot([row], HasMore: false));
        await refresh.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(row.ImportOperationId, Assert.Single(vm.SoftwareImportRows).Source.ImportOperationId);
        Assert.Empty(vm.SoftwareImportLookupRows);
        Assert.False(vm.IsSoftwareImportsBusy);
    }

    [Fact]
    public async Task Lookup_service_failure_is_distinct_from_not_found()
    {
        var service = new RecordingRecentSoftwareImportService(
            (_, _) => Task.FromException<RecentSoftwareImportRow?>(
                new IOException("read failed")));
        ActivityPageViewModel viewModel = CreateViewModel(service);
        viewModel.SoftwareImportLookupIdText = Guid.NewGuid().ToString("D");

        await viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.SoftwareImportLookupRows);
        Assert.Contains(
            "not treated as an import failure",
            viewModel.SoftwareImportLookupStatusMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "No software import operation",
            viewModel.SoftwareImportLookupStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lookup_result_can_open_only_its_exact_library_asset()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var service = new RecordingRecentSoftwareImportService(
            (_, _) => Task.FromResult<RecentSoftwareImportRow?>(
                Row(
                    operationId,
                    assetId,
                    SoftwareImportState.Committed,
                    SoftwareImportCommitKnowledge.Confirmed,
                    RecentSoftwareImportResultState.CommittedConfirmed,
                    name: "Lookup package",
                    navigableAssetId: assetId)));
        var navigation = new RecordingSoftwareImportNavigationAdapter(
            _ => Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened)));
        ActivityPageViewModel viewModel = CreateViewModel(
            service,
            navigation);
        viewModel.SoftwareImportLookupIdText = operationId.ToString("D");
        await viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel row =
            Assert.Single(viewModel.SoftwareImportLookupRows);

        Assert.True(row.CanOpenInLibrary);
        await viewModel.OpenSoftwareImportInLibraryAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Equal(operationId, navigation.LastOperationId);
        Assert.Equal(assetId, navigation.LastAssetId);
    }

    [Fact]
    public async Task Leaving_activity_discards_a_late_exact_lookup()
    {
        Guid operationId = Guid.NewGuid();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var completion =
            new TaskCompletionSource<RecentSoftwareImportRow?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingRecentSoftwareImportService(
            async (_, cancellationToken) =>
            {
                started.TrySetResult();
                return await completion.Task.WaitAsync(cancellationToken);
            });
        (ActivityPageViewModel viewModel, ShellViewModel shell) =
            CreateViewModelWithShell(service);
        viewModel.SoftwareImportLookupIdText = operationId.ToString("D");
        Task lookup =
            viewModel.LookupSoftwareImportCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        shell.SelectedPageKey = "inbox";
        viewModel.SuspendForNavigation();
        completion.SetResult(Row(
            operationId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            name: "Late lookup"));
        await lookup.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.SoftwareImportLookupRows);
        Assert.False(viewModel.HasSoftwareImportLookupResult);
        Assert.False(viewModel.CanLookupSoftwareImport);
    }

    [Fact]
    public void Xaml_and_bilingual_resources_define_the_import_result_surface()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null
            && !Directory.Exists(Path.Combine(current.FullName, ".git")))
        {
            current = current.Parent;
        }
        string root = current?.FullName
            ?? throw new InvalidOperationException(
                "Repository root was not found.");
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Pages",
            "ActivityPage.xaml"));
        Assert.Contains(
            "Text=\"{x:Bind SourceCleanupText}\"",
            xaml,
            StringComparison.Ordinal);
        foreach (string automationId in new[]
        {
            "ActivitySoftwareImportsSection",
            "ActivitySoftwareImportsHeading",
            "ActivitySoftwareImportsRefreshButton",
            "ActivitySoftwareImportsLoadMoreButton",
            "ActivitySoftwareImportsStatus",
            "ActivitySoftwareImportsCoverage",
            "ActivitySoftwareImportsRows",
            "ActivitySoftwareImportOpenLibraryButton",
            "ActivitySoftwareImportLookupInput",
            "ActivitySoftwareImportLookupButton",
            "ActivitySoftwareImportLookupStatus",
            "ActivitySoftwareImportLookupResult",
            "ActivitySoftwareImportLookupOpenLibraryButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{automationId}\"",
                xaml,
                StringComparison.Ordinal);
        }

        string[] keys =
        [
            UiTextKey.ActivitySoftwareImportsHeading,
            UiTextKey.ActivitySoftwareImportsDescription,
            UiTextKey.ActivitySoftwareImportsRefresh,
            UiTextKey.ActivitySoftwareImportsLoadMore,
            UiTextKey.ActivitySoftwareImportsPrompt,
            UiTextKey.ActivitySoftwareImportsLoading,
            UiTextKey.ActivitySoftwareImportsLoadingOlder,
            UiTextKey.ActivitySoftwareImportsLoadedFormat,
            UiTextKey.ActivitySoftwareImportsFailed,
            UiTextKey.ActivitySoftwareImportsLoadOlderFailed,
            UiTextKey.ActivitySoftwareImportsUnavailable,
            UiTextKey.ActivitySoftwareImportsUnavailableBeforeReady,
            UiTextKey.ActivitySoftwareImportsUnavailableDuringClosing,
            UiTextKey.ActivitySoftwareImportsRowsEmpty,
            UiTextKey.ActivitySoftwareImportsCoverageMore,
            UiTextKey.ActivitySoftwareImportsCoverageEnd,
            UiTextKey.ActivitySoftwareImportsOperationFormat,
            UiTextKey.ActivitySoftwareImportsOperationUnknownFormat,
            UiTextKey.ActivitySoftwareImportsCreatedFormat,
            UiTextKey.ActivitySoftwareImportsCommittedFormat,
            UiTextKey.ActivitySoftwareImportsTimeUnknown,
            UiTextKey.ActivitySoftwareImportsNameFormat,
            UiTextKey.ActivitySoftwareImportsNameUnknown,
            UiTextKey.ActivitySoftwareImportsStateCommittedConfirmed,
            UiTextKey.ActivitySoftwareImportsStateNonTerminal,
            UiTextKey.ActivitySoftwareImportsStateBlocked,
            UiTextKey.ActivitySoftwareImportsStateUnconfirmed,
            UiTextKey.ActivitySoftwareImportsCleanupKept,
            UiTextKey.ActivitySoftwareImportsCleanupDeclined,
            UiTextKey.ActivitySoftwareImportsCleanupCompleted,
            UiTextKey.ActivitySoftwareImportsCleanupFailed,
            UiTextKey.ActivitySoftwareImportsCleanupUnknown,
            UiTextKey.ActivitySoftwareImportsCleanupZipNotApplicable,
            UiTextKey.ActivitySoftwareImportsIssueFormat,
            UiTextKey.ActivitySoftwareImportsRowAccessibleNameFormat,
            UiTextKey.ActivitySoftwareImportsOpenLibrary,
            UiTextKey
                .ActivitySoftwareImportsOpenLibraryAccessibleNameFormat,
            UiTextKey.ActivitySoftwareImportsNavigationUnavailable,
            UiTextKey.ActivitySoftwareImportsNavigationShuttingDown,
            UiTextKey.ActivitySoftwareImportsNavigationFailed,
            UiTextKey.ActivitySoftwareImportsNavigationMetadataFailed,
            UiTextKey.ActivitySoftwareImportLookupLabel,
            UiTextKey.ActivitySoftwareImportLookupPlaceholder,
            UiTextKey.ActivitySoftwareImportLookupAction,
            UiTextKey.ActivitySoftwareImportLookupPrompt,
            UiTextKey.ActivitySoftwareImportLookupLoading,
            UiTextKey.ActivitySoftwareImportLookupInvalid,
            UiTextKey.ActivitySoftwareImportLookupNotFound,
            UiTextKey.ActivitySoftwareImportLookupFound,
            UiTextKey.ActivitySoftwareImportLookupFailed,
            UiTextKey.ActivitySoftwareImportLookupUnavailableBeforeReady,
            UiTextKey.ActivitySoftwareImportLookupUnavailableDuringClosing
        ];
        Dictionary<string, string> chinese = LoadResources(
            root,
            "zh-Hans");
        Dictionary<string, string> english = LoadResources(
            root,
            "en-US");
        foreach (string key in keys)
        {
            Assert.True(chinese.TryGetValue(key, out string? zh));
            Assert.True(english.TryGetValue(key, out string? en));
            Assert.False(string.IsNullOrWhiteSpace(zh));
            Assert.False(string.IsNullOrWhiteSpace(en));
            Assert.Equal(
                PlaceholderIndexes(zh!),
                PlaceholderIndexes(en!));
        }
    }

    private static RecentSoftwareImportRow Row(
        Guid operationId,
        Guid packageId,
        SoftwareImportState state,
        SoftwareImportCommitKnowledge knowledge,
        RecentSoftwareImportResultState resultState,
        string? name = null,
        string? errorCode = null,
        Guid? navigableAssetId = null,
        SoftwareSourceCleanupState? sourceCleanupState =
            SoftwareSourceCleanupState.Kept,
        SoftwarePackageSourceKind? sourceKind =
            SoftwarePackageSourceKind.Directory) =>
        new(
            operationId.ToString("D"),
            operationId,
            packageId,
            DateTimeOffset.Parse("2026-11-25T12:00:00Z"),
            state == SoftwareImportState.Committed
                ? DateTimeOffset.Parse("2026-11-25T12:01:00Z")
                : null,
            state,
            knowledge,
            resultState,
            errorCode,
            [],
            name,
            navigableAssetId)
        {
            SourceCleanupState = sourceCleanupState,
            SourceKind = sourceKind
        };

    private static ActivityPageViewModel CreateViewModel(
        IRecentSoftwareImportService? service,
        ISoftwareImportNavigationAdapter? softwareImportNavigation = null) =>
        CreateViewModelWithShell(
            service,
            softwareImportNavigation).ViewModel;

    private static (ActivityPageViewModel ViewModel, ShellViewModel Shell)
        CreateViewModelWithShell(
            IRecentSoftwareImportService? service,
            ISoftwareImportNavigationAdapter? softwareImportNavigation = null)
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        var shell = new ShellViewModel(startup)
        {
            SelectedPageKey = "activity"
        };
        var viewModel = new ActivityPageViewModel(
            new EmptyActivityService(),
            new EmptyNavigationAdapter(),
            UiStringTestData.FromResources("en-US"),
            shell,
            softwareImports: service,
            softwareImportNavigation: softwareImportNavigation);
        viewModel.ResumeForNavigation();
        return (viewModel, shell);
    }

    private static Task<RecentSoftwareImportSnapshot> DelayedRead(
        TaskCompletionSource started,
        TaskCompletionSource<RecentSoftwareImportSnapshot> completion)
    {
        started.TrySetResult();
        return completion.Task;
    }

    private static Task<RecentSoftwareImportPage> OldPage(
        TaskCompletionSource started,
        TaskCompletionSource<RecentSoftwareImportPage> completion)
    {
        started.TrySetResult();
        return completion.Task;
    }

    private static Dictionary<string, string> LoadResources(
        string root,
        string language) =>
        XDocument.Load(Path.Combine(
                root,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop",
                "Strings",
                language,
                "Resources.resw"))
            .Root!
            .Elements("data")
            .Where(item => item.Attribute("name") is not null)
            .ToDictionary(
                item => item.Attribute("name")!.Value,
                item => item.Element("value")?.Value ?? string.Empty,
                StringComparer.Ordinal);

    private static string PlaceholderIndexes(string value) =>
        string.Join(
            ",",
            System.Text.RegularExpressions.Regex
                .Matches(value, @"\{\d+\}")
                .Select(match => match.Value)
                .Order(StringComparer.Ordinal));

    private sealed class RecordingRecentSoftwareImportService
        : IRecentSoftwareImportService,
          IRecentSoftwareImportLookupService
    {
        private readonly Task<RecentSoftwareImportSnapshot>[] _reads;
        private readonly Func<
            Guid,
            CancellationToken,
            Task<RecentSoftwareImportRow?>> _lookup;
        private int _calls;
        private int _lookupCalls;

        public RecordingRecentSoftwareImportService(
            params Task<RecentSoftwareImportSnapshot>[] reads)
            : this(
                (_, _) => Task.FromResult<RecentSoftwareImportRow?>(null),
                reads)
        {
        }

        public RecordingRecentSoftwareImportService(
            Func<Guid, CancellationToken, Task<RecentSoftwareImportRow?>>
                lookup,
            params Task<RecentSoftwareImportSnapshot>[] reads)
        {
            _lookup = lookup;
            _reads = reads;
        }

        public int CallCount => Volatile.Read(ref _calls);

        public int LookupCallCount =>
            Volatile.Read(ref _lookupCalls);

        public Guid? LastLookupOperationId { get; private set; }

        public Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = Interlocked.Increment(ref _calls) - 1;
            if ((uint)index >= (uint)_reads.Length)
                throw new InvalidOperationException(
                    "Unexpected software import read.");
            return _reads[index];
        }

        public Task<RecentSoftwareImportRow?> ReadByOperationIdAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastLookupOperationId = importOperationId;
            _ = Interlocked.Increment(ref _lookupCalls);
            return _lookup(importOperationId, cancellationToken);
        }

        public Task<bool> ValidateLibraryNavigationAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(false);
        }
    }

    private sealed class RecordingPagedRecentSoftwareImportService
        : IRecentSoftwareImportService,
          IRecentSoftwareImportPageService
    {
        private readonly Task<RecentSoftwareImportPage>[] _pages;
        private readonly List<RecentSoftwareImportPageCursor?> _cursors = [];
        private int _calls;

        public RecordingPagedRecentSoftwareImportService(
            params Task<RecentSoftwareImportPage>[] pages)
        {
            _pages = pages;
        }

        public IReadOnlyList<RecentSoftwareImportPageCursor?> RequestedCursors
        {
            get
            {
                lock (_cursors)
                    return _cursors.ToArray();
            }
        }

        public Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                "The paged surface should be used.");
        }

        public Task<RecentSoftwareImportPage> ReadPageAsync(
            RecentSoftwareImportPageCursor? after,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = Interlocked.Increment(ref _calls) - 1;
            lock (_cursors)
                _cursors.Add(after);
            if ((uint)index >= (uint)_pages.Length)
                throw new InvalidOperationException(
                    "Unexpected software import page read.");
            return _pages[index];
        }

        public Task<bool> ValidateLibraryNavigationAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(false);
        }
    }

    private sealed class RecordingSoftwareImportNavigationAdapter(
        Func<CancellationToken, Task<SearchNavigationResult>> open)
        : ISoftwareImportNavigationAdapter
    {
        public Guid? LastOperationId { get; private set; }
        public Guid? LastAssetId { get; private set; }

        public Task<SearchNavigationResult> OpenSoftwareImportAssetAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            LastOperationId = importOperationId;
            LastAssetId = assetId;
            return open(cancellationToken);
        }
    }

    private sealed class DeferredSoftwareImportNavigationAdapter
        : ISoftwareImportNavigationAdapter
    {
        private int _callCount;

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SearchNavigationResult> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount => Volatile.Read(ref _callCount);

        public async Task<SearchNavigationResult>
            OpenSoftwareImportAssetAsync(
                Guid importOperationId,
                Guid assetId,
                CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            _ = cancellationToken;
            _ = Interlocked.Increment(ref _callCount);
            Started.TrySetResult();
            return await Release.Task;
        }
    }

    private sealed class CancellationObservingSoftwareImportNavigationAdapter
        : ISoftwareImportNavigationAdapter
    {
        private int _callCount;

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount => Volatile.Read(ref _callCount);

        public async Task<SearchNavigationResult>
            OpenSoftwareImportAssetAsync(
                Guid importOperationId,
                Guid assetId,
                CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            _ = Interlocked.Increment(ref _callCount);
            Started.TrySetResult();
            try
            {
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
                return new SearchNavigationResult(
                    SearchNavigationOutcome.TargetMissing);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                throw;
            }
        }
    }

    private sealed class EmptyActivityService : ICurrentActivityService
    {
        public Task<CurrentActivitySnapshot> RefreshAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new CurrentActivitySnapshot(
                CurrentActivityStatus.Succeeded,
                [],
                null,
                CurrentActivityReadStatus.Succeeded,
                CurrentActivityReadStatus.Failed,
                false,
                []));
        }
    }

    private sealed class EmptyNavigationAdapter : ISearchNavigationAdapter
    {
        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken) =>
            Opened(cancellationToken);

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken) =>
            Opened(cancellationToken);

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            Opened(cancellationToken);

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken) =>
            Opened(cancellationToken);

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            Opened(cancellationToken);

        private static Task<SearchNavigationResult> Opened(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened));
        }
    }
}
