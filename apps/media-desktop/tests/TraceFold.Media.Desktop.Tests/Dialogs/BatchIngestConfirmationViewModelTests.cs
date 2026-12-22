using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Dialogs;

public sealed class BatchIngestConfirmationViewModelTests
{
    [Fact]
    public void Shows_all_categories_and_disables_confirm_without_ready_items()
    {
        BatchIngestPreviewDto preview = Preview(
            ready: 0,
            processing: 2,
            conflicts: 1,
            recovery: 1,
            changed: 3);
        IUiStringProvider strings = Strings();
        DesktopSpaceIdentityPresentation identity = LegacyIdentity(strings);
        var viewModel = new BatchIngestConfirmationViewModel(
            preview,
            strings,
            identity);

        Assert.False(viewModel.CanConfirm);
        Assert.Same(identity, viewModel.SpaceIdentity);
        Assert.Equal("Ready: 0", viewModel.ReadyText);
        Assert.Equal("Preprocessing: 2", viewModel.RequiresProcessingText);
        Assert.Equal("Conflicts: 1", viewModel.ConflictText);
        Assert.Equal("Recovery blocked: 1", viewModel.RecoveryText);
        Assert.Equal("Changed or unavailable: 3", viewModel.ChangedText);
    }

    [Theory]
    [InlineData("en-US", "Row 1 · Ready to ingest", "Row 41 · Ready to ingest")]
    [InlineData("zh-Hans", "原列表第 1 行 · 可直接入库", "原列表第 41 行 · 可直接入库")]
    public void Review_pages_keep_original_row_numbers_and_never_change_the_approval(
        string language, string firstStatus, string lastStatus)
    {
        var rows = Enumerable.Range(0, 41).Select(index => new BatchIngestPreviewItemDto(
            Guid.NewGuid(), index, "duplicate.jpg",
            index % 2 == 0
                ? BatchIngestPreviewCategory.Ready
                : BatchIngestPreviewCategory.RequiresProcessing)).ToArray();
        var preview = new BatchIngestPreviewDto(rows);
        IUiStringProvider strings = UiStringTestData.FromResources(language);
        var vm = new BatchIngestConfirmationViewModel(
            preview,
            strings,
            LegacyIdentity(strings));

        Assert.True(vm.CanConfirm);
        Assert.False(vm.PreviousPageCommand.CanExecute(null));
        Assert.Equal(20, vm.ReviewRows.Count);
        Assert.Equal(firstStatus, vm.ReviewRows[0].StatusText);
        Assert.Equal("duplicate.jpg", vm.ReviewRows[0].NameText);
        Assert.Contains("41", vm.ReviewRange, StringComparison.Ordinal);
        vm.NextPageCommand.Execute(null);
        Assert.True(vm.PreviousPageCommand.CanExecute(null));
        Assert.True(vm.NextPageCommand.CanExecute(null));
        vm.NextPageCommand.Execute(null);
        vm.NextPageCommand.Execute(null);
        Assert.Equal(lastStatus, Assert.Single(vm.ReviewRows).StatusText);
        Assert.False(vm.NextPageCommand.CanExecute(null));

        vm.OnlyReady = true;
        Assert.False(vm.PreviousPageCommand.CanExecute(null));
        Assert.Equal(firstStatus, vm.ReviewRows[0].StatusText);
        Assert.Contains("21", vm.ReviewRange, StringComparison.Ordinal);
        vm.NextPageCommand.Execute(null);
        Assert.Equal(lastStatus, Assert.Single(vm.ReviewRows).StatusText);
        vm.PreviousPageCommand.Execute(null);
        vm.PreviousPageCommand.Execute(null);
        Assert.Equal(20, vm.ReviewRows.Count);
        vm.OnlyReady = false;

        Assert.Equal(firstStatus, vm.ReviewRows[0].StatusText);
        Assert.Equal(41, preview.Items.Count);
        Assert.Equal(21, preview.ReadyCount);
        Assert.True(vm.CanConfirm);
    }

