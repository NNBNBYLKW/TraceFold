namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class LibraryFavoriteRow
{
    public Guid AssetId { get; set; }

    public bool IsFavorite { get; set; }

    public long FavoriteVersion { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
