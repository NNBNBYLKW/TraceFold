namespace TraceFold.Media.Application.Comics;

public static class ComicReadingProgressQueryLimits
{
    public const int DefaultPageSize = 25;
    public const int MaximumPageSize = 100;
}

public sealed record ComicReadingProgressListItem(
    Guid AssetId,
    string DisplayName,
    string FileName,
    ComicSourceKind SourceKind,
    Guid SourceVersionId,
    string SourceSha256,
    Guid CurrentPageId,
    int PageNumber,
    int PageCount,
    long OrderVersion,
    long ProgressVersion,
    DateTimeOffset ProgressSavedAtUtc);

public sealed record ComicReadingProgressListPage(
    IReadOnlyList<ComicReadingProgressListItem> Items,
    bool HasMore);

/// <summary>
/// Read-only live metadata pages. This interface never opens a comic reader.
/// </summary>
public interface IComicReadingProgressQuery
{
    Task<ComicReadingProgressListPage> QueryAsync(
        int offset,
        int pageSize,
        string? searchText,
        CancellationToken cancellationToken);

    Task<ComicReadingProgressListItem?> FindCurrentAsync(
        Guid assetId,
        CancellationToken cancellationToken);
}
