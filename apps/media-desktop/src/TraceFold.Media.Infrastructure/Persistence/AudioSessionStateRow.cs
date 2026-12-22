namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class AudioSessionStateRow
{
    public int Id { get; set; }

    public long Revision { get; set; }

    public required string PayloadJson { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
