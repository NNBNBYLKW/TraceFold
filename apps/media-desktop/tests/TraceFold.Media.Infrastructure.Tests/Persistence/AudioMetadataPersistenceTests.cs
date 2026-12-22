using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class AudioMetadataPersistenceTests
{
    [Fact]
    public async Task Metadata_is_bound_to_asset_and_guarded_by_metadata_version()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await database.SeedFormalAssetAsync(
            "track.flac",
            "Track",
            metadataVersion: 7,
            mediaKind: TraceFold.Media.Application.Intake.MediaKind.Audio);
        var store = new EfAudioMetadataStore(database.CreateContextFactory());
        var metadata = new AudioTechnicalMetadata(
            new("Album", AudioMetadataOrigin.FfprobeFormatTags),
            new("Album Artist", AudioMetadataOrigin.FfprobeFormatTags),
            new("Artist", AudioMetadataOrigin.FfprobeStreamTags),
            new("3/12", AudioMetadataOrigin.FfprobeStreamTags),
            new("1/2", AudioMetadataOrigin.FfprobeStreamTags),
            new("2024", AudioMetadataOrigin.FfprobeFormatTags),
            TimeSpan.FromSeconds(61),
            900_000,
            "flac",
            44_100,
            2);

        Assert.Equal(
            AudioMetadataSaveStatus.MetadataVersionConflict,
            await store.SaveAsync(
                assetId,
                6,
                metadata,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            AudioMetadataSaveStatus.Saved,
            await store.SaveAsync(
                assetId,
                7,
                metadata,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            AudioMetadataSaveStatus.MetadataVersionConflict,
            await store.SaveAsync(
                assetId,
                7,
                metadata with { Album = null },
                TestContext.Current.CancellationToken));

        AudioTechnicalMetadata loaded = Assert.IsType<AudioTechnicalMetadata>(
            await store.LoadAsync(
                assetId,
                TestContext.Current.CancellationToken));
        Assert.Equal("Album", loaded.Album?.Value);
        Assert.Equal(AudioMetadataOrigin.FfprobeFormatTags, loaded.Album?.Origin);
        Assert.Equal(900_000, loaded.Bitrate);
        Assert.Equal("flac", loaded.CodecName);
    }

    [Fact]
    public async Task Missing_asset_is_not_created_or_inferred()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfAudioMetadataStore(database.CreateContextFactory());
        var metadata = new AudioTechnicalMetadata(
            null,
            null,
            null,
            null,
            null,
            null,
            TimeSpan.FromSeconds(1),
            null,
            "mp3",
            null,
            null);

        Assert.Equal(
            AudioMetadataSaveStatus.AssetMissing,
            await store.SaveAsync(
                Guid.NewGuid(),
                0,
                metadata,
                TestContext.Current.CancellationToken));

        Guid imageId = await database.SeedFormalAssetAsync(
            "image.jpg",
            "Image",
            metadataVersion: 4,
            mediaKind: TraceFold.Media.Application.Intake.MediaKind.Image);
        Assert.Equal(
            AudioMetadataSaveStatus.MediaKindMismatch,
            await store.SaveAsync(
                imageId,
                4,
                metadata,
                TestContext.Current.CancellationToken));
    }
}
