using TraceFold.Media.Application.Software;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SoftwarePackageEntryRow
{
    public Guid AssetId { get; set; }
    public int RawOrdinal { get; set; }
    public required string RelativePath { get; set; }
    public required string CollisionKey { get; set; }
    public SoftwareEntryKind Kind { get; set; }
    public long Length { get; set; }
    public string? Sha256 { get; set; }
    public SoftwarePackageRow SoftwarePackage { get; set; } = null!;
}
