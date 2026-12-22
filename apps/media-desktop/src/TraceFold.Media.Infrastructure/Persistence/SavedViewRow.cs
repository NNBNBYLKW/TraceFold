namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SavedViewRow
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public long Version { get; set; }

    public int DefinitionVersion { get; set; }

    public required string DefinitionJson { get; set; }
}
