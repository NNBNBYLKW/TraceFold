using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class LibraryMissingRecordReassociationCommandPolicyTests
{
    [Fact]
    public void Invalidated_proposal_or_generation_blocks_submission_after_dialog()
    {
        LibraryMissingRecordViewModel selection = Selection();
        LibraryMissingReassociationProposal expected = Proposal();
        LibraryMissingReassociationProposal replacement =
            expected with
            {
                TargetRelativePath = "different.png",
                CandidatePath = @"T:\library\different.png"
            };

        Assert.False(
            LibraryMissingRecordReassociationCommandPolicy.IsCurrent(
                expected,
                replacement,
                selection,
                selection,
                expectedSelectionGeneration: 4,
                currentSelectionGeneration: 4,
                expectedLibraryDirectory: @"T:\library",
                currentLibraryDirectory: @"T:\library",
                pageSessionActive: true,
                mediaHostAccepting: true,
                cancellationRequested: false));
        Assert.False(
            LibraryMissingRecordReassociationCommandPolicy.IsCurrent(
                expected,
                expected,
                selection,
                selection,
                expectedSelectionGeneration: 4,
                currentSelectionGeneration: 5,
                expectedLibraryDirectory: @"T:\library",
                currentLibraryDirectory: @"T:\library",
                pageSessionActive: true,
                mediaHostAccepting: true,
                cancellationRequested: false));
        Assert.False(
            LibraryMissingRecordReassociationCommandPolicy.IsCurrent(
                expected,
                expected,
                selection,
                selection,
                expectedSelectionGeneration: 4,
                currentSelectionGeneration: 4,
                expectedLibraryDirectory: @"T:\library",
                currentLibraryDirectory: @"T:\library",
                pageSessionActive: true,
                mediaHostAccepting: false,
                cancellationRequested: false));
    }

    [Fact]
    public void Failure_classification_prefers_committed_over_an_ordinary_result()
    {
        Assert.Equal(
            LibraryMissingReassociationFailureKind
                .ReassociatedRefreshFailed,
            LibraryMissingRecordReassociationCommandPolicy
                .ClassifyFailure(
                    committed: true,
                    status: LibraryMissingReassociationStatus
                        .Reassociated));
        Assert.Equal(
            LibraryMissingReassociationFailureKind.CommitUnknown,
            LibraryMissingRecordReassociationCommandPolicy
                .ClassifyFailure(
                    committed: false,
                    status: LibraryMissingReassociationStatus
                        .CommitUnknown));
        Assert.Equal(
            LibraryMissingReassociationFailureKind.Rejected,
            LibraryMissingRecordReassociationCommandPolicy
                .ClassifyFailure(
                    committed: false,
                    status:
                        LibraryMissingReassociationStatus.Rejected));
    }

    private static LibraryMissingReassociationProposal Proposal() =>
        new(
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            "missing.png",
            "Expected",
            @"T:\library",
            "missing.png",
            "expected.png",
            4,
            2,
            68,
            new string('A', 64),
            @"T:\library\expected.png");

    private static LibraryMissingRecordViewModel Selection() =>
        new(
            new LibraryMissingRecordDto(
                Guid.Parse(
                    "22222222-2222-2222-2222-222222222222"),
                "missing.png",
                "Expected",
                "missing.png",
                4,
                DateTimeOffset.Parse(
                    "2026-11-24T12:00:00Z"),
                ExpectedLifecycleVersion: 2),
            UiStringTestData.FromResources(
                "en-US",
                UiTextKey.LibraryMissingRecordAccessibleName));
}