    [Theory]
    [InlineData("en-US", "Name unavailable", "No files in this selection", "No files selected")]
    [InlineData("zh-Hans", "名称不可用", "本次选择中没有", "没有选中的文件")]
    public void Review_uses_only_display_names_and_explains_empty_or_ineligible_items(
        string language, string unavailable, string noReady, string noSelection)
    {
        var strings = UiStringTestData.FromResources(language);
        var empty = new BatchIngestConfirmationViewModel(
            new BatchIngestPreviewDto([]),
            strings,
            LegacyIdentity(strings));
        Assert.False(empty.CanConfirm);
        Assert.Empty(empty.ReviewRows);
        Assert.Contains(noSelection, empty.ReviewRange, StringComparison.Ordinal);
        var preview = new BatchIngestPreviewDto(
        [
            new(Guid.NewGuid(), 3, @"C:\Private\file.png", BatchIngestPreviewCategory.RecoveryBlocked),
            new(Guid.NewGuid(), 12, "", BatchIngestPreviewCategory.ChangedOrInvalid),
            new(Guid.NewGuid(), 18, "file\nname", BatchIngestPreviewCategory.RequiresProcessing),
            new(Guid.NewGuid(), 37, "folder/file.png", BatchIngestPreviewCategory.ConflictBlocked)
        ]);
        var vm = new BatchIngestConfirmationViewModel(
            preview,
            strings,
            LegacyIdentity(strings));
        Assert.All(vm.ReviewRows, row => Assert.Equal(unavailable, row.NameText));
        Assert.Equal(4, vm.ReviewRows.Select(item => item.StatusText).Distinct().Count());
        Assert.Contains("38", vm.ReviewRows[3].StatusText, StringComparison.Ordinal);
        Assert.Contains(strings.Get(UiTextKey.BatchIngestReviewConflict),
            vm.ReviewRows[3].StatusText, StringComparison.Ordinal);

        vm.OnlyReady = true;
        Assert.Empty(vm.ReviewRows);
        Assert.False(vm.CanConfirm);
        Assert.Contains(noReady, vm.ReviewRange, StringComparison.Ordinal);
        Assert.False(vm.NextPageCommand.CanExecute(null));
        Assert.False(vm.PreviousPageCommand.CanExecute(null));
        vm.OnlyReady = false;
        Assert.Equal(4, vm.ReviewRows.Count);
        Assert.False(vm.CanConfirm);
    }

    [Fact]
    public void Same_named_hosts_remain_distinct_through_filter_and_page_changes()
    {
        IUiStringProvider strings = UiStringTestData.FromResources("en-US");
        SpaceId firstId = SpaceId.Parse(
            "11111111-2222-4333-8444-555555555555");
        SpaceId secondId = SpaceId.Parse(
            "11111111-2222-4333-8444-66666666ffff");
        DesktopSpaceIdentityPresentation firstIdentity =
            ManagedIdentity(strings, firstId, "Shared display name");
        DesktopSpaceIdentityPresentation secondIdentity =
            ManagedIdentity(strings, secondId, "Shared display name");
        BatchIngestPreviewDto preview = Preview(
            ready: 21,
            processing: 21,
            conflicts: 0,
            recovery: 0,
            changed: 0);
        var first = new BatchIngestConfirmationViewModel(
            preview,
            strings,
            firstIdentity);
        var second = new BatchIngestConfirmationViewModel(
            preview,
            strings,
            secondIdentity);

        Assert.Same(firstIdentity, first.SpaceIdentity);
        Assert.Same(secondIdentity, second.SpaceIdentity);
        Assert.Equal(
            first.SpaceIdentity.DisplayName,
            second.SpaceIdentity.DisplayName);
        Assert.NotEqual(
            first.SpaceIdentity.FullSpaceId,
            second.SpaceIdentity.FullSpaceId);
        Assert.True(first.SpaceIdentity.MatchesSpace(firstId));
        Assert.False(first.SpaceIdentity.MatchesSpace(secondId));
        Assert.Equal(firstId.ToString(), first.SpaceIdentity.FullSpaceId);
        Assert.Equal(secondId.ToString(), second.SpaceIdentity.FullSpaceId);
        Assert.Equal(
            "Batch ingest destination space",
            first.TargetSpaceHeading);
        Assert.Equal("Space name", first.TargetSpaceNameLabel);
        Assert.Equal("Full Space ID", first.TargetSpaceIdLabel);
        Assert.Contains(
            "current Host",
            first.TargetSpaceHelp,
            StringComparison.Ordinal);
        Assert.Contains(
            firstId.ToString(),
            first.SpaceIdentity.AccessibleName,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            secondId.ToString(),
            first.SpaceIdentity.AccessibleName,
            StringComparison.Ordinal);

        first.OnlyReady = true;
        first.NextPageCommand.Execute(null);
        Assert.Same(firstIdentity, first.SpaceIdentity);
        Assert.Equal(
            "Batch ingest destination space",
            first.TargetSpaceHeading);

        first.OnlyReady = false;
        Assert.Same(firstIdentity, first.SpaceIdentity);
        Assert.Same(secondIdentity, second.SpaceIdentity);
    }

