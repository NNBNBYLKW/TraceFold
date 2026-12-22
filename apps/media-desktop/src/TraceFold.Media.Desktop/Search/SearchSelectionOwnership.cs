namespace TraceFold.Media.Desktop.Search;

internal static class SearchSelectionOwnership
{
    public static bool StillOwns(
        long capturedGeneration,
        long currentGeneration,
        Guid expectedId,
        Guid? selectedId,
        Guid? singleSelectionId) =>
        capturedGeneration == currentGeneration
        && selectedId == expectedId
        && singleSelectionId == expectedId;
}
