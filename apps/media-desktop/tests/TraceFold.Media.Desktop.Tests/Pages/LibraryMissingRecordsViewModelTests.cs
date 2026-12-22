using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibraryMissingRecordsViewModelTests
{
    [Fact]
    public void Apply_preserves_selection_and_reuses_unchanged_rows()
    {
        LibraryMissingRecordListDto result = Result(Record("first.jpg"));
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(result);
        LibraryMissingRecordViewModel original = Assert.Single(viewModel.Items);
        viewModel.SelectedItem = original;

        viewModel.Apply(result);

        Assert.Same(original, Assert.Single(viewModel.Items));
        Assert.Same(original, viewModel.SelectedItem);
        Assert.True(viewModel.CanRemove);
        Assert.Equal("Missing files (1)", viewModel.CountText);
        Assert.Equal(
            "Missing library file first.jpg; actual file first.jpg",
            original.AccessibleName);
    }

    [Fact]
    public void Removed_selection_is_cleared_when_the_refreshed_result_is_empty()
    {
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(Result(Record("first.jpg")));
        viewModel.SelectedItem = viewModel.Items[0];

        viewModel.Apply(new LibraryMissingRecordListDto("C:\\library", 0, []));

        Assert.Empty(viewModel.Items);
        Assert.Null(viewModel.SelectedItem);
        Assert.False(viewModel.CanRemove);
        Assert.Equal("Missing files (0)", viewModel.CountText);
    }

    [Fact]
    public void Selection_does_not_change_when_only_expected_root_changes()
    {
        LibraryMissingRecordDto record = Record("first.jpg");
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(Result(record));
        LibraryMissingRecordViewModel original = viewModel.Items[0];
        viewModel.SelectedItem = original;

        viewModel.Apply(result: new LibraryMissingRecordListDto(
            "D:\\library",
            1,
            [record]));

        Assert.Same(original, viewModel.Items[0]);
        Assert.Same(original, viewModel.SelectedItem);
        Assert.Equal("D:\\library", viewModel.ExpectedLibraryDirectory);
    }

    [Fact]
    public void Apply_replaces_selection_when_lifecycle_changes_without_other_changes()
    {
        LibraryMissingRecordDto first = Record("first.jpg");
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(Result(first));
        LibraryMissingRecordViewModel original = viewModel.Items[0];
        viewModel.SelectedItem = original;
        LibraryMissingRecordDto current = first with
        {
            ExpectedLifecycleVersion = 3
        };

        viewModel.Apply(Result(current));

        LibraryMissingRecordViewModel refreshed = Assert.Single(viewModel.Items);
        Assert.NotSame(original, refreshed);
        Assert.Same(refreshed, viewModel.SelectedItem);
        Assert.Equal(1L, original.ExpectedLifecycleVersion);
        Assert.Equal(3L, refreshed.ExpectedLifecycleVersion);
        Assert.True(viewModel.CanRemove);
    }

    [Fact]
    public void Unknown_lifecycle_identity_cannot_be_removed()
    {
        LibraryMissingRecordDto unknown = Record("first.jpg") with
        {
            ExpectedLifecycleVersion = null
        };
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(Result(unknown));
        viewModel.SelectedItem = viewModel.Items[0];

        Assert.False(viewModel.CanRemove);
    }

    [Fact]
    public void Candidate_result_remains_visible_until_explicit_refresh()
    {
        LibraryMissingRecordListDto result = Result(Record("first.jpg"));
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(result);
        LibraryMissingRecordViewModel selected = Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;
        viewModel.BeginCandidateComparison();
        viewModel.ApplyCandidateComparison(
            new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Mismatch,
                selected.AssetId,
                68,
                new string('A', 64),
                68,
                new string('B', 64),
                @"C:\candidates\first.jpg",
                ErrorCode: null));

        Assert.Contains(
            "differs from the stored length or SHA-256",
            viewModel.CandidateComparisonText,
            StringComparison.Ordinal);
        Assert.Equal(
            Visibility.Visible,
            viewModel.CandidateComparisonVisibility);
        Assert.Same(selected, viewModel.SelectedItem);

        viewModel.Apply(result);

        Assert.Equal(string.Empty, viewModel.CandidateComparisonText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.CandidateComparisonVisibility);
        Assert.Same(selected, viewModel.SelectedItem);
    }

    [Fact]
    public void Eligible_match_exposes_exact_old_and_new_paths_for_confirmation()
    {
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(Result(Record("missing.png")));
        LibraryMissingRecordViewModel selected =
            Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;
        viewModel.BeginCandidateComparison();
        const string canonicalCandidatePath =
            @"\\?\Volume{11111111-2222-3333-4444-555555555555}\actual.png";

        viewModel.ApplyCandidateComparison(
            new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Match,
                selected.AssetId,
                68,
                new string('A', 64),
                68,
                new string('A', 64),
                canonicalCandidatePath,
                ErrorCode: null,
                CandidateRelativePath: "actual.png",
                ReassociationEligible: true));

        Assert.Equal(
            Visibility.Visible,
            viewModel.ReassociationVisibility);
        Assert.True(viewModel.CanConfirmReassociation);
        Assert.Equal(
            "Reassociate missing.png to actual.png.",
            viewModel.ReassociationText);
        LibraryMissingReassociationProposal proposal =
            Assert.IsType<LibraryMissingReassociationProposal>(
                viewModel.ReassociationProposal);
        Assert.Equal("missing.png", proposal.ExpectedRelativePath);
        Assert.Equal("actual.png", proposal.TargetRelativePath);
        Assert.Equal(canonicalCandidatePath, proposal.CandidatePath);
    }

    [Fact]
    public void Match_outside_root_keeps_comparison_visible_but_cannot_reassociate()
    {
        LibraryMissingRecordsViewModel viewModel = CreateViewModel();
        viewModel.Apply(Result(Record("missing.png")));
        LibraryMissingRecordViewModel selected =
            Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;
        viewModel.BeginCandidateComparison();

        viewModel.ApplyCandidateComparison(
            new LibraryMissingRecordComparisonResult(
                LibraryMissingCandidateComparisonStatus.Match,
                selected.AssetId,
                68,
                new string('A', 64),
                68,
                new string('A', 64),
                @"T:\outside\actual.png",
                ErrorCode: null,
                CandidateRelativePath: null,
                ReassociationEligible: false,
                ReassociationErrorCode:
                    LibraryMissingReassociationErrorCodes
                        .TargetOutsideRoot));

        Assert.Equal(
            Visibility.Visible,
            viewModel.CandidateComparisonVisibility);
        Assert.Contains(
            "outside this library's root",
            viewModel.CandidateComparisonText,
            StringComparison.Ordinal);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReassociationVisibility);
        Assert.False(viewModel.CanConfirmReassociation);
        Assert.Null(viewModel.ReassociationProposal);
    }

    private static LibraryMissingRecordListDto Result(
        params LibraryMissingRecordDto[] records) =>
        new("C:\\library", records.Length, records);

    private static LibraryMissingRecordsViewModel CreateViewModel() =>
        new(new InMemoryUiStringProvider(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UiTextKey.LibraryMissingRecordsCount] = "Missing files ({0})",
                [UiTextKey.LibraryMissingRecordAccessibleName] =
                    "Missing library file {0}; actual file {1}",
                [UiTextKey.LibraryMissingRecordCandidateChecking] =
                    "Checking the selected candidate...",
                [UiTextKey.LibraryMissingRecordCandidateMatch] =
                    "The selected file matches the stored length and SHA-256 at read time.",
                [UiTextKey.LibraryMissingRecordCandidateMismatch] =
                    "The selected file differs from the stored length or SHA-256 at read time.",
                [UiTextKey.LibraryMissingRecordCandidateUnverifiable] =
                    "The candidate could not be verified.",
                [UiTextKey.LibraryMissingRecordCandidateExpectedFormat] =
                    "Stored: {0:N0} bytes; SHA-256 {1}",
                [UiTextKey.LibraryMissingRecordCandidateActualFormat] =
                    "Selected file: {0:N0} bytes; SHA-256 {1}",
                [UiTextKey.LibraryMissingRecordCandidatePathFormat] =
                    "Selected file: {0}",
                [UiTextKey.LibraryMissingRecordCandidateReasonFormat] =
                    "Reason: {0}",
                [UiTextKey.LibraryMissingReassociateProposalFormat] =
                    "Reassociate {0} to {1}.",
                [UiTextKey.LibraryMissingReassociateOutsideRoot] =
                    "The selected file is outside this library's root.",
                [UiTextKey.LibraryMissingReassociateNestedPath] =
                    "The selected file is not a direct child.",
                [UiTextKey.LibraryMissingReassociateExtensionMismatch] =
                    "The selected file has a different extension.",
                [UiTextKey.LibraryMissingReassociateUnsupported] =
                    "The record is unsupported."
            }));

    private static LibraryMissingRecordDto Record(string filename) =>
        new(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            filename,
            filename,
            filename,
            1,
            DateTimeOffset.Parse("2026-08-24T10:00:00Z"),
            ExpectedLifecycleVersion: 1);
}
