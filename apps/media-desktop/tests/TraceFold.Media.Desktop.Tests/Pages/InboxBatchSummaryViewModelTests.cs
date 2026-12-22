using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using Microsoft.UI.Xaml;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class InboxBatchSummaryViewModelTests
{
    [Fact]
    public async Task Load_formats_counts_without_reproducing_item_names()
    {
        var service = new FixedSummaryService(new InboxBatchSummaryDto(
            5, 3, 2, 2, 1, 1, 0, 1, 0,
            CanEditMetadata: true,
            CanStartProcessing: true,
            CanPreviewIngest: true));
        var viewModel = new InboxBatchSummaryViewModel(
            service,
            UiStringTestData.Inbox());

        await viewModel.LoadAsync(
            Selection(5), TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsVisible);
        Assert.Equal(5, viewModel.SelectedCount);
        Assert.Equal("Images 3 · Videos 2", viewModel.MediaCountText);
        Assert.Equal("Ready 2 · Requires processing 1 · Conflicts 1 · Recovery blocked 0 · Other 1",
            viewModel.StateCountText);
        Assert.DoesNotContain("private.jpg", viewModel.MediaCountText);
        Assert.True(viewModel.CanEditMetadata);
        Assert.True(viewModel.CanStartProcessing);
        Assert.True(viewModel.CanPreviewIngest);
    }

    [Fact]
    public async Task Reset_hides_and_clears_the_summary()
    {
        var viewModel = new InboxBatchSummaryViewModel(
            new FixedSummaryService(new InboxBatchSummaryDto(
                2, 1, 1, 2, 0, 0, 0, 0, 0, true, false, true)),
            UiStringTestData.Inbox());
        await viewModel.LoadAsync(
            Selection(2), TestContext.Current.CancellationToken);

        viewModel.Reset();

        Assert.False(viewModel.IsVisible);
        Assert.Equal(0, viewModel.SelectedCount);
        Assert.Equal(string.Empty, viewModel.MediaCountText);
        Assert.Equal(string.Empty, viewModel.StateCountText);
        Assert.False(viewModel.CanEditMetadata);
    }

    [Fact]
    public void End_ingest_clears_running_progress_without_final_result()
    {
        var viewModel = new InboxBatchSummaryViewModel(
            new FixedSummaryService(new InboxBatchSummaryDto(
                2, 1, 1, 2, 0, 0, 0, 0, 0, true, false, true)),
            UiStringTestData.Inbox());
        viewModel.BeginIngest(2);

        viewModel.EndIngest();

        Assert.False(viewModel.IsIngestRunning);
        Assert.False(viewModel.CanStopAfterCurrent);
        Assert.Equal(Visibility.Collapsed, viewModel.IngestProgressVisibility);
        Assert.False(viewModel.HasFinalResult);
    }

    [Fact]
    public void Report_displays_explicit_one_based_position_and_safe_name()
    {
        var viewModel = new InboxBatchSummaryViewModel(
            new FixedSummaryService(new InboxBatchSummaryDto(
                12, 6, 6, 12, 0, 0, 0, 0, 0, true, false, true)),
            UiStringTestData.Inbox());
        viewModel.BeginIngest(12);

        viewModel.Report(new BatchIngestProgress(
            CompletedItems: 7,
            TotalItems: 12,
            CurrentPosition: 3,
            CurrentInboxItemId: Guid.NewGuid(),
            SafeName: "安全名称.mp4"));

        Assert.Equal("Processing 3/12: 安全名称.mp4", viewModel.CurrentItemText);
    }

    private static IReadOnlyList<InboxSelectionEntry> Selection(int count) =>
        Enumerable.Range(0, count)
            .Select(ordinal => new InboxSelectionEntry(
                Guid.NewGuid(), 0, ordinal))
            .ToArray();

    private sealed class FixedSummaryService(InboxBatchSummaryDto summary)
        : IInboxBatchSummaryService
    {
        public Task<InboxBatchSummaryDto> SummarizeAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            CancellationToken cancellationToken) =>
            Task.FromResult(summary);
    }
}
