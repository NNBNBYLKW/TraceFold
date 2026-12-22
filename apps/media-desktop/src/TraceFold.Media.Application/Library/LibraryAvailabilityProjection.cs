using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Application.Library;

internal static class LibraryAvailabilityProjection
{
    public static async Task<IReadOnlyList<LibraryAssetDto>> AnnotateAsync(
        IReadOnlyList<LibraryAssetDto> cards,
        IDirectorySettingsStore settingsStore,
        ILibraryAvailabilityProbe availabilityProbe,
        ILibraryStorageRootProvider? storageRoots,
        CancellationToken cancellationToken)
    {
        if (cards.Count == 0)
            return [];

        var result = new LibraryAssetDto[cards.Count];
        var indexed = cards
            .Select((card, index) => (Card: card, Index: index))
            .ToArray();
        foreach (var item in indexed.Where(item => !ValidRole(item.Card)))
        {
            result[item.Index] = item.Card with
            {
                Availability = LibraryAssetAvailability.InvalidPath
            };
        }
        foreach (var group in indexed
                     .Where(item => ValidRole(item.Card))
                     .GroupBy(item => item.Card.StorageRoot))
        {
            var items = group.ToArray();
            string? rootDirectory = group.Key switch
            {
                LibraryStorageRoot.Library =>
                    (await settingsStore.LoadAsync(cancellationToken))
                    ?.LibraryDirectory,
                LibraryStorageRoot.Software when storageRoots is not null =>
                    await storageRoots.GetRootDirectoryAsync(
                        group.Key,
                        cancellationToken),
                _ => null
            };
            LibraryAvailabilityEntry[] entries = items
                .Select(item => new LibraryAvailabilityEntry(
                    item.Card.RelativePath ?? string.Empty,
                    item.Card.EntryKind,
                    group.Key,
                    item.Card.Id))
                .ToArray();
            IReadOnlyList<LibraryAssetAvailability> states =
                string.IsNullOrWhiteSpace(rootDirectory)
                    ? []
                    : await availabilityProbe.ProbeStorageRootAsync(
                        rootDirectory,
                        group.Key,
                        entries,
                        cancellationToken);
            for (int index = 0; index < items.Length; index++)
            {
                LibraryAssetDto card = items[index].Card;
                result[items[index].Index] = card with
                {
                    Availability = index < states.Count
                        ? states[index]
                        : LibraryAssetAvailability.Unknown
                };
            }
        }
        return result;
    }

    private static bool ValidRole(LibraryAssetDto card) =>
        card.StorageRoot == LibraryStorageRoot.Library
            ? (card.EntryKind is LibraryAssetEntryKind.File
                    or LibraryAssetEntryKind.ImageDirectory)
                && card.MediaKind != Intake.MediaKind.Software
            : card.StorageRoot == LibraryStorageRoot.Software
                && card.EntryKind
                    == LibraryAssetEntryKind.SoftwarePackage
                && card.MediaKind == Intake.MediaKind.Software;
}
