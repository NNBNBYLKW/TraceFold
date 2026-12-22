namespace TraceFold.Media.Application.Library;

internal static class LibraryFavoriteQueryValidation
{
    public static void Validate(
        IReadOnlyList<LibraryAssetDto> cards,
        LibraryFavoriteFilter filter)
    {
        if (filter == LibraryFavoriteFilter.OnlyFavorites)
        {
            if (cards.Any(card =>
                    !IsValidObservation(card)
                    || card.IsFavorite != true
                    || card.FavoriteVersion is not > 0))
            {
                throw new InvalidOperationException(
                    "library.favorite_query_binding_mismatch");
            }
        }
        else if (cards.Any(card => !IsValidObservation(card)))
        {
            throw new InvalidOperationException(
                "library.favorite_query_binding_mismatch");
        }
    }

    public static bool IsValidObservation(LibraryAssetDto card) =>
        (card.IsFavorite, card.FavoriteVersion) switch
        {
            (null, null) => true,
            (true, > 0) => true,
            (false, >= 0) => true,
            _ => false
        };
}
