namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicSourceVersionRow
{
    public Guid Id { get; set; }

    public Guid ComicAssetId { get; set; }

    public ComicVolumeRow ComicVolume { get; set; } = null!;

    public required string SourceSha256 { get; set; }

    public long SourceLength { get; set; }

    public string SourceKind { get; set; } = "CbzArchive";

    public int ManifestVersion { get; set; }

    public long OrderVersion { get; set; }

    public long HistoryVersion { get; set; }

    public Guid? CurrentOrderSnapshotId { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? RetiredAtUtc { get; set; }

    public ICollection<ComicPageRow> Pages { get; } = [];

    public ICollection<ComicSourceFileRow> SourceFiles { get; } = [];

    public ICollection<ComicSourceDirectoryRow> SourceDirectories { get; } = [];

    public ICollection<ComicOrderSnapshotRow> OrderSnapshots { get; } = [];

    public ComicReadingProgressRow? Progress { get; set; }

    public ICollection<ComicBookmarkRow> Bookmarks { get; } = [];
}
