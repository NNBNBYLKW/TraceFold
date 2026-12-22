namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicSourceDirectoryRow
{
    public Guid SourceVersionId { get; set; }

    public ComicSourceVersionRow SourceVersion { get; set; } = null!;

    public required string RelativePath { get; set; }
}
