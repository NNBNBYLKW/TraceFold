namespace TraceFold.Media.Infrastructure.Comics;

public sealed record ComicDirectoryReadLimits
{
    public int MaximumMembers { get; init; } = 4096;
    public int MaximumDepth { get; init; } = 32;
    public int MaximumRelativePathBytes { get; init; } = 4096;
    public long MaximumTotalFileBytes { get; init; } = 1024L * 1024 * 1024;
    public int MaximumOtherFileBytes { get; init; } = 64 * 1024 * 1024;
    public int MaximumPageBytes { get; init; } = 32 * 1024 * 1024;
    public int MaximumHeaderBytes { get; init; } = 64 * 1024;
    public int MaximumTotalHeaderBytes { get; init; } = 16 * 1024 * 1024;
    public int MaximumDimension { get; init; } = 32768;
    public long MaximumPixels { get; init; } = 64L * 1024 * 1024;
    public int MaximumOpenPages { get; init; } = 2;
    internal CbzReadLimits ImageLimits() => new()
    {
        MaximumPageBytes = MaximumPageBytes, MaximumPageHeaderBytes = MaximumHeaderBytes,
        MaximumTotalHeaderBytes = MaximumTotalHeaderBytes, MaximumDimension = MaximumDimension,
        MaximumPixels = MaximumPixels, MaximumOpenPages = MaximumOpenPages
    };
    public void Validate()
    {
        if (MaximumMembers is < 1 or > 65534 || MaximumDepth is < 1 or > 128
            || MaximumRelativePathBytes is < 1 or > 65535 || MaximumOtherFileBytes < 0
            || MaximumTotalFileBytes < MaximumPageBytes) throw new ArgumentException("comics.invalid_directory_limits");
        ImageLimits().Validate();
    }
}
