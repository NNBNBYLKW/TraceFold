namespace TraceFold.Media.Application.Metadata;

/// <summary>Identifies where an embedded audio tag was actually observed.</summary>
public enum AudioMetadataOrigin
{
    Unknown,
    FfprobeStreamTags,
    FfprobeFormatTags
}

/// <summary>
/// A non-empty embedded tag value. Missing metadata is represented by a null
/// property; this type never turns Unknown into an empty or guessed value.
/// </summary>
public sealed record AudioTagMetadata
{
    public const int MaximumTitleLength = 2048;

    public AudioTagMetadata(string value, AudioMetadataOrigin origin)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Enum.IsDefined(origin)
            || origin is AudioMetadataOrigin.Unknown)
        {
            throw new ArgumentException("A known non-empty audio tag is required.");
        }

        Value = value.Trim();
        Origin = origin;
    }

    public string Value { get; }

    public AudioMetadataOrigin Origin { get; }

    public static AudioTagMetadata? CreateTitle(
        string? value,
        AudioMetadataOrigin origin)
    {
        if (string.IsNullOrWhiteSpace(value)
            || origin is AudioMetadataOrigin.Unknown)
        {
            return null;
        }
        string trimmed = value.Trim();
        return IsValidTitleValue(trimmed)
            ? new AudioTagMetadata(trimmed, origin)
            : null;
    }

    public static bool IsValidTitleValue(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaximumTitleLength
        && !value.Contains('\0')
        && IsWellFormedUtf16(value);

    private static bool IsWellFormedUtf16(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length
                    || !char.IsLowSurrogate(value[index + 1]))
                {
                    return false;
                }
                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Actual tags and measurements reported by ffprobe for the first audio stream.
/// Embedding/file/user metadata layers remain separate and are not invented here.
/// </summary>
public sealed record AudioTechnicalMetadata(
    AudioTagMetadata? Album,
    AudioTagMetadata? AlbumArtist,
    AudioTagMetadata? Artist,
    AudioTagMetadata? Track,
    AudioTagMetadata? Disc,
    AudioTagMetadata? Year,
    TimeSpan? Duration,
    long? Bitrate,
    string? CodecName,
    int? SampleRate,
    int? Channels,
    AudioTagMetadata? Title = null);

public enum AudioMetadataSaveStatus
{
    Saved,
    AssetMissing,
    MediaKindMismatch,
    MetadataVersionConflict
}

/// <summary>
/// Technical metadata is attached only to an existing selected-library asset.
/// The caller supplies no path or database identity; the composed context owns
/// the selected DB, and the expected version prevents overwriting newer metadata.
/// </summary>
public interface IAudioMetadataStore
{
    Task<AudioTechnicalMetadata?> LoadAsync(
        Guid assetId,
        CancellationToken cancellationToken);

    Task<AudioMetadataSaveStatus> SaveAsync(
        Guid assetId,
        long expectedMetadataVersion,
        AudioTechnicalMetadata metadata,
        CancellationToken cancellationToken);
}
