using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class AudioMetadataRow
{
    public Guid MediaAssetId { get; set; }

    public MediaAssetRow MediaAsset { get; set; } = null!;

    public string? Album { get; set; }

    public AudioMetadataOrigin AlbumOrigin { get; set; }

    public string? AlbumArtist { get; set; }

    public AudioMetadataOrigin AlbumArtistOrigin { get; set; }

    public string? Artist { get; set; }

    public AudioMetadataOrigin ArtistOrigin { get; set; }

    public string? Track { get; set; }

    public AudioMetadataOrigin TrackOrigin { get; set; }

    public string? Disc { get; set; }

    public AudioMetadataOrigin DiscOrigin { get; set; }

    public string? Year { get; set; }

    public AudioMetadataOrigin YearOrigin { get; set; }

    public string? Title { get; set; }

    public AudioMetadataOrigin TitleOrigin { get; set; }

    public long? DurationTicks { get; set; }

    public long? Bitrate { get; set; }

    public string? CodecName { get; set; }

    public int? SampleRate { get; set; }

    public int? Channels { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
