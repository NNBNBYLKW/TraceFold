namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicPageRow
{
    public Guid Id { get; set; }

    public Guid SourceVersionId { get; set; }

    public ComicSourceVersionRow SourceVersion { get; set; } = null!;

    /// <summary>Legacy CBZ member index retained for the existing engine bridge.</summary>
    public int EntryIndex { get; set; }

    /// <summary>Source-relative path. ZIP name or directory page path by source kind.</summary>
    public required string EntryName { get; set; }

    public int SourceOrder { get; set; }

    public int DisplayOrder { get; set; }

    public required string ImageFormat { get; set; }

    public long Length { get; set; }

    /// <summary>Legacy CBZ compressed length retained for the existing engine bridge.</summary>
    public long CompressedLength { get; set; }

    /// <summary>Legacy CBZ CRC32 retained for the existing engine bridge.</summary>
    public long Crc32 { get; set; }

    /// <summary>ZIP member index for CBZ pages; null for directory pages.</summary>
    public int? ArchiveEntryIndex { get; set; }

    /// <summary>ZIP compressed length for CBZ pages; null for directory pages.</summary>
    public long? ArchiveCompressedLength { get; set; }

    /// <summary>ZIP CRC32 for CBZ pages; null for directory pages.</summary>
    public long? ArchiveCrc32 { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public string? ContentSha256 { get; set; }

    public string? SourceTimeOrigin { get; set; }

    public DateTime? SourceWallTime { get; set; }

    public DateTimeOffset? SourceUtcInstant { get; set; }

    public string? SourceTimeQuality { get; set; }

    public string? SourceTimeZoneConfidence { get; set; }

    public int? SourceTimeResolutionSeconds { get; set; }
}
