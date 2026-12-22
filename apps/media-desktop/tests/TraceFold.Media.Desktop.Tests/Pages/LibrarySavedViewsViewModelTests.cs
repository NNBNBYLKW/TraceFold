using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibrarySavedViewsViewModelTests
{
    [Fact]
    public void Missing_service_is_explicitly_unavailable()
    {
        var viewModel = CreateViewModel(
            service: null,
            writeGate: null,
            events: []);

        Assert.False(viewModel.IsAvailable);
        Assert.False(viewModel.RefreshCommand.CanExecute(null));
        Assert.Contains(
            "未启用",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Name_filter_matches_trimmed_saved_names_case_insensitively_and_literally()
    {
        var events = new List<string>();
        SavedLibraryView mixedCase = Row("  Éclair Ready  ");
        SavedLibraryView percent = Row("100% Ready");
        SavedLibraryView underscore = Row("under_score");
        SavedLibraryView backslash = Row("back\\slash");
        SavedLibraryView duplicateA = Row("alpha duplicate");
        SavedLibraryView duplicateB = Row("ALPHA duplicate");
        SavedLibraryView queryOnly = Row(
            "Definition hidden",
            LibraryQuery.Default with { SearchText = "needle" });
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(mixedCase),
                Summary(percent),
                Summary(underscore),
                Summary(backslash),
                Summary(duplicateA),
                Summary(duplicateB),
                Summary(queryOnly)
            ]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        events.Clear();
        viewModel.NameText = "needle draft";

        Assert.Equal(7, viewModel.VisibleCount);
        Assert.Equal("当前显示 7 · 共 7", viewModel.VisibleCountText);
        Assert.False(viewModel.ClearNameFilterCommand.CanExecute(null));

        viewModel.NameFilterText = "  éCLAIR ready  ";
        Assert.Equal(
            [mixedCase.Id],
            viewModel.Items.Select(item => item.Id));

        viewModel.NameFilterText = "%";
        Assert.Equal(
            [percent.Id],
            viewModel.Items.Select(item => item.Id));

        viewModel.NameFilterText = "_";
        Assert.Equal(
            [underscore.Id],
            viewModel.Items.Select(item => item.Id));

        viewModel.NameFilterText = "\\";
        Assert.Equal(
            [backslash.Id],
            viewModel.Items.Select(item => item.Id));

        viewModel.NameFilterText = "[";
        Assert.Empty(viewModel.Items);
        Assert.Equal(
            Visibility.Visible,
            viewModel.NameFilterEmptyVisibility);

        viewModel.NameFilterText = "alpha";
        Assert.Equal(
            [duplicateA.Id, duplicateB.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal("当前显示 2 · 共 7", viewModel.VisibleCountText);

        viewModel.NameFilterText = "needle";
        Assert.Empty(viewModel.Items);
        Assert.Equal("needle draft", viewModel.NameText);
        Assert.Equal(
            Visibility.Visible,
            viewModel.NameFilterEmptyVisibility);

        viewModel.NameFilterText = " \t ";
        Assert.Equal(
            [
                mixedCase.Id,
                percent.Id,
                underscore.Id,
                backslash.Id,
                duplicateA.Id,
                duplicateB.Id,
                queryOnly.Id
            ],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal(Visibility.Collapsed, viewModel.NameFilterEmptyVisibility);
        Assert.True(viewModel.ClearNameFilterCommand.CanExecute(null));
        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.Equal(string.Empty, viewModel.NameFilterText);
        Assert.Equal("needle draft", viewModel.NameText);
        Assert.False(viewModel.ClearNameFilterCommand.CanExecute(null));
        Assert.Empty(events);
        Assert.Equal(1, service.ListCalls);
        Assert.Equal(0, service.ResolveCalls);
        Assert.Equal(0, service.RemoveReferencesCalls);
        Assert.Equal(0, service.RenameCalls);
    }

    [Fact]
    public async Task Name_filter_intersects_only_inapplicable_and_separates_empty_causes()
    {
        var events = new List<string>();
        SavedLibraryView invalidA = Row("Archive Broken");
        SavedLibraryView readyB = Row("Archive Ready");
        SavedLibraryView invalidC = Row("Different Broken");
        SavedLibraryView readyD = Row("Archive Other");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    invalidA,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    []),
                Summary(readyB),
                new SavedViewSummary(
                    invalidC,
                    SavedViewDefinitionState.InvalidDefinition,
                    []),
                Summary(readyD)
            ]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        viewModel.NameFilterText = "archive";
        Assert.Equal(
            [invalidA.Id, readyB.Id, readyD.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal(4, viewModel.TotalCount);
        Assert.Equal(2, viewModel.InapplicableCount);
        Assert.Equal(3, viewModel.VisibleCount);
        Assert.Equal("当前显示 3 · 共 4", viewModel.VisibleCountText);
        Assert.Equal("不可应用 2 · 共 4", viewModel.InapplicableCountText);
        Assert.Equal(Visibility.Collapsed, viewModel.NameFilterEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.InapplicableEmptyVisibility);

        viewModel.SetOnlyInapplicable(true);
        Assert.Equal(
            [invalidA.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal(1, viewModel.VisibleCount);
        Assert.Equal(2, viewModel.InapplicableCount);
        Assert.Equal(4, viewModel.TotalCount);
        Assert.Equal("当前显示 1 · 共 4", viewModel.VisibleCountText);
        Assert.Equal("不可应用 2 · 共 4", viewModel.InapplicableCountText);

        viewModel.NameFilterText = "ready";
        Assert.Empty(viewModel.Items);
        Assert.Equal(Visibility.Collapsed, viewModel.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Visible, viewModel.NameFilterEmptyVisibility);
        Assert.Equal(2, viewModel.InapplicableCount);
        Assert.Equal(4, viewModel.TotalCount);

        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.True(viewModel.ShowOnlyInapplicable);
        Assert.Equal(string.Empty, viewModel.NameFilterText);
        Assert.Equal(
            [invalidA.Id, invalidC.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(Visibility.Collapsed, viewModel.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.NameFilterEmptyVisibility);

        service.Listed = [Summary(readyB), Summary(readyD)];
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.ShowOnlyInapplicable);
        Assert.Equal(0, viewModel.InapplicableCount);
        Assert.Equal(2, viewModel.TotalCount);
        Assert.Equal(Visibility.Visible, viewModel.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.NameFilterEmptyVisibility);

        viewModel.NameFilterText = "archive ready";
        Assert.Empty(viewModel.Items);
        Assert.Equal(Visibility.Visible, viewModel.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.NameFilterEmptyVisibility);
        Assert.Equal(2, service.ListCalls);
    }

    [Fact]
    public async Task Name_filter_hiding_a_row_cancels_inspection_and_restores_drafts_only_on_reselect()
    {
        var events = new List<string>();
        var inspectionStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var inspectionRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        SavedLibraryView ready = Row("Alpha Ready");
        SavedLibraryView missing = Row("Alpha Missing");
        Guid missingAuthor = Guid.NewGuid();
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(ready),
                new SavedViewSummary(
                    missing,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    [])
            ],
            InspectionStarted = inspectionStarted,
            InspectionRelease = inspectionRelease,
            ReferenceInspection = new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                missing,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Author,
                        missingAuthor)
                ])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibrarySavedViewItemViewModel oldMissing =
            Assert.Single(viewModel.Items, item => item.Id == missing.Id);
        viewModel.SelectedItem = oldMissing;
        await inspectionStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsReferenceInspectionLoading);
        long confirmationRevision =
            viewModel.ReferenceRepairRevision;
        SavedViewReference[] confirmedReferences =
        [
            new(SavedViewReferenceKind.Author, missingAuthor)
        ];
        viewModel.NameText = "draft alpha missing";

        viewModel.NameFilterText = "ready";

        Assert.Equal([ready.Id], viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.False(viewModel.IsReferenceInspectionLoading);
        Assert.Equal(string.Empty, viewModel.SelectedPreviewText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReferenceRepairVisibility);
        Assert.False(viewModel.RemoveInvalidReferencesCommand.CanExecute(null));
        Assert.False(viewModel.RenameSelectedCommand.CanExecute(null));
        Assert.False(viewModel.DeleteSelectedCommand.CanExecute(null));
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                missing.Id,
                missing.Version,
                confirmationRevision,
                confirmedReferences));

        inspectionRelease.TrySetResult();
        await viewModel.WaitForReferenceInspectionAsync();
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.False(viewModel.IsReferenceInspectionLoading);
        viewModel.SelectedItem = oldMissing;
        Assert.Null(viewModel.SelectedItem);
        events.Clear();
        await viewModel.RemoveInvalidReferencesCommand.ExecuteAsync(null);
        await viewModel.RemoveSelectedInvalidReferenceCommand.ExecuteAsync(null);
        await viewModel.RenameSelectedCommand.ExecuteAsync(null);
        await viewModel.DeleteSelectedCommand.ExecuteAsync(null);
        await viewModel.ApplySelectedCommand.ExecuteAsync(null);
        Assert.Empty(events);
        Assert.Equal(0, service.RemoveReferencesCalls);
        Assert.Equal(0, service.RenameCalls);
        Assert.Equal(0, service.ResolveCalls);

        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.Equal(
            [ready.Id, missing.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);

        LibrarySavedViewItemViewModel currentReady =
            Assert.Single(viewModel.Items, item => item.Id == ready.Id);
        viewModel.SelectedItem = currentReady;
        Assert.Equal("Alpha Ready", viewModel.NameText);
        viewModel.NameText = "draft ready";
        viewModel.NameFilterText = "missing";
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.Null(viewModel.SelectedItem);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == ready.Id);
        Assert.Equal("draft ready", viewModel.NameText);

        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == missing.Id);
        Assert.Equal("draft alpha missing", viewModel.NameText);
        await viewModel.WaitForReferenceInspectionAsync();
        Assert.Single(viewModel.SelectedInvalidReferences);
        long confirmedLiveRevision =
            viewModel.ReferenceRepairRevision;
        Assert.True(
            viewModel.IsReferenceRepairTargetCurrent(
                missing.Id,
                missing.Version,
                confirmedLiveRevision,
                confirmedReferences));

        viewModel.NameFilterText = "ready";
        Assert.Null(viewModel.SelectedItem);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.Null(viewModel.SelectedInvalidReference);
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                missing.Id,
                missing.Version,
                confirmedLiveRevision,
                confirmedReferences));
    }

    [Fact]
    public async Task Local_filter_is_locked_while_busy_and_reverts_visible_text_to_actual_state()
    {
        var events = new List<string>();
        var listStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var listRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        SavedLibraryView alpha = Row("Alpha Ready");
        SavedLibraryView beta = Row("Beta Ready");
        var service = new RecordingSavedViewService(events)
        {
            Listed = [Summary(alpha), Summary(beta)]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameFilterText = "alpha";
        service.ListStarted = listStarted;
        service.ListRelease = listRelease;
        events.Clear();

        Task refresh = viewModel.RefreshCommand.ExecuteAsync(null);
        await listStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CanEditNameFilter);
        Assert.False(viewModel.CanClearNameFilter);
        Assert.False(viewModel.ClearNameFilterCommand.CanExecute(null));
        Assert.False(viewModel.CanToggleOnlyInapplicable);
        viewModel.NameFilterText = "beta";
        viewModel.NameFilterText = " \t ";
        viewModel.SetOnlyInapplicable(true);
        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.Equal("alpha", viewModel.NameFilterText);
        Assert.False(viewModel.ShowOnlyInapplicable);
        Assert.Equal([alpha.Id], viewModel.Items.Select(item => item.Id));
        Assert.Equal(1, viewModel.VisibleCount);
        Assert.Equal("当前显示 1 · 共 2", viewModel.VisibleCountText);
        Assert.Equal(["gate", "list"], events);

        listRelease.TrySetResult();
        await refresh;
        await viewModel.WaitForActiveReadAsync();

        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.CanEditNameFilter);
        Assert.True(viewModel.CanClearNameFilter);
        Assert.Equal("alpha", viewModel.NameFilterText);
        Assert.Equal([alpha.Id], viewModel.Items.Select(item => item.Id));
        Assert.Equal(["gate", "list", "dispose"], events);
        Assert.Equal(2, service.ListCalls);
        Assert.Equal(0, service.ResolveCalls);
        Assert.Equal(0, service.RenameCalls);
    }

    [Fact]
    public async Task Successful_rename_recomputes_name_filter_without_reviving_stale_draft()
    {
        var events = new List<string>();
        SavedLibraryView ready = Row("Alpha Ready");
        SavedLibraryView other = Row("Alpha Other");
        SavedLibraryView gamma = Row("Gamma");
        SavedLibraryView renamed = new(
            ready.Id,
            "Beta Ready",
            ready.Version + 1,
            ready.DefinitionVersion,
            ready.DefinitionJson);
        var service = new RecordingSavedViewService(events)
        {
            Listed = [Summary(ready), Summary(other)],
            RenamedRow = renamed
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameFilterText = "alpha";
        LibrarySavedViewItemViewModel oldReady =
            Assert.Single(viewModel.Items, item => item.Id == ready.Id);
        viewModel.SelectedItem = oldReady;
        viewModel.NameText = "Beta Ready ";
        service.Listed =
        [
            Summary(renamed),
            Summary(other),
            Summary(gamma)
        ];

        await viewModel.RenameSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, service.RenameCalls);
        Assert.Equal(2, service.ListCalls);
        Assert.Contains(
            "已保存视图“Beta Ready”。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal("alpha", viewModel.NameFilterText);
        Assert.Equal([other.Id], viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        Assert.Equal(1, viewModel.VisibleCount);
        Assert.Equal(3, viewModel.TotalCount);
        Assert.Equal("当前显示 1 · 共 3", viewModel.VisibleCountText);

        viewModel.SelectedItem = oldReady;
        Assert.Null(viewModel.SelectedItem);
        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.Equal(
            [renamed.Id, other.Id, gamma.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == renamed.Id);
        Assert.Equal("Beta Ready", viewModel.NameText);
        Assert.NotEqual("Beta Ready ", viewModel.NameText);
    }

    [Fact]
    public async Task Failed_reload_after_rename_keeps_old_filtered_snapshot_until_refresh()
    {
        var events = new List<string>();
        SavedLibraryView ready = Row("Alpha Ready");
        SavedLibraryView other = Row("Alpha Other");
        SavedLibraryView renamed = new(
            ready.Id,
            "Beta Ready",
            ready.Version + 1,
            ready.DefinitionVersion,
            ready.DefinitionJson);
        var service = new RecordingSavedViewService(events)
        {
            Listed = [Summary(ready), Summary(other)],
            RenamedRow = renamed
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameFilterText = "alpha";
        LibrarySavedViewItemViewModel oldReady =
            Assert.Single(viewModel.Items, item => item.Id == ready.Id);
        viewModel.SelectedItem = oldReady;
        viewModel.NameText = "Beta Ready";
        service.Listed = [Summary(renamed), Summary(other)];
        service.ListFailure = new IOException("reload failed");

        await viewModel.RenameSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, service.RenameCalls);
        Assert.Equal(2, service.ListCalls);
        Assert.Contains(
            "已保存视图“Beta Ready”。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "已保存筛选列表未能重新加载",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal("alpha", viewModel.NameFilterText);
        Assert.Equal(
            [ready.Id, other.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Same(oldReady, viewModel.SelectedItem);
        Assert.Equal("Beta Ready", viewModel.NameText);
        Assert.Equal("Alpha Ready", oldReady.Name);
        Assert.Equal(2, viewModel.VisibleCount);
        Assert.False(viewModel.RenameSelectedCommand.CanExecute(null));
        await viewModel.RenameSelectedCommand.ExecuteAsync(null);
        Assert.Equal(1, service.RenameCalls);

        LibrarySavedViewItemViewModel oldOther =
            Assert.Single(viewModel.Items, item => item.Id == other.Id);
        viewModel.SelectedItem = oldOther;
        Assert.True(viewModel.RenameSelectedCommand.CanExecute(null));
        viewModel.SelectedItem = oldReady;
        viewModel.NameText = "Retry stale rename";
        Assert.False(viewModel.RenameSelectedCommand.CanExecute(null));
        await viewModel.RenameSelectedCommand.ExecuteAsync(null);
        Assert.Equal(1, service.RenameCalls);

        service.ListFailure = null;
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(3, service.ListCalls);
        Assert.Equal("已加载保存视图。", viewModel.StatusMessage);
        Assert.Equal("alpha", viewModel.NameFilterText);
        Assert.Equal([other.Id], viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        Assert.Equal(1, viewModel.VisibleCount);
        Assert.Equal(2, viewModel.TotalCount);
        viewModel.SelectedItem = oldReady;
        Assert.Null(viewModel.SelectedItem);

        viewModel.ClearNameFilterCommand.Execute(null);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == renamed.Id);
        Assert.Equal("Beta Ready", viewModel.NameText);
        Assert.True(viewModel.RenameSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task New_view_draft_is_independent_from_selected_rename_draft_across_hide_and_refresh()
    {
        var events = new List<string>();
        SavedLibraryView row31 = Row("Base 31");
        SavedLibraryView row56 = Row("Rock 56");
        var service = new RecordingSavedViewService(events)
        {
            Listed = [Summary(row31), Summary(row56)]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == row31.Id);
        viewModel.NameText = "RockDraft";

        viewModel.NameFilterText = "Rock";

        Assert.Equal([row56.Id], viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        viewModel.NameText = "NewView";
        viewModel.ClearNameFilterCommand.Execute(null);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewView", viewModel.NameText);
        LibrarySavedViewItemViewModel current31 =
            Assert.Single(viewModel.Items, item => item.Id == row31.Id);
        viewModel.SelectedItem = current31;
        Assert.Equal("RockDraft", viewModel.NameText);

        viewModel.NameFilterText = "Rock";

        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewView", viewModel.NameText);
        viewModel.ClearNameFilterCommand.Execute(null);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == row31.Id);
        Assert.Equal("RockDraft", viewModel.NameText);

        service.Listed = [Summary(row31), Summary(row56)];
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(row31.Id, viewModel.SelectedItem?.Id);
        Assert.Equal("RockDraft", viewModel.NameText);

        SavedLibraryView changedVersion = new(
            row31.Id,
            row31.Name,
            row31.Version + 1,
            row31.DefinitionVersion,
            row31.DefinitionJson);
        service.Listed = [Summary(changedVersion), Summary(row56)];
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Base 31", viewModel.NameText);

        viewModel.NameText = "SecondDraft";
        SavedLibraryView changedSavedName = new(
            changedVersion.Id,
            "Base 31 Renamed",
            changedVersion.Version,
            changedVersion.DefinitionVersion,
            changedVersion.DefinitionJson);
        service.Listed = [Summary(changedSavedName), Summary(row56)];
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Base 31 Renamed", viewModel.NameText);

        viewModel.NameFilterText = "Rock";
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewView", viewModel.NameText);
        viewModel.ClearNameFilterCommand.Execute(null);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == row56.Id);
        Assert.Equal("Rock 56", viewModel.NameText);
        viewModel.NameFilterText = "Base";
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewView", viewModel.NameText);
    }

    [Fact]
    public async Task Successful_new_view_save_consumes_only_the_exact_unsaved_new_draft()
    {
        var events = new List<string>();
        SavedLibraryView created = Row("NewView");
        SavedLibraryView row31 = Row("Base 31");
        SavedLibraryView row56 = Row("Rock 56");
        var service = new RecordingSavedViewService(events)
        {
            Listed = [],
            Created = new SavedViewCommandResult(
                SavedViewCommandStatus.Saved,
                created,
                [])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameText = "NewView";
        service.Listed = [Summary(created), Summary(row31), Summary(row56)];
        service.ListFailure = new IOException("reload failed");

        await viewModel.SaveCurrentCommand.ExecuteAsync(null);

        Assert.Contains("create", events);
        Assert.Contains(
            "已保存视图“NewView”。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "已保存筛选列表未能重新加载",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(string.Empty, viewModel.NameText);
        Assert.Null(viewModel.SelectedItem);

        service.ListFailure = null;
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        viewModel.NameFilterText = "Rock";
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == row56.Id);
        Assert.Equal("Rock 56", viewModel.NameText);
        viewModel.NameFilterText = "Base";
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
    }

    [Fact]
    public async Task Older_create_success_does_not_consume_newer_new_view_draft()
    {
        var events = new List<string>();
        var createStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var createRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        SavedLibraryView created = Row("NewView");
        SavedLibraryView row31 = Row("Base 31");
        SavedLibraryView row56 = Row("Rock 56");
        var service = new RecordingSavedViewService(events)
        {
            Listed = [],
            Created = new SavedViewCommandResult(
                SavedViewCommandStatus.Saved,
                created,
                []),
            CreateStarted = createStarted,
            CreateRelease = createRelease
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameText = "NewView";
        events.Clear();

        Task save = viewModel.SaveCurrentCommand.ExecuteAsync(null);
        await createStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.NameText = "NewerDraft";
        createRelease.TrySetResult();
        await save;
        await viewModel.WaitForActiveReadAsync();

        Assert.Equal(
            ["gate", "create", "dispose"],
            events);
        Assert.Equal(1, service.ListCalls);
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewerDraft", viewModel.NameText);

        service.Listed = [Summary(created), Summary(row31), Summary(row56)];
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewerDraft", viewModel.NameText);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == row31.Id);
        Assert.Equal("Base 31", viewModel.NameText);
        viewModel.NameFilterText = "Rock";
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("NewerDraft", viewModel.NameText);
    }

    [Fact]
    public async Task Reordered_refresh_preserves_name_filter_selection_and_same_id_draft()
    {
        var events = new List<string>();
        SavedLibraryView alphaA = Row("Alpha A");
        SavedLibraryView alphaB = Row("Alpha B");
        SavedLibraryView beta = Row("Beta");
        var service = new RecordingSavedViewService(events)
        {
            Listed = [Summary(alphaA), Summary(alphaB), Summary(beta)]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameFilterText = "alpha";
        LibrarySavedViewItemViewModel oldB =
            Assert.Single(viewModel.Items, item => item.Id == alphaB.Id);
        viewModel.SelectedItem = oldB;
        viewModel.NameText = "draft for alpha B";
        service.Listed = [Summary(beta), Summary(alphaA), Summary(alphaB)];

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("alpha", viewModel.NameFilterText);
        Assert.Equal(
            [alphaA.Id, alphaB.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal(alphaB.Id, viewModel.SelectedItem?.Id);
        Assert.Equal("draft for alpha B", viewModel.NameText);
        Assert.Equal(2, viewModel.VisibleCount);
        Assert.Equal(3, viewModel.TotalCount);
        LibrarySavedViewItemViewModel currentB =
            Assert.Single(viewModel.Items, item => item.Id == alphaB.Id);
        Assert.NotSame(oldB, currentB);
        viewModel.SelectedItem = oldB;
        Assert.Same(currentB, viewModel.SelectedItem);
        Assert.Equal("draft for alpha B", viewModel.NameText);
    }

    [Fact]
    public async Task Name_filter_on_large_snapshot_reuses_item_instances_without_service_io()
    {
        var events = new List<string>();
        SavedLibraryView[] rows = Enumerable.Range(0, 1500)
            .Select(index => Row(
                $"Saved {index:D4} {(index % 10 == 0 ? "Beta" : "Alpha")}"))
            .ToArray();
        var service = new RecordingSavedViewService(events)
        {
            Listed = rows.Select(Summary).ToArray()
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Dictionary<Guid, LibrarySavedViewItemViewModel> original =
            viewModel.Items.ToDictionary(item => item.Id);
        Guid[] originalOrder = viewModel.Items
            .Select(item => item.Id)
            .ToArray();
        events.Clear();

        viewModel.NameFilterText = "0001";
        Assert.Single(viewModel.Items);
        Assert.Same(
            original[viewModel.Items[0].Id],
            viewModel.Items[0]);

        viewModel.NameFilterText = "alpha";
        Assert.Equal(1350, viewModel.Items.Count);
        Assert.Equal(
            originalOrder.Where(id =>
                original[id].Name.Contains(
                    "Alpha",
                    StringComparison.OrdinalIgnoreCase)),
            viewModel.Items.Select(item => item.Id));
        Assert.All(
            viewModel.Items,
            item => Assert.Same(original[item.Id], item));

        viewModel.NameFilterText = "ALPHA";
        Assert.Equal(1350, viewModel.Items.Count);
        Assert.All(
            viewModel.Items,
            item => Assert.Same(original[item.Id], item));

        viewModel.NameFilterText = "beta";
        Assert.Equal(150, viewModel.Items.Count);
        Assert.All(
            viewModel.Items,
            item => Assert.Same(original[item.Id], item));

        viewModel.ClearNameFilterCommand.Execute(null);
        Assert.Equal(1500, viewModel.Items.Count);
        Assert.Equal(
            originalOrder,
            viewModel.Items.Select(item => item.Id));
        Assert.All(
            viewModel.Items,
            item => Assert.Same(original[item.Id], item));
        Assert.Empty(events);
        Assert.Equal(1, service.ListCalls);
        Assert.Equal(0, service.ResolveCalls);
        Assert.Equal(0, service.RenameCalls);
    }

    [Fact]
    public async Task Name_filter_empty_states_distinguish_unloaded_failed_and_truly_empty()
    {
        var unavailable = CreateViewModel(
            service: null,
            writeGate: null,
            events: []);
        Assert.False(unavailable.CanEditNameFilter);
        Assert.False(unavailable.CanClearNameFilter);
        Assert.Equal(Visibility.Collapsed, unavailable.CountsVisibility);
        Assert.Equal(Visibility.Collapsed, unavailable.EmptyVisibility);
        Assert.Equal(Visibility.Collapsed, unavailable.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, unavailable.NameFilterEmptyVisibility);
        unavailable.NameFilterText = "alpha";
        Assert.Equal(string.Empty, unavailable.NameFilterText);

        var failedEvents = new List<string>();
        var failedService = new RecordingSavedViewService(failedEvents)
        {
            ListFailure = new IOException("read failed")
        };
        var failed = CreateViewModel(
            failedService,
            new RecordingWriteGate(failedEvents),
            failedEvents);
        await failed.LoadAsync(TestContext.Current.CancellationToken);
        Assert.False(failed.CanEditNameFilter);
        Assert.Equal(Visibility.Collapsed, failed.CountsVisibility);
        Assert.Equal(Visibility.Collapsed, failed.EmptyVisibility);
        Assert.Equal(Visibility.Collapsed, failed.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, failed.NameFilterEmptyVisibility);
        failed.NameFilterText = "alpha";
        Assert.Equal(string.Empty, failed.NameFilterText);

        var emptyEvents = new List<string>();
        var emptyService = new RecordingSavedViewService(emptyEvents)
        {
            Listed = []
        };
        var empty = CreateViewModel(
            emptyService,
            new RecordingWriteGate(emptyEvents),
            emptyEvents);
        await empty.LoadAsync(TestContext.Current.CancellationToken);
        emptyEvents.Clear();
        Assert.True(empty.CanEditNameFilter);
        Assert.Equal(Visibility.Visible, empty.EmptyVisibility);
        Assert.Equal(Visibility.Visible, empty.CountsVisibility);
        Assert.Equal(Visibility.Collapsed, empty.InapplicableEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, empty.NameFilterEmptyVisibility);
        Assert.Equal(0, empty.VisibleCount);
        Assert.Equal("当前显示 0 · 共 0", empty.VisibleCountText);
        empty.NameFilterText = "no such name";
        Assert.Equal(Visibility.Visible, empty.EmptyVisibility);
        Assert.Equal(Visibility.Collapsed, empty.NameFilterEmptyVisibility);
        Assert.Equal("当前显示 0 · 共 0", empty.VisibleCountText);
        empty.ClearNameFilterCommand.Execute(null);
        Assert.Empty(emptyEvents);
        Assert.Equal(1, emptyService.ListCalls);
    }

    [Fact]
    public async Task Only_inapplicable_filters_loaded_snapshot_in_service_order()
    {
        var events = new List<string>();
        SavedLibraryView ready = Row(
            "Ready",
            LibraryQuery.Default with { SearchText = "ready" });
        SavedLibraryView missing = Row(
            "Missing",
            LibraryQuery.Default with { SearchText = "missing" });
        SavedLibraryView newer = Row(
            "Newer",
            LibraryQuery.Default with { SearchText = "newer" });
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(ready),
                new SavedViewSummary(
                    missing,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    []),
                new SavedViewSummary(
                    newer,
                    SavedViewDefinitionState.UnknownDefinitionVersion,
                    [])
            ]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);

        Assert.False(viewModel.CanToggleOnlyInapplicable);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(viewModel.CanToggleOnlyInapplicable);
        Assert.Equal(3, viewModel.TotalCount);
        Assert.Equal(2, viewModel.InapplicableCount);
        Assert.Equal(
            [ready.Id, missing.Id, newer.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Contains("不可应用 2", viewModel.InapplicableCountText);
        Assert.Contains("共 3", viewModel.InapplicableCountText);

        LibrarySavedViewItemViewModel selected = viewModel.Items[1];
        viewModel.SelectedItem = selected;
        viewModel.NameText = "unsaved draft";
        viewModel.SetOnlyInapplicable(true);

        Assert.True(viewModel.ShowOnlyInapplicable);
        Assert.Equal(
            [missing.Id, newer.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal("unsaved draft", viewModel.NameText);
        Assert.Equal(Visibility.Collapsed, viewModel.InapplicableEmptyVisibility);

        viewModel.SetOnlyInapplicable(false);
        Assert.False(viewModel.ShowOnlyInapplicable);
        Assert.Equal(
            [ready.Id, missing.Id, newer.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal("unsaved draft", viewModel.NameText);
    }

    [Fact]
    public async Task Only_inapplicable_hides_a_ready_selection_without_reselecting()
    {
        var events = new List<string>();
        SavedLibraryView ready = Row(
            "Ready",
            LibraryQuery.Default with { SearchText = "ready" });
        SavedLibraryView missing = Row(
            "Missing",
            LibraryQuery.Default with { SearchText = "missing" });
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(ready),
                new SavedViewSummary(
                    missing,
                    SavedViewDefinitionState.InvalidDefinition,
                    [])
            ]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = viewModel.Items[0];
        viewModel.NameText = "draft for ready";

        viewModel.SetOnlyInapplicable(true);

        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.Equal(Visibility.Collapsed, viewModel.InapplicableEmptyVisibility);
        Assert.False(viewModel.ApplySelectedCommand.CanExecute(null));
        Assert.False(viewModel.UpdateSelectedCommand.CanExecute(null));
        Assert.False(viewModel.RenameSelectedCommand.CanExecute(null));

        viewModel.SetOnlyInapplicable(false);
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.NameText);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal(Visibility.Collapsed, viewModel.InapplicableEmptyVisibility);

        viewModel.SelectedItem = Assert.Single(
            viewModel.Items,
            item => item.Id == ready.Id);
        Assert.Equal("draft for ready", viewModel.NameText);
    }

    [Fact]
    public async Task Reordered_refresh_keeps_the_draft_for_the_same_id_and_rejects_the_old_row()
    {
        var events = new List<string>();
        SavedLibraryView ready = Row(
            "Ready",
            LibraryQuery.Default with { SearchText = "ready" });
        SavedLibraryView missing = Row(
            "Missing",
            LibraryQuery.Default with { SearchText = "missing" });
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(ready),
                new SavedViewSummary(
                    missing,
                    SavedViewDefinitionState.InvalidDefinition,
                    [])
            ]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibrarySavedViewItemViewModel oldReady = viewModel.Items[0];
        viewModel.SelectedItem = oldReady;
        viewModel.NameText = "draft tied to ready";

        service.Listed =
        [
            new SavedViewSummary(
                missing,
                SavedViewDefinitionState.InvalidDefinition,
                []),
            Summary(ready)
        ];
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal([missing.Id, ready.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal(ready.Id, viewModel.SelectedItem?.Id);
        Assert.Equal("draft tied to ready", viewModel.NameText);

        LibrarySavedViewItemViewModel currentReady =
            Assert.Single(viewModel.Items, item => item.Id == ready.Id);
        viewModel.SelectedItem = oldReady;

        Assert.Same(currentReady, viewModel.SelectedItem);
        Assert.Equal("draft tied to ready", viewModel.NameText);
    }

    [Fact]
    public async Task Successful_batch_repair_refreshes_the_visible_inapplicable_scope()
    {
        var events = new List<string>();
        SavedLibraryView row = Row("Batch repair");
        Guid missingAuthor = Guid.NewGuid();
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    row,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    [])
            ],
            ReferenceInspection = new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                row,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Author,
                        missingAuthor)
                ])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        await viewModel.WaitForReferenceInspectionAsync();
        viewModel.SetOnlyInapplicable(true);
        Assert.True(viewModel.CanRemoveInvalidReferences);
        Assert.True(viewModel.RemoveInvalidReferencesCommand.CanExecute(null));

        service.Listed = [Summary(row)];
        await viewModel.RemoveInvalidReferencesCommand.ExecuteAsync(null);
        Assert.Contains("remove-references", events);

        Assert.True(
            viewModel.Items.Count == 0,
            $"items={viewModel.Items.Count}; total={viewModel.TotalCount}; "
            + $"status={viewModel.StatusMessage}; events={string.Join(",", events)}");
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(0, viewModel.InapplicableCount);
        Assert.Equal(1, viewModel.TotalCount);
        Assert.Equal(
            Visibility.Visible,
            viewModel.InapplicableEmptyVisibility);
        Assert.True(viewModel.CanToggleOnlyInapplicable);
    }

    [Fact]
    public async Task Committed_batch_repair_with_failed_reload_disables_the_old_repair_and_can_refresh()
    {
        var events = new List<string>();
        SavedLibraryView row = Row("Batch repair");
        SavedLibraryView other = Row("Other repairable");
        Guid missingAuthor = Guid.NewGuid();
        Guid missingTag = Guid.NewGuid();
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    row,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    []),
                new SavedViewSummary(
                    other,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    [])
            ],
            ReferenceInspection = new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                row,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Author,
                        missingAuthor)
                ])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibrarySavedViewItemViewModel oldItem =
            Assert.Single(
                viewModel.Items,
                item => item.Id == row.Id);
        viewModel.SelectedItem = oldItem;
        await viewModel.WaitForReferenceInspectionAsync();
        viewModel.SetOnlyInapplicable(true);
        long confirmationRevision =
            viewModel.ReferenceRepairRevision;
        SavedViewReference[] confirmedReferences =
        [
            new(SavedViewReferenceKind.Author, missingAuthor)
        ];
        Assert.True(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision,
                confirmedReferences));

        service.Listed = [Summary(row)];
        service.ListFailure = new IOException("reload failed");
        await viewModel.RemoveInvalidReferencesCommand
            .ExecuteAsync(null);

        Assert.Equal(1, service.RemoveReferencesCalls);
        Assert.Contains(
            "已从“Repaired”移除 1 项失效引用。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "已保存筛选列表未能重新加载",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.Contains(viewModel.Items, item => ReferenceEquals(item, oldItem));
        Assert.Same(oldItem, viewModel.SelectedItem);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReferenceRepairVisibility);
        Assert.False(viewModel.CanRemoveSelectedReference);
        Assert.False(viewModel.CanRemoveInvalidReferences);
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision,
                confirmedReferences));

        events.Clear();
        LibrarySavedViewItemViewModel otherItem =
            Assert.Single(
                viewModel.Items,
                item => item.Id == other.Id);
        service.ReferenceInspection =
            new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                other,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Tag,
                        missingTag)
                ]);
        viewModel.SelectedItem = otherItem;
        await viewModel.WaitForReferenceInspectionAsync();

        Assert.Equal(
            Visibility.Visible,
            viewModel.ReferenceRepairVisibility);
        Assert.Single(viewModel.SelectedInvalidReferences);
        Assert.True(viewModel.CanRemoveInvalidReferences);
        Assert.True(viewModel.RemoveInvalidReferencesCommand.CanExecute(null));

        events.Clear();
        viewModel.SelectedItem = oldItem;
        Assert.Same(oldItem, viewModel.SelectedItem);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReferenceRepairVisibility);
        Assert.False(viewModel.CanRemoveSelectedReference);
        Assert.False(viewModel.CanRemoveInvalidReferences);
        Assert.DoesNotContain("inspect-references", events);

        await viewModel.RemoveInvalidReferencesCommand
            .ExecuteAsync(null);
        Assert.DoesNotContain("remove-references", events);
        Assert.Equal(1, service.RemoveReferencesCalls);

        service.ListFailure = null;
        SavedLibraryView refreshedRow = row with
        {
            Version = row.Version + 1
        };
        service.Listed =
        [
            new SavedViewSummary(
                refreshedRow,
                SavedViewDefinitionState.MissingOrWrongKindReferences,
                []),
            new SavedViewSummary(
                other,
                SavedViewDefinitionState.MissingOrWrongKindReferences,
                [])
        ];
        service.ReferenceInspection =
            new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                refreshedRow,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Author,
                        missingAuthor)
                ]);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.WaitForReferenceInspectionAsync();

        Assert.Equal(2, viewModel.Items.Count);
        Assert.DoesNotContain(
            viewModel.Items,
            item => ReferenceEquals(item, oldItem));
        Assert.Equal(refreshedRow.Version, viewModel.SelectedItem?.Version);
        Assert.Equal(2, viewModel.TotalCount);
        Assert.Equal(2, viewModel.InapplicableCount);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReferenceRepairVisibility);
        Assert.True(viewModel.CanRemoveInvalidReferences);
        Assert.True(viewModel.RemoveInvalidReferencesCommand.CanExecute(null));
        Assert.Equal("已加载保存视图。", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Stale_repair_owner_cannot_publish_success_after_selection_changes()
    {
        var events = new List<string>();
        SavedLibraryView invalid = Row("Batch repair");
        SavedLibraryView ready = Row("Ready");
        Guid missingAuthor = Guid.NewGuid();
        var removedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var removedRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    invalid,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    []),
                Summary(ready)
            ],
            ReferenceInspection = new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                invalid,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Author,
                        missingAuthor)
                ]),
            RemoveReferencesStarted = removedStarted,
            RemoveReferencesRelease = removedRelease
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibrarySavedViewItemViewModel oldItem =
            Assert.Single(viewModel.Items, item => item.Id == invalid.Id);
        viewModel.SelectedItem = oldItem;
        await viewModel.WaitForReferenceInspectionAsync();

        Task removal = viewModel.RemoveInvalidReferencesCommand
            .ExecuteAsync(null);
        await removedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == ready.Id);
        string statusAfterSelection = viewModel.StatusMessage;
        removedRelease.TrySetResult();
        await removal;

        Assert.Equal(1, service.RemoveReferencesCalls);
        Assert.Equal(ready.Id, viewModel.SelectedItem?.Id);
        Assert.Equal(statusAfterSelection, viewModel.StatusMessage);
        Assert.DoesNotContain(
            "移除",
            viewModel.StatusMessage,
            StringComparison.Ordinal);

        events.Clear();
        viewModel.SelectedItem = oldItem;
        Assert.Same(oldItem, viewModel.SelectedItem);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReferenceRepairVisibility);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.False(viewModel.CanRemoveSelectedReference);
        Assert.False(viewModel.CanRemoveInvalidReferences);
        Assert.DoesNotContain("inspect-references", events);
    }

    [Fact]
    public async Task Same_item_name_draft_during_repair_survives_committed_stale_response()
    {
        var events = new List<string>();
        SavedLibraryView row = Row("Batch repair");
        Guid missingAuthor = Guid.NewGuid();
        var removedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var removedRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    row,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    [])
            ],
            ReferenceInspection = new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Ready,
                row,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "metadata.taxonomy_missing",
                        SavedViewReferenceKind.Author,
                        missingAuthor)
                ]),
            RemoveReferencesStarted = removedStarted,
            RemoveReferencesRelease = removedRelease
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        await viewModel.WaitForReferenceInspectionAsync();
        long confirmationRevision =
            viewModel.ReferenceRepairRevision;
        SavedViewReference[] confirmedReferences =
        [
            new(SavedViewReferenceKind.Author, missingAuthor)
        ];

        Task removal = viewModel.RemoveInvalidReferencesCommand
            .ExecuteAsync(null);
        await removedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.NameText = "Keep this new name";
        string statusWithDraft = viewModel.StatusMessage;
        removedRelease.TrySetResult();
        await removal;

        Assert.Equal(1, service.RemoveReferencesCalls);
        Assert.Equal("Keep this new name", viewModel.NameText);
        Assert.Equal(row.Id, viewModel.SelectedItem?.Id);
        Assert.Equal(statusWithDraft, viewModel.StatusMessage);
        Assert.DoesNotContain(
            "移除",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReferenceRepairVisibility);
        Assert.False(viewModel.CanRemoveSelectedReference);
        Assert.False(viewModel.CanRemoveInvalidReferences);
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision,
                confirmedReferences));

        events.Clear();
        await viewModel.RemoveInvalidReferencesCommand
            .ExecuteAsync(null);
        Assert.DoesNotContain("remove-references", events);
        Assert.Equal(1, service.RemoveReferencesCalls);
        Assert.Equal("Keep this new name", viewModel.NameText);
    }

    [Fact]
    public async Task Unknown_and_temporarily_unverified_rows_do_not_offer_reference_repair()
    {
        var events = new List<string>();
        SavedLibraryView unknownRow = Row("Unknown version");
        SavedLibraryView validationRow = Row("Validation failed");
        SavedLibraryView temporaryRow = Row("Inspection failed");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    unknownRow,
                    SavedViewDefinitionState.UnknownDefinitionVersion,
                    []),
                new SavedViewSummary(
                    validationRow,
                    SavedViewDefinitionState.ReferenceValidationFailed,
                    [
                        new SavedViewIssue(
                            SavedViewIssueCode.ReferenceValidationFailed)
                    ]),
                new SavedViewSummary(
                    temporaryRow,
                    SavedViewDefinitionState.MissingOrWrongKindReferences,
                    [])
            ],
            ReferenceInspection = new SavedViewReferenceInspectionResult(
                SavedViewReferenceInspectionStatus.Blocked,
                temporaryRow,
                [])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        foreach (Guid id in new[] { unknownRow.Id, validationRow.Id })
        {
            viewModel.SelectedItem =
                Assert.Single(viewModel.Items, item => item.Id == id);

            Assert.Equal(
                Visibility.Collapsed,
                viewModel.ReferenceRepairVisibility);
            Assert.Empty(viewModel.SelectedInvalidReferences);
            Assert.False(viewModel.CanRemoveSelectedReference);
            Assert.False(viewModel.CanRemoveInvalidReferences);
            Assert.False(
                viewModel.RemoveSelectedInvalidReferenceCommand
                    .CanExecute(null));
            Assert.False(
                viewModel.RemoveInvalidReferencesCommand
                    .CanExecute(null));
        }

        Assert.DoesNotContain("inspect-references", events);
        viewModel.SelectedItem =
            Assert.Single(viewModel.Items, item => item.Id == temporaryRow.Id);
        await viewModel.WaitForReferenceInspectionAsync();

        Assert.Equal(
            Visibility.Visible,
            viewModel.ReferenceRepairVisibility);
        Assert.False(viewModel.IsReferenceInspectionLoading);
        Assert.Contains(
            SavedViewIssueCode.ReferenceValidationFailed,
            viewModel.ReferenceRepairStatusMessage,
            StringComparison.Ordinal);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.False(viewModel.CanRemoveSelectedReference);
        Assert.False(viewModel.CanRemoveInvalidReferences);
        Assert.False(
            viewModel.RemoveInvalidReferencesCommand.CanExecute(null));

        viewModel.SetOnlyInapplicable(true);
        Assert.Equal(3, viewModel.Items.Count);
        service.Listed =
        [
            Summary(unknownRow),
            Summary(validationRow),
            Summary(temporaryRow)
        ];
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Items);
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(3, viewModel.TotalCount);
        Assert.Equal(0, viewModel.InapplicableCount);
        Assert.Equal(
            Visibility.Visible,
            viewModel.InapplicableEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReferenceRepairVisibility);
        Assert.Empty(viewModel.SelectedInvalidReferences);
        Assert.False(viewModel.CanRemoveSelectedReference);
        Assert.False(viewModel.CanRemoveInvalidReferences);
        Assert.Equal("已加载保存视图。", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Null_target_new_name_survives_a_refresh()
    {
        var events = new List<string>();
        var service = new RecordingSavedViewService(events)
        {
            Listed = []
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.NameText = "new filter name";

        service.Listed = [Summary(Row("Existing"))];
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("new filter name", viewModel.NameText);
        Assert.Single(viewModel.Items);
    }

    [Fact]
    public async Task Selected_preview_distinguishes_name_and_music_tag_search_scope()
    {
        var events = new List<string>();
        LibraryQuery names = LibraryQuery.Default with
        {
            SearchText = "Lantern"
        };
        LibraryQuery namesAndTags = names with
        {
            SearchScope = LibrarySearchScope.NamesAndMusicTags
        };
        SavedLibraryView namesRow = Row("Names", names);
        SavedLibraryView tagsRow = Row("Tags", namesAndTags);
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(namesRow),
                Summary(tagsRow)
            ]
        };
        var viewModel = new LibrarySavedViewsViewModel(
            service,
            new RecordingWriteGate(events),
            UiStringTestData.FromResources("zh-Hans"),
            cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
            () => LibraryQuery.Default,
            (_, _) => Task.CompletedTask);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedItem = viewModel.Items[0];
        string namesPreview = viewModel.SelectedPreviewText;
        viewModel.SelectedItem = viewModel.Items[1];
        string tagsPreview = viewModel.SelectedPreviewText;

        Assert.Contains("Lantern", namesPreview, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "搜索范围：名称和音乐标签",
            namesPreview,
            StringComparison.Ordinal);
        Assert.Contains(
            "搜索范围：名称和音乐标签",
            tagsPreview,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_reference_details_are_explicit_and_remove_only_the_selected_reference()
    {
        Guid missingAuthor = Guid.NewGuid();
        Guid missingTag = Guid.NewGuid();
        LibraryQuery query = LibraryQuery.Default with
        {
            SearchText = "preserve",
            AuthorIds = [missingAuthor],
            TagIds = [missingTag]
        };
        SavedLibraryView row = Row("Needs repair", query);
        SavedViewSummary summary = new(
            row,
            SavedViewDefinitionState.MissingOrWrongKindReferences,
            [
                new SavedViewIssue(
                    SavedViewIssueCode.MissingOrWrongKindReferences,
                    "metadata.taxonomy_missing")
            ]);
        var events = new List<string>();
        var service = new RecordingSavedViewService(events)
        {
            Listed = [summary],
            ReferenceInspection =
                new SavedViewReferenceInspectionResult(
                    SavedViewReferenceInspectionStatus.Ready,
                    row,
                    [
                        new SavedViewIssue(
                            SavedViewIssueCode
                                .MissingOrWrongKindReferences,
                            "metadata.taxonomy_missing",
                            SavedViewReferenceKind.Author,
                            missingAuthor),
                        new SavedViewIssue(
                            SavedViewIssueCode
                                .MissingOrWrongKindReferences,
                            "metadata.taxonomy_kind_mismatch",
                            SavedViewReferenceKind.Tag,
                            missingTag)
                    ])
        };
        var viewModel = new LibrarySavedViewsViewModel(
            service,
            new RecordingWriteGate(events),
            UiStringTestData.FromResources("zh-Hans"),
            cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                events.Add("flush");
                return Task.CompletedTask;
            },
            () => LibraryQuery.Default,
            (_, _) => Task.CompletedTask);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        await viewModel.WaitForReferenceInspectionAsync();

        Assert.Equal(
            Visibility.Visible,
            viewModel.ReferenceRepairVisibility);
        Assert.Equal(2, viewModel.SelectedInvalidReferences.Count);
        Assert.Contains(
            missingAuthor.ToString("D"),
            viewModel.SelectedInvalidReferences[0].DisplayText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            missingTag.ToString("D"),
            viewModel.SelectedInvalidReferences[1].DisplayText,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(
            viewModel.RemoveSelectedInvalidReferenceCommand
                .CanExecute(null));

        viewModel.SelectedInvalidReference =
            viewModel.SelectedInvalidReferences[0];
        Assert.True(
            viewModel.RemoveSelectedInvalidReferenceCommand
                .CanExecute(null));
        events.Clear();
        await viewModel.RemoveSelectedInvalidReferenceCommand
            .ExecuteAsync(null);

        Assert.Equal(
            SavedViewReferenceKind.Author,
            service.RemovedReferenceKind);
        Assert.Equal(missingAuthor, service.RemovedReferenceId);
        Assert.DoesNotContain("update-definition", events);
        Assert.Equal("gate", events[0]);
        Assert.Contains("remove-reference", events);
        Assert.Contains(
            "移除缺失或类型错误的作者",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "preserve",
            viewModel.SelectedPreviewText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Batch_reference_repair_sends_every_confirmed_invalid_reference_once()
    {
        Guid missingAuthor = Guid.NewGuid();
        Guid missingTag = Guid.NewGuid();
        SavedLibraryView row = Row("Batch repair");
        var events = new List<string>();
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    row,
                    SavedViewDefinitionState
                        .MissingOrWrongKindReferences,
                    [])
            ],
            ReferenceInspection =
                new SavedViewReferenceInspectionResult(
                    SavedViewReferenceInspectionStatus.Ready,
                    row,
                    [
                        new SavedViewIssue(
                            SavedViewIssueCode
                                .MissingOrWrongKindReferences,
                            "metadata.taxonomy_missing",
                            SavedViewReferenceKind.Author,
                            missingAuthor),
                        new SavedViewIssue(
                            SavedViewIssueCode
                                .MissingOrWrongKindReferences,
                            "metadata.taxonomy_kind_mismatch",
                            SavedViewReferenceKind.Tag,
                            missingTag)
                    ])
        };
        var viewModel = new LibrarySavedViewsViewModel(
            service,
            new RecordingWriteGate(events),
            UiStringTestData.FromResources("en-US"),
            _ => Task.CompletedTask,
            () => LibraryQuery.Default,
            (_, _) => Task.CompletedTask);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        await viewModel.WaitForReferenceInspectionAsync();

        Assert.True(viewModel.CanRemoveInvalidReferences);
        Assert.Equal(2, viewModel.SelectedInvalidReferences.Count);
        long confirmationRevision =
            viewModel.ReferenceRepairRevision;
        SavedViewReference[] confirmedReferences =
        [
            new(SavedViewReferenceKind.Author, missingAuthor),
            new(SavedViewReferenceKind.Tag, missingTag)
        ];
        Assert.True(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision,
                confirmedReferences));
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version + 1,
                confirmationRevision,
                confirmedReferences));
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                Guid.NewGuid(),
                row.Version,
                confirmationRevision,
                confirmedReferences));
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision + 1,
                confirmedReferences));
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision,
                [confirmedReferences[0]]));
        events.Clear();
        await viewModel.RemoveInvalidReferencesCommand
            .ExecuteAsync(null);

        Assert.Equal(
            confirmedReferences,
            service.RemovedReferences);
        Assert.Contains("remove-references", events);
        Assert.DoesNotContain("update-definition", events);
        Assert.DoesNotContain("resolve", events);
        Assert.NotEqual(
            confirmationRevision,
            viewModel.ReferenceRepairRevision);
        Assert.False(
            viewModel.IsReferenceRepairTargetCurrent(
                row.Id,
                row.Version,
                confirmationRevision,
                confirmedReferences));
    }

    [Fact]
    public async Task Apply_uses_write_lease_then_flushes_then_revalidates_before_library_apply()
    {
        var events = new List<string>();
        LibraryQuery current = LibraryQuery.Default;
        LibraryQuery saved = LibraryQuery.Default with
        {
            SearchText = "saved query"
        };
        SavedLibraryView row = Row("Saved");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(row)
            ],
            Resolved = new SavedViewApplyResult(
                SavedViewApplyStatus.Ready,
                row,
                saved,
                [])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events,
            () => current,
            (query, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                events.Add("apply");
                current = query;
                return Task.CompletedTask;
            });
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        events.Clear();

        await viewModel.ApplySelectedCommand.ExecuteAsync(null);

        Assert.Equal(
            ["gate", "flush", "resolve", "apply", "dispose"],
            events);
        Assert.Same(saved, current);
        Assert.Equal(
            "已应用保存视图“Saved”。",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Apply_marked_saved_view_requests_full_browse_query()
    {
        var events = new List<string>();
        SavedLibraryView row = Row("Default");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(row)
            ],
            Resolved = new SavedViewApplyResult(
                SavedViewApplyStatus.Ready,
                row,
                LibraryQuery.Default,
                [])
        };
        var coordinator = new RecordingFilterIntentCoordinator();
        var viewModel = new LibrarySavedViewsViewModel(
            service,
            new RecordingWriteGate(events),
            UiStringTestData.Library(),
            cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                events.Add("flush");
                return Task.CompletedTask;
            },
            () => LibraryQuery.Default,
            (_, _) =>
            {
                events.Add("direct-apply");
                return Task.CompletedTask;
            },
            coordinator);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);

        await viewModel.ApplySelectedCommand.ExecuteAsync(null);

        Assert.True(coordinator.ForceFullBrowse);
        Assert.Equal(LibraryQuery.Default, coordinator.CommittedQuery);
        Assert.DoesNotContain("direct-apply", events);
    }

    [Fact]
    public async Task Non_active_query_blocks_writes_and_applies_as_active_query()
    {
        var events = new List<string>();
        LibraryQuery current = LibraryQuery.Default with
        {
            LifecycleState = LibraryLifecycleState.Archived
        };
        SavedLibraryView row = Row("Archived");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(row)
            ],
            Resolved = new SavedViewApplyResult(
                SavedViewApplyStatus.Ready,
                row,
                LibraryQuery.Default with
                {
                    LifecycleState = LibraryLifecycleState.Archived
                },
                [])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events,
            () => current,
            (query, _) =>
            {
                current = query;
                return Task.CompletedTask;
            });
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        viewModel.NameText = "Archived";

        Assert.Equal(
            Visibility.Visible,
            viewModel.LifecycleRestrictionVisibility);
        Assert.False(viewModel.SaveCurrentCommand.CanExecute(null));
        Assert.False(viewModel.UpdateSelectedCommand.CanExecute(null));

        await viewModel.ApplySelectedCommand.ExecuteAsync(null);

        Assert.Equal(
            LibraryLifecycleState.Active,
            current.LifecycleState);
    }

    [Fact]
    public async Task Blocked_apply_keeps_the_current_library_query()
    {
        var events = new List<string>();
        LibraryQuery current = LibraryQuery.Default with
        {
            SearchText = "current"
        };
        SavedLibraryView row = Row("Blocked");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(row)
            ],
            Resolved = new SavedViewApplyResult(
                SavedViewApplyStatus.Blocked,
                row,
                null,
                [
                    new SavedViewIssue(
                        SavedViewIssueCode.MissingOrWrongKindReferences,
                        "taxonomy.changed")
                ])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events,
            () => current,
            (_, _) =>
            {
                events.Add("apply");
                current = LibraryQuery.Default;
                return Task.CompletedTask;
            });
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        events.Clear();

        await viewModel.ApplySelectedCommand.ExecuteAsync(null);

        Assert.DoesNotContain("apply", events);
        Assert.Equal("current", current.SearchText);
        Assert.Contains(
            SavedViewIssueCode.MissingOrWrongKindReferences,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(1, service.ResolveCalls);
    }

    [Fact]
    public async Task Save_current_uses_the_shared_write_lease_and_exact_current_query()
    {
        var events = new List<string>();
        LibraryQuery current = LibraryQuery.Default with
        {
            Media = LibraryMediaFilter.Video
        };
        SavedLibraryView row = Row("Videos");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                Summary(row)
            ],
            Created = new SavedViewCommandResult(
                SavedViewCommandStatus.Saved,
                row,
                [])
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events,
            () => current);
        viewModel.NameText = "Videos";
        events.Clear();

        await viewModel.SaveCurrentCommand.ExecuteAsync(null);

        Assert.Equal(LibraryMediaFilter.Video, service.LastCreatedQuery?.Media);
        Assert.True(
            events.IndexOf("gate")
            < events.IndexOf("create"));
        Assert.Contains(
            "已保存视图“Videos”。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(row.Id, Assert.Single(viewModel.Items).Id);
    }

    [Fact]
    public async Task Unsupported_definition_is_renameable_and_deletable_but_not_applied_or_overwritten()
    {
        var events = new List<string>();
        SavedLibraryView row = Row("Newer");
        var service = new RecordingSavedViewService(events)
        {
            Listed =
            [
                new SavedViewSummary(
                    row,
                    SavedViewDefinitionState.UnknownDefinitionVersion,
                    [
                        new SavedViewIssue(
                            SavedViewIssueCode.UnknownDefinitionVersion)
                    ])
            ]
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);

        Assert.False(viewModel.ApplySelectedCommand.CanExecute(null));
        Assert.False(viewModel.UpdateSelectedCommand.CanExecute(null));
        Assert.True(viewModel.RenameSelectedCommand.CanExecute(null));
        Assert.True(viewModel.DeleteSelectedCommand.CanExecute(null));
        Assert.Equal(
            SavedViewIssueCode.UnknownDefinitionVersion,
            viewModel.Items[0].IssueCodes);
    }

    [Fact]
    public async Task Failed_list_read_does_not_render_an_empty_catalog()
    {
        var events = new List<string>();
        var service = new RecordingSavedViewService(events)
        {
            ListFailure = new SavedViewServiceException(
                SavedViewIssueCode.StoreFailed,
                new IOException("read failed"))
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Items);
        Assert.Equal(Visibility.Collapsed, viewModel.EmptyVisibility);
        Assert.Contains(
            SavedViewIssueCode.StoreFailed,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pending_list_read_is_registered_and_joinable()
    {
        var events = new List<string>();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingSavedViewService(events)
        {
            ListStarted = started,
            ListRelease = release
        };
        var viewModel = CreateViewModel(
            service,
            new RecordingWriteGate(events),
            events);

        Task load = viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task join = viewModel.WaitForActiveReadAsync();

        Assert.False(join.IsCompleted);
        Assert.Equal(["gate", "list"], events);

        release.TrySetResult();
        await load;
        await join;

        Assert.Equal(["gate", "list", "dispose"], events);
    }

    private static LibrarySavedViewsViewModel CreateViewModel(
        ISavedViewService? service,
        IUiWriteGate? writeGate,
        List<string> events,
        Func<LibraryQuery>? readCurrentQuery = null,
        Func<LibraryQuery, CancellationToken, Task>? applyQuery = null) =>
        new(
            service,
            writeGate,
            UiStringTestData.Library(),
            cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                events.Add("flush");
                return Task.CompletedTask;
            },
            readCurrentQuery ?? (() => LibraryQuery.Default),
            applyQuery ?? ((_, _) => Task.CompletedTask));

    private static SavedLibraryView Row(
        string name,
        LibraryQuery? query = null) =>
        new(
            Guid.NewGuid(),
            name,
            3,
            SavedViewLimits.DefinitionVersion,
            SavedViewDefinitionCodec.Encode(query ?? LibraryQuery.Default));

    private static SavedViewSummary Summary(SavedLibraryView row) =>
        new(row, SavedViewDefinitionState.Supported, []);

    private sealed class RecordingSavedViewService(List<string> events)
        : ISavedViewService
    {
        public IReadOnlyList<SavedViewSummary> Listed { get; set; } = [];

        public SavedViewApplyResult Resolved { get; init; } =
            new(SavedViewApplyStatus.NotFound, null, null, []);

        public SavedViewReferenceInspectionResult ReferenceInspection
        {
            get;
            set;
        } = new(
            SavedViewReferenceInspectionStatus.Ready,
            null,
            []);

        public SavedViewCommandResult Created { get; set; } =
            new(SavedViewCommandStatus.Blocked, null, []);

        public Exception? ListFailure { get; set; }

        public SavedLibraryView? RenamedRow { get; set; }

        public TaskCompletionSource? CreateStarted { get; set; }

        public TaskCompletionSource? CreateRelease { get; set; }

        public TaskCompletionSource? ListStarted { get; set; }

        public TaskCompletionSource? ListRelease { get; set; }

        public TaskCompletionSource? InspectionStarted { get; set; }

        public TaskCompletionSource? InspectionRelease { get; set; }

        public int ListCalls { get; private set; }

        public int RenameCalls { get; private set; }

        public int ResolveCalls { get; private set; }

        public LibraryQuery? LastCreatedQuery { get; private set; }

        public SavedViewReferenceKind? RemovedReferenceKind {
            get;
            private set;
        }

        public Guid? RemovedReferenceId { get; private set; }

        public IReadOnlyList<SavedViewReference> RemovedReferences
        { get; private set; } = [];

        public int RemoveReferencesCalls { get; private set; }

        public TaskCompletionSource? RemoveReferencesStarted { get; init; }

        public TaskCompletionSource? RemoveReferencesRelease { get; init; }

        public async Task<IReadOnlyList<SavedViewSummary>> ListAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("list");
            ListCalls++;
            ListStarted?.TrySetResult();
            if (ListRelease is not null)
            {
                await ListRelease.Task.WaitAsync(cancellationToken);
            }

            if (ListFailure is not null)
            {
                throw ListFailure;
            }

            return Listed;
        }

        public async Task<SavedViewCommandResult> CreateAsync(
            string name,
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = name;
            LastCreatedQuery = query;
            events.Add("create");
            CreateStarted?.TrySetResult();
            if (CreateRelease is not null)
            {
                await CreateRelease.Task.WaitAsync(cancellationToken);
            }
            return Created;
        }

        public Task<SavedViewCommandResult> UpdateAsync(
            Guid id,
            long expectedVersion,
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException(
                $"{id}/{expectedVersion}/{query}");

        public Task<SavedViewCommandResult> RenameAsync(
            Guid id,
            long expectedVersion,
            string name,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RenamedRow is null)
            {
                throw new NotSupportedException(
                    $"{id}/{expectedVersion}/{name}/{cancellationToken}");
            }
            events.Add("rename");
            RenameCalls++;
            return Task.FromResult(
                new SavedViewCommandResult(
                    SavedViewCommandStatus.Saved,
                    RenamedRow,
                    []));
        }

        public Task<SavedViewCommandResult> DeleteAsync(
            Guid id,
            long expectedVersion,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException(
                $"{id}/{expectedVersion}/{cancellationToken}");

        public Task<SavedViewApplyResult> ResolveForApplyAsync(
            Guid id,
            long expectedVersion,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = id;
            _ = expectedVersion;
            ResolveCalls++;
            events.Add("resolve");
            return Task.FromResult(Resolved);
        }

        public Task<SavedViewCommandResult> RemoveInvalidReferenceAsync(
            Guid id,
            long expectedVersion,
            SavedViewReference reference,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = id;
            _ = expectedVersion;
            events.Add("remove-reference");
            RemovedReferenceKind = reference.Kind;
            RemovedReferenceId = reference.Id;
            RemovedReferences = [reference];
            return Task.FromResult(
                new SavedViewCommandResult(
                    SavedViewCommandStatus.Saved,
                    new SavedLibraryView(
                        id,
                        "Repaired",
                        expectedVersion + 1,
                        SavedViewLimits.DefinitionVersion,
                        SavedViewDefinitionCodec.Encode(
                            LibraryQuery.Default)),
                    []));
        }

        public async Task<SavedViewCommandResult> RemoveInvalidReferencesAsync(
            Guid id,
            long expectedVersion,
            IReadOnlyList<SavedViewReference> references,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("remove-references");
            RemoveReferencesCalls++;
            RemoveReferencesStarted?.TrySetResult();
            if (RemoveReferencesRelease is not null)
            {
                await RemoveReferencesRelease.Task.WaitAsync(
                    cancellationToken);
            }
            RemovedReferences = references.ToArray();
            return new SavedViewCommandResult(
                SavedViewCommandStatus.Saved,
                new SavedLibraryView(
                    id,
                    "Repaired",
                    expectedVersion + 1,
                    SavedViewLimits.DefinitionVersion,
                    SavedViewDefinitionCodec.Encode(
                        LibraryQuery.Default)),
                []);
        }

        public async Task<SavedViewReferenceInspectionResult>
            InspectInvalidReferencesAsync(
                Guid id,
                long expectedVersion,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = id;
            _ = expectedVersion;
            events.Add("inspect-references");
            InspectionStarted?.TrySetResult();
            if (InspectionRelease is not null)
            {
                await InspectionRelease.Task.WaitAsync(cancellationToken);
            }
            return ReferenceInspection;
        }
    }

    private sealed class RecordingWriteGate(List<string> events)
        : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("gate");
            return new RecordingLease(
                cancellationToken,
                () => events.Add("dispose"));
        }

        public void StopAccepting()
        {
        }
    }

    private sealed class RecordingLease(
        CancellationToken cancellationToken,
        Action dispose) : IMediaOperationLease
    {
        public CancellationToken CancellationToken { get; } =
            cancellationToken;

        public ValueTask DisposeAsync()
        {
            dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingFilterIntentCoordinator
        : ILibraryFilterIntentCoordinator
    {
        public bool ForceFullBrowse { get; private set; }

        public LibraryQuery? CommittedQuery { get; private set; }

        public LibraryFilterIntent BeginIntent() =>
            new(1, 0);

        public bool IsCurrent(
            LibraryFilterIntent intent,
            bool requireSelectionUnchanged = true)
        {
            _ = intent;
            _ = requireSelectionUnchanged;
            return true;
        }

        public Task<bool> CommitAsync(
            LibraryQuery query,
            LibraryFilterIntent intent,
            CancellationToken cancellationToken,
            Func<bool>? isAdditionalIntentCurrent = null,
            Action? onCommitted = null,
            bool forceFullBrowse = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CommittedQuery = query;
            ForceFullBrowse = forceFullBrowse;
            onCommitted?.Invoke();
            return Task.FromResult(
                isAdditionalIntentCurrent?.Invoke() != false);
        }
    }
}
