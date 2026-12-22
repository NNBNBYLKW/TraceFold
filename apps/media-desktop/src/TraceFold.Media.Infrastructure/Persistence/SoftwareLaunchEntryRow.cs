namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SoftwareLaunchEntryRow
{
    public Guid AssetId { get; set; }
    public int Ordinal { get; set; }
    public required string RelativeFile { get; set; }
    public required string ArgumentsJson { get; set; }
    public required string RelativeWorkingDirectory { get; set; }
    public SoftwarePackageRow SoftwarePackage { get; set; } = null!;
}
