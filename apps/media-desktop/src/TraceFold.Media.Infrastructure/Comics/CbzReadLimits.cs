namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>Per archive/session budgets; no IO or current-space state in construction.</summary>
public sealed record CbzReadLimits
{
    public int MaximumEntries { get; init; } = 4096;
    public long MaximumArchiveBytes { get; init; } = 512L * 1024 * 1024;
    public int MaximumCentralDirectoryBytes { get; init; } = 8 * 1024 * 1024;
    public int MaximumMemberNameBytes { get; init; } = 4096;
    public int MaximumPageBytes { get; init; } = 32 * 1024 * 1024;
    public long MaximumTotalUncompressedBytes { get; init; } = 1024L * 1024 * 1024;
    public int MaximumCompressionRatio { get; init; } = 200;
    public int MaximumPageHeaderBytes { get; init; } = 64 * 1024;
    public int MaximumTotalHeaderBytes { get; init; } = 16 * 1024 * 1024;
    public int MaximumDimension { get; init; } = 32768;
    public long MaximumPixels { get; init; } = 64L * 1024 * 1024;
    public int MaximumOpenPages { get; init; } = 2;
    public void Validate()
    {
        if (MaximumEntries is < 1 or > 65534 || MaximumArchiveBytes < 22
            || MaximumArchiveBytes > uint.MaxValue || MaximumCentralDirectoryBytes is < 46 or > 67108864
            || MaximumMemberNameBytes is < 1 or > 65535
            || MaximumPageBytes is < 33 or > 134217728 || MaximumTotalUncompressedBytes < MaximumPageBytes
            || MaximumCompressionRatio < 1 || MaximumPageHeaderBytes is < 33 or > 1048576
            || MaximumTotalHeaderBytes < MaximumPageHeaderBytes || MaximumDimension < 1
            || MaximumPixels < 1 || MaximumOpenPages is < 1 or > 16)
            throw new ArgumentException("comics.invalid_read_limits");
    }
}
