using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class EBookBookmarkRow
{
    public Guid Id { get; set; }

    public Guid AssetId { get; set; }

    public long SourceLength { get; set; }

    public required string SourceSha256 { get; set; }

    public EBookFormat Format { get; set; }

    public int PositionIndex0 { get; set; }

    public int PositionCount { get; set; }

    public int? SelectionStart0 { get; set; }

    public int? SelectionLength { get; set; }

    public string? SelectionDigest { get; set; }

    public required string Label { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public long CreatedAtUtcTicks { get; set; }
}
