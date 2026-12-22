namespace TraceFold.Media.Application.Reading;

public static class EBookReadingProgressQueryLimits
{
    public const int DefaultPageSize = 25;
    public const int MaximumPageSize = 100;
}

public sealed record EBookReadingProgressListItem(
    Guid AssetId,
    string DisplayName,
    string FileName,
    long MetadataVersion,
    EBookFormat Format,
    long SourceLength,
    string SourceSha256,
    int PositionIndex0,
    int PositionCount,
    DateTimeOffset ProgressSavedAtUtc);

public sealed record EBookReadingProgressListPage(
    IReadOnlyList<EBookReadingProgressListItem> Items,
    bool HasMore);

public interface IEBookReadingProgressQuery
{
    Task<EBookReadingProgressListPage> QueryAsync(
        int offset,
        int pageSize,
        string? searchText,
        CancellationToken cancellationToken);

    Task<EBookReadingProgressListItem?> FindCurrentAsync(
        Guid assetId,
        CancellationToken cancellationToken);
}
