using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class MediaAssetRow
{
    public Guid Id { get; set; }

    public MediaKind MediaKind { get; set; }

    public required string ActualFilename { get; set; }

    public required string RelativePath { get; set; }

    public required string NormalizedRelativePath { get; set; }

    public LibraryStorageRoot StorageRoot { get; set; } =
        LibraryStorageRoot.Library;

    public string? DisplayName { get; set; }

    public long Size { get; set; }

    public required string Sha256 { get; set; }

    public Guid? SeriesId { get; set; }

    public TaxonomyTermRow? Series { get; set; }

    public long MetadataVersion { get; set; }

    public LibraryLifecycleState LifecycleState { get; set; } =
        LibraryLifecycleState.Active;

    public long LifecycleVersion { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public ICollection<MediaAssetAuthorRow> Authors { get; } = [];

    public ICollection<MediaAssetTagRow> Tags { get; } = [];

    public AudioMetadataRow? AudioMetadata { get; set; }

    public SoftwarePackageRow? SoftwarePackage { get; set; }
}
