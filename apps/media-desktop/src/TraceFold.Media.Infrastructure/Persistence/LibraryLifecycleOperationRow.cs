namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class LibraryLifecycleOperationRow
{
    public Guid OperationId { get; set; }

    public Guid AssetId { get; set; }

    public int PayloadVersion { get; set; } = 1;

    public required string IntentJson { get; set; }

    public required string ResultJson { get; set; }

    public DateTimeOffset RecordedAtUtc { get; set; }
}
