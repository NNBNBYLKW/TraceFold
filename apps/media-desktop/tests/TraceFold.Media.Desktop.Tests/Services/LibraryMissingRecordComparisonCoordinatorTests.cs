using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class LibraryMissingRecordComparisonCoordinatorTests
{
    [Fact]
    public async Task CompareSelectedAsync_publishes_one_explicit_result()
    {
        LibraryMissingRecordsViewModel target = Target();
        var comparison = new RecordingComparisonService(request =>
            new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Match,
                request.AssetId,
                68,
                new string('A', 64),
                68,
                new string('A', 64),
                request.CandidatePath,
                ErrorCode: null,
                CandidateRelativePath: "candidate.png",
                ReassociationEligible: true));
        var picker = new FixedFilePicker("candidate.png");
        var coordinator = new LibraryMissingRecordComparisonCoordinator(
            comparison,
            picker,
            Strings());

        await coordinator.CompareSelectedAsync(
            target,
            () => true,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, comparison.Calls);
        Assert.Equal(["*"], picker.Extensions);
        Assert.Contains(
            "matches the stored length and SHA-256",
            target.CandidateComparisonText,
            StringComparison.Ordinal);
        Assert.Equal(
            Visibility.Visible,
            target.CandidateComparisonVisibility);
        Assert.False(target.IsCandidateChecking);
        Assert.Same(target.Items[0], target.SelectedItem);
        Assert.True(target.CanConfirmReassociation);
        Assert.Equal(
            "candidate.png",
            target.ReassociationProposal?.TargetRelativePath);
    }

    [Fact]
    public async Task CompareSelectedAsync_exposes_a_video_proposal_with_the_unfiltered_picker()
    {
        LibraryMissingRecordsViewModel target = Target("missing.mp4");
        var comparison = new RecordingComparisonService(request =>
            new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Match,
                request.AssetId,
                68,
                new string('A', 64),
                68,
                new string('A', 64),
                request.CandidatePath,
                ErrorCode: null,
                CandidateRelativePath: "candidate.MOV",
                ReassociationEligible: true));
        var picker = new FixedFilePicker("candidate.MOV");
        var coordinator = new LibraryMissingRecordComparisonCoordinator(
            comparison,
            picker,
            Strings());

        await coordinator.CompareSelectedAsync(
            target,
            () => true,
            TestContext.Current.CancellationToken);

        Assert.Equal(["*"], picker.Extensions);
        Assert.True(target.CanConfirmReassociation);
        Assert.Equal(
            "candidate.MOV",
            target.ReassociationProposal?.TargetRelativePath);
    }

    [Fact]
    public async Task CompareSelectedAsync_publishes_mismatch_without_reopening_the_target()
    {
        LibraryMissingRecordsViewModel target = Target();
        LibraryMissingRecordViewModel selected = target.SelectedItem!;
        var comparison = new RecordingComparisonService(request =>
            new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Mismatch,
                request.AssetId,
                68,
                new string('A', 64),
                68,
                new string('B', 64),
                request.CandidatePath,
                ErrorCode: null));
        var coordinator = new LibraryMissingRecordComparisonCoordinator(
            comparison,
            new FixedFilePicker("candidate.png"),
            Strings());

        await coordinator.CompareSelectedAsync(
            target,
            () => true,
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "differs from the stored length or SHA-256",
            target.CandidateComparisonText,
            StringComparison.Ordinal);
        Assert.Equal(
            Visibility.Visible,
            target.CandidateComparisonVisibility);
        Assert.Same(selected, target.SelectedItem);
        Assert.False(target.IsCandidateChecking);
    }

    [Fact]
    public async Task CompareSelectedAsync_does_not_publish_after_selection_changes()
    {
        LibraryMissingRecordsViewModel target = Target();
        var started = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var comparison = new RecordingComparisonService(
            request => new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Match,
                request.AssetId,
                68,
                new string('A', 64),
                68,
                new string('A', 64),
                request.CandidatePath,
                ErrorCode: null))
        {
            Started = started,
            Release = release
        };
        var coordinator = new LibraryMissingRecordComparisonCoordinator(
            comparison,
            new FixedFilePicker("candidate.png"),
            Strings());

        Task operation = coordinator.CompareSelectedAsync(
            target,
            () => true,
            TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        coordinator.Invalidate();
        target.SelectedItem = null;
        release.TrySetResult(true);
        await operation;

        Assert.Equal(1, comparison.Calls);
        Assert.Equal(string.Empty, target.CandidateComparisonText);
        Assert.Equal(
            Visibility.Collapsed,
            target.CandidateComparisonVisibility);
    }

    [Fact]
    public async Task CompareSelectedAsync_does_not_publish_after_host_loss()
    {
        LibraryMissingRecordsViewModel target = Target();
        var started = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        bool hostCurrent = true;
        var comparison = new RecordingComparisonService(
            request => new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Unverifiable,
                request.AssetId,
                null,
                null,
                null,
                null,
                request.CandidatePath,
                LibraryMissingCandidateComparisonErrorCodes.RecordChanged))
        {
            Started = started,
            Release = release
        };
        var coordinator = new LibraryMissingRecordComparisonCoordinator(
            comparison,
            new FixedFilePicker("candidate.png"),
            Strings());

        Task operation = coordinator.CompareSelectedAsync(
            target,
            () => hostCurrent,
            TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        hostCurrent = false;
        release.TrySetResult(true);
        await operation;

        Assert.Equal(1, comparison.Calls);
        Assert.Equal(string.Empty, target.CandidateComparisonText);
        Assert.Equal(
            Visibility.Collapsed,
            target.CandidateComparisonVisibility);
    }

    private static LibraryMissingRecordsViewModel Target(
        string filename = "expected.png")
    {
        var target = new LibraryMissingRecordsViewModel(Strings());
        target.Apply(new LibraryMissingRecordListDto(
            @"C:\library",
            1,
            [
                new LibraryMissingRecordDto(
                    Guid.Parse("33333333-3333-3333-3333-333333333333"),
                    filename,
                    "Expected",
                    filename,
                    9,
                    DateTimeOffset.Parse("2026-11-24T12:00:00Z"),
                    ExpectedLifecycleVersion: 4)
            ]));
        target.SelectedItem = target.Items[0];
        return target;
    }

    private static IUiStringProvider Strings() =>
        UiStringTestData.FromResources(
            "en-US",
            UiTextKey.LibraryMissingRecordsCount,
            UiTextKey.LibraryMissingRecordAccessibleName,
            UiTextKey.LibraryMissingRecordChooseCandidateTitle,
            UiTextKey.LibraryMissingRecordCandidateChecking,
            UiTextKey.LibraryMissingRecordCandidateCancelled,
            UiTextKey.LibraryMissingRecordCandidateMatch,
            UiTextKey.LibraryMissingRecordCandidateMismatch,
            UiTextKey.LibraryMissingRecordCandidateUnverifiable,
            UiTextKey.LibraryMissingRecordCandidateExpectedFormat,
            UiTextKey.LibraryMissingRecordCandidateActualFormat,
            UiTextKey.LibraryMissingRecordCandidatePathFormat,
            UiTextKey.LibraryMissingRecordCandidateReasonFormat,
            UiTextKey.LibraryMissingReassociateProposalFormat);

    private sealed class FixedFilePicker(string? path) : IFilePathPicker
    {
        public IReadOnlyList<string> Extensions { get; private set; } = [];

        public Task<string?> PickFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken)
        {
            _ = title;
            cancellationToken.ThrowIfCancellationRequested();
            Extensions = extensions.ToArray();
            return Task.FromResult(path);
        }
    }

    private sealed class RecordingComparisonService(
        Func<
            LibraryMissingRecordComparisonRequest,
            LibraryMissingRecordComparisonResult> result)
        : ILibraryMissingRecordComparisonService
    {
        public int Calls { get; private set; }

        public TaskCompletionSource<bool>? Started { get; init; }

        public TaskCompletionSource<bool>? Release { get; init; }

        public async Task<LibraryMissingRecordComparisonResult> CompareAsync(
            LibraryMissingRecordComparisonRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Started?.TrySetResult(true);
            if (Release is not null)
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            return result(request);
        }
    }
}
