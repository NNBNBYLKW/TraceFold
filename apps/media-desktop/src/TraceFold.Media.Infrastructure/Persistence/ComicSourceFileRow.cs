namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicSourceFileRow
{
    public Guid SourceVersionId { get; set; }

    public ComicSourceVersionRow SourceVersion { get; set; } = null!;

    public required string RelativePath { get; set; }

    public long Length { get; set; }

    public required string Sha256 { get; set; }
}
