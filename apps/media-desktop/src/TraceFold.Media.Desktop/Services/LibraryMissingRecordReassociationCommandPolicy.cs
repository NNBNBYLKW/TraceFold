using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Services;

internal enum LibraryMissingReassociationFailureKind
{
    Rejected,
    CommitUnknown,
    ReassociatedRefreshFailed
}

internal static class LibraryMissingRecordReassociationCommandPolicy
{
    internal static bool IsCurrent(
        LibraryMissingReassociationProposal expectedProposal,
        LibraryMissingReassociationProposal? currentProposal,
        LibraryMissingRecordViewModel expectedSelection,
        LibraryMissingRecordViewModel? currentSelection,
        long expectedSelectionGeneration,
        long currentSelectionGeneration,
        string expectedLibraryDirectory,
        string? currentLibraryDirectory,
        bool pageSessionActive,
        bool mediaHostAccepting,
        bool cancellationRequested) =>
        !cancellationRequested
        && pageSessionActive
        && mediaHostAccepting
        && ReferenceEquals(expectedProposal, currentProposal)
        && ReferenceEquals(expectedSelection, currentSelection)
        && expectedSelectionGeneration == currentSelectionGeneration
        && StringComparer.OrdinalIgnoreCase.Equals(
            expectedLibraryDirectory,
            currentLibraryDirectory);

    internal static LibraryMissingReassociationFailureKind
        ClassifyFailure(
            bool committed,
            LibraryMissingReassociationStatus? status) =>
        committed
            ? LibraryMissingReassociationFailureKind
                .ReassociatedRefreshFailed
            : status == LibraryMissingReassociationStatus.CommitUnknown
                ? LibraryMissingReassociationFailureKind.CommitUnknown
                : LibraryMissingReassociationFailureKind.Rejected;
}