    [Theory]
    [InlineData(
        "en-US",
        "Legacy workspace",
        "Not assigned",
        "Batch ingest destination space",
        "Space name",
        "Full Space ID")]
    [InlineData(
        "zh-Hans",
        "旧版工作区",
        "未分配",
        "批量入库目标空间",
        "空间名称",
        "完整 Space ID")]
    public void Legacy_target_space_is_explicitly_unassigned_and_never_a_fabricated_guid(
        string language,
        string displayName,
        string unassigned,
        string heading,
        string nameLabel,
        string idLabel)
    {
        IUiStringProvider strings = UiStringTestData.FromResources(language);
        DesktopSpaceIdentityPresentation identity = LegacyIdentity(strings);
        var viewModel = new BatchIngestConfirmationViewModel(
            new BatchIngestPreviewDto([]),
            strings,
            identity);

        Assert.False(viewModel.SpaceIdentity.IsManaged);
        Assert.Same(identity, viewModel.SpaceIdentity);
        Assert.Equal(displayName, viewModel.SpaceIdentity.DisplayName);
        Assert.Equal(unassigned, viewModel.SpaceIdentity.FullSpaceId);
        Assert.False(Guid.TryParse(viewModel.SpaceIdentity.FullSpaceId, out _));
        Assert.True(viewModel.SpaceIdentity.MatchesSpace(default));
        Assert.Contains(
            unassigned,
            viewModel.SpaceIdentity.AccessibleName,
            StringComparison.Ordinal);
        Assert.Equal(heading, viewModel.TargetSpaceHeading);
        Assert.Equal(nameLabel, viewModel.TargetSpaceNameLabel);
        Assert.Equal(idLabel, viewModel.TargetSpaceIdLabel);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.TargetSpaceHelp));
    }

    [Theory]
    [InlineData(
        "en-US",
        0,
        false,
        "There are no items ready to ingest, so confirmation is unavailable.")]
    [InlineData(
        "en-US",
        1,
        true,
        "Batch ingest can be confirmed. Choosing Ingest submits only items that appear ready in this preview and remain eligible when execution begins.")]
    [InlineData(
        "zh-Hans",
        0,
        false,
        "没有可直接入库的项目，无法确认。")]
    [InlineData(
        "zh-Hans",
        1,
        true,
        "可以确认批量入库。选择“确认入库”后，只会提交本次预览中可直接入库且执行时仍符合条件的项目。")]
    public void Confirm_help_matches_both_enabled_and_disabled_states_in_both_languages(
        string language,
        int readyCount,
        bool canConfirm,
        string expectedHelp)
    {
        IUiStringProvider strings = UiStringTestData.FromResources(language);
        var viewModel = new BatchIngestConfirmationViewModel(
            Preview(readyCount, 0, 0, 0, 0),
            strings,
            LegacyIdentity(strings));

        Assert.Equal(canConfirm, viewModel.CanConfirm);
        Assert.Equal(expectedHelp, viewModel.ConfirmHelpText);
    }

    private static BatchIngestPreviewDto Preview(
        int ready,
        int processing,
        int conflicts,
        int recovery,
        int changed)
    {
        var items = new List<BatchIngestPreviewItemDto>();
        Add(items, ready, BatchIngestPreviewCategory.Ready);
        Add(items, processing, BatchIngestPreviewCategory.RequiresProcessing);
        Add(items, conflicts, BatchIngestPreviewCategory.ConflictBlocked);
        Add(items, recovery, BatchIngestPreviewCategory.RecoveryBlocked);
        Add(items, changed, BatchIngestPreviewCategory.ChangedOrInvalid);
        return new(items);
    }

    private static void Add(
        List<BatchIngestPreviewItemDto> items,
        int count,
        BatchIngestPreviewCategory category)
    {
        for (int index = 0; index < count; index++)
        {
            items.Add(new(
                Guid.NewGuid(),
                items.Count,
                $"item-{items.Count}",
                category));
        }
    }

    private static IUiStringProvider Strings() =>
        new InMemoryUiStringProvider(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UiTextKey.BatchIngestReviewRangeFormat] = "Showing {0}–{1} of {2}",
                [UiTextKey.BatchIngestReviewEmpty] = "No files selected.",
                [UiTextKey.BatchIngestReviewNoneReady] = "No files in this selection are ready to ingest.",
                [UiTextKey.BatchIngestReviewRowFormat] = "Row {0} · {1}",
                [UiTextKey.BatchIngestReviewNoName] = "Name unavailable",
                [UiTextKey.BatchIngestReviewReady] = "Ready to ingest",
                [UiTextKey.BatchIngestReviewProcessing] = "Excluded · preprocessing required",
                [UiTextKey.BatchIngestReviewConflict] = "Excluded · conflict",
                [UiTextKey.BatchIngestReviewRecovery] = "Excluded · recovery blocked",
                [UiTextKey.BatchIngestReviewChanged] = "Excluded · changed or unavailable",
                [UiTextKey.BatchIngestReadyCount] = "Ready: {0}",
                [UiTextKey.BatchIngestRequiresProcessingCount] =
                    "Preprocessing: {0}",
                [UiTextKey.BatchIngestConflictCount] = "Conflicts: {0}",
                [UiTextKey.BatchIngestRecoveryBlockedCount] =
                    "Recovery blocked: {0}",
                [UiTextKey.BatchIngestChangedCount] =
                    "Changed or unavailable: {0}",
                [UiTextKey.BatchIngestTargetSpaceHeading] =
                    "Batch ingest destination space",
                [UiTextKey.BatchIngestTargetSpaceNameLabel] = "Space name",
                [UiTextKey.BatchIngestTargetSpaceIdLabel] = "Full Space ID",
                [UiTextKey.BatchIngestTargetSpaceHelp] =
                    "This batch ingest writes only to the space bound to the current Host.",
                [UiTextKey.BatchIngestConfirmAvailableHelp] =
                    "Batch ingest can be confirmed.",
                [UiTextKey.BatchIngestConfirmUnavailableHelp] =
                    "There are no items ready to ingest.",
                [UiTextKey.DataSpacesLegacyName] = "Legacy workspace",
                [UiTextKey.DataSpacesUnassigned] = "Not assigned",
                [UiTextKey.WindowTitle] = "TraceFold Media Library",
                [UiTextKey.ShellSpaceIdentityAccessibleNameFormat] =
                    "Current space: {0}; Space ID: {1}",
                [UiTextKey.ShellSpaceIdentityIdAccessibleNameFormat] =
                    "Space ID: {0}",
                [UiTextKey.ShellSpaceIdentityWindowTitleFormat] =
                    "{0} · {2} · {1}"
            });

    private static DesktopSpaceIdentityPresentation LegacyIdentity(
        IUiStringProvider strings) =>
        new(new DesktopSpaceIdentity(ManagedContext: null), strings);

    private static DesktopSpaceIdentityPresentation ManagedIdentity(
        IUiStringProvider strings,
        SpaceId id,
        string displayName) =>
        new(new DesktopSpaceIdentity(Context(id, displayName)), strings);

    private static SpaceContext Context(SpaceId id, string displayName) =>
        new(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                $@"C:\spaces\{id}",
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));
}
