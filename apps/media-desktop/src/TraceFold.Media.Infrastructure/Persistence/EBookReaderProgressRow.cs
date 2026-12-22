using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class EBookReaderProgressRow
{
    public Guid Id { get; set; }
    public Guid AssetId { get; set; }
    public long SourceLength { get; set; }
    public string SourceSha256 { get; set; } = string.Empty;
    public EBookFormat Format { get; set; }
    public int PositionIndex0 { get; set; }
    public int PositionCount { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public long UpdatedAtUtcTicks { get; set; }
}
