using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfAudioMetadataStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory) : IAudioMetadataStore
{
    public async Task<AudioTechnicalMetadata?> LoadAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(assetId));
        }
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        TraceFold.Media.Application.Intake.MediaKind? mediaKind = await context
            .MediaAssets
            .Where(item => item.Id == assetId)
            .Select(item => (TraceFold.Media.Application.Intake.MediaKind?)
                item.MediaKind)
            .SingleOrDefaultAsync(cancellationToken);
        if (mediaKind != TraceFold.Media.Application.Intake.MediaKind.Audio)
        {
            return null;
        }

        AudioMetadataRow? row = await context.AudioMetadata
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.MediaAssetId == assetId,
                cancellationToken);
        return row is null ? null : ToMetadata(row);
    }

    public async Task<AudioMetadataSaveStatus> SaveAsync(
        Guid assetId,
        long expectedMetadataVersion,
        AudioTechnicalMetadata metadata,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(assetId));
        }
        if (expectedMetadataVersion < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedMetadataVersion));
        }
        ArgumentNullException.ThrowIfNull(metadata);

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        int changed = await context.MediaAssets
            .Where(item => item.Id == assetId
                && item.MetadataVersion == expectedMetadataVersion
                && item.MediaKind
                    == TraceFold.Media.Application.Intake.MediaKind.Audio)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    item => item.MetadataVersion,
                    item => item.MetadataVersion + 1),
                cancellationToken);
        if (changed == 0)
        {
            MediaAssetRow? existing = await context.MediaAssets
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.Id == assetId,
                    cancellationToken);
            return existing is null
                ? AudioMetadataSaveStatus.AssetMissing
                : existing.MediaKind
                    != TraceFold.Media.Application.Intake.MediaKind.Audio
                    ? AudioMetadataSaveStatus.MediaKindMismatch
                    : AudioMetadataSaveStatus.MetadataVersionConflict;
        }

        AudioMetadataRow? row = await context.AudioMetadata
            .SingleOrDefaultAsync(
                item => item.MediaAssetId == assetId,
                cancellationToken);
        if (row is null)
        {
            row = new AudioMetadataRow { MediaAssetId = assetId };
            context.AudioMetadata.Add(row);
        }

        row.Album = metadata.Album?.Value;
        row.AlbumOrigin = metadata.Album?.Origin ?? AudioMetadataOrigin.Unknown;
        row.AlbumArtist = metadata.AlbumArtist?.Value;
        row.AlbumArtistOrigin =
            metadata.AlbumArtist?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Artist = metadata.Artist?.Value;
        row.ArtistOrigin = metadata.Artist?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Track = metadata.Track?.Value;
        row.TrackOrigin = metadata.Track?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Disc = metadata.Disc?.Value;
        row.DiscOrigin = metadata.Disc?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Year = metadata.Year?.Value;
        row.YearOrigin = metadata.Year?.Origin ?? AudioMetadataOrigin.Unknown;
        AudioTagMetadata? title = ValidTitle(metadata.Title);
        row.Title = title?.Value;
        row.TitleOrigin = title?.Origin ?? AudioMetadataOrigin.Unknown;
        row.DurationTicks = metadata.Duration?.Ticks;
        row.Bitrate = metadata.Bitrate;
        row.CodecName = metadata.CodecName;
        row.SampleRate = metadata.SampleRate;
        row.Channels = metadata.Channels;
        row.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AudioMetadataSaveStatus.Saved;
    }

    private static AudioTechnicalMetadata ToMetadata(AudioMetadataRow row) =>
        new(
            ToTag(row.Album, row.AlbumOrigin),
            ToTag(row.AlbumArtist, row.AlbumArtistOrigin),
            ToTag(row.Artist, row.ArtistOrigin),
            ToTag(row.Track, row.TrackOrigin),
            ToTag(row.Disc, row.DiscOrigin),
            ToTag(row.Year, row.YearOrigin),
            row.DurationTicks is long durationTicks
                ? TimeSpan.FromTicks(durationTicks)
                : null,
            row.Bitrate,
            row.CodecName,
            row.SampleRate,
            row.Channels,
            ToTitleTag(row.Title, row.TitleOrigin));

    private static AudioTagMetadata? ToTag(
        string? value,
        AudioMetadataOrigin origin) =>
        string.IsNullOrWhiteSpace(value)
            || origin == AudioMetadataOrigin.Unknown
                ? null
                : new AudioTagMetadata(value, origin);

    private static AudioTagMetadata? ToTitleTag(
        string? value,
        AudioMetadataOrigin origin) =>
        AudioTagMetadata.CreateTitle(value, origin);

    private static AudioTagMetadata? ValidTitle(
        AudioTagMetadata? title) =>
        title is not null
        && AudioTagMetadata.IsValidTitleValue(title.Value)
        && title.Origin is (
            AudioMetadataOrigin.FfprobeStreamTags
            or AudioMetadataOrigin.FfprobeFormatTags)
                ? title
                : null;
}
