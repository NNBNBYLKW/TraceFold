using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Library;

public enum LibraryPageResultStatus
{
    Success,
    StaleCursor
}

public sealed record LibraryPageCursor(
    int Offset,
    string QueryDigest,
    string ReadScopeId);

/// <summary>
/// Cursor is bound to the canonical query digest and one opaque read-scope
/// service instance, not to a database snapshot.
/// Callers must discard it and restart at null after any library mutation,
/// activity notification, host/space change, filter/sort change, or uncertain
/// page transition.
/// </summary>
public sealed record LibraryPageRequest(
    LibraryQuery Query,
    LibraryPageCursor? Cursor,
    int PageSize);

public sealed record LibraryQueryBatch(
    IReadOnlyList<LibraryAssetDto> Items,
    bool HasMore,
    int NextOffset);

public sealed record LibraryPageResult(
    LibraryPageResultStatus Status,
    IReadOnlyList<LibraryAssetDto> Items,
    bool HasMore,
    LibraryPageCursor? NextCursor,
    string? ErrorCode)
{
    public static LibraryPageResult Stale() =>
        new(
            LibraryPageResultStatus.StaleCursor,
            [],
            false,
            null,
            "library.page_cursor_stale");
}

public sealed record LibraryPageWalkResult(
    IReadOnlyList<LibraryAssetDto> Items,
    int PageCount,
    IReadOnlyList<int> PageSizes);

public interface ILibraryPagedQueryStore
{
    /// <summary>
    /// Applies the same filters and stable ordering as SearchAsync, but returns
    /// at most the requested DB batch before lifecycle/availability projection.
    /// NextOffset is the next original-row position, independent of any
    /// lifecycle or availability rows hidden by the caller.
    /// </summary>
    Task<LibraryQueryBatch> SearchBatchAsync(
        LibraryQuery query,
        int offset,
        int limit,
        CancellationToken cancellationToken);
}

public interface ILibraryPagedQueryService
{
    string ReadScopeId { get; }

    Task<LibraryPageResult> SearchAsync(
        LibraryPageRequest request,
        CancellationToken cancellationToken);
}

public sealed class LibraryPageWalker(ILibraryPagedQueryService pages)
{
    private readonly ILibraryPagedQueryService _pages = pages
        ?? throw new ArgumentNullException(nameof(pages));

    public async Task<LibraryPageWalkResult> WalkAsync(
        LibraryQuery query,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (pageSize is < 1 or > 200)
            throw new ArgumentOutOfRangeException(nameof(pageSize));

        var items = new List<LibraryAssetDto>();
        var pageSizes = new List<int>();
        var ids = new HashSet<Guid>();
        LibraryPageCursor? cursor = null;
        int pageCount = 0;
        while (true)
        {
            LibraryPageResult page = await _pages.SearchAsync(
                new LibraryPageRequest(query, cursor, pageSize),
                cancellationToken);
            if (page.Status == LibraryPageResultStatus.StaleCursor)
                throw new InvalidOperationException(
                    page.ErrorCode ?? "library.page_cursor_stale");
            pageCount++;
            pageSizes.Add(page.Items.Count);
            foreach (LibraryAssetDto item in page.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ids.Add(item.Id))
                    throw new InvalidOperationException(
                        "library.page_duplicate_asset");
                items.Add(item);
            }
            if (!page.HasMore)
                return new(items, pageCount, pageSizes);
            if (page.NextCursor is null)
                throw new InvalidOperationException(
                    "library.page_cursor_missing");
            cursor = page.NextCursor;
        }
    }
}

internal static class LibraryQueryFingerprint
{
    public static string Create(LibraryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var builder = new StringBuilder();
        Append(builder, "search", query.SearchText);
        Append(builder, "media", query.Media.ToString());
        AppendMany(builder, "authors", query.AuthorIds);
        Append(builder, "series", query.SeriesId?.ToString("D"));
        AppendMany(builder, "tags", query.TagIds);
        Append(builder, "missingAuthors",
            query.MissingAuthors ? "true" : "false");
        Append(builder, "missingSeries",
            query.MissingSeries ? "true" : "false");
        Append(builder, "missingTags",
            query.MissingTags ? "true" : "false");
        Append(builder, "displayName", query.DisplayName.ToString());
        Append(builder, "sortField", query.SortField.ToString());
        Append(builder, "sortDirection", query.SortDirection.ToString());
        Append(builder, "lifecycle", query.LifecycleState.ToString());
        Append(builder, "readingProgress", query.ReadingProgress.ToString());
        Append(builder, "favorite", query.FavoriteFilter.ToString());
        Append(builder, "searchScope", query.SearchScope.ToString());
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static void AppendMany(
        StringBuilder builder,
        string name,
        IEnumerable<Guid> values)
    {
        Append(
            builder,
            name,
            string.Join(
                ",",
                values.Select(value => value.ToString("D"))
                    .Order(StringComparer.Ordinal)));
    }

    private static void Append(
        StringBuilder builder,
        string name,
        string? value)
    {
        builder.Append(name);
        if (value is null)
        {
            builder.Append("=N;");
        }
        else
        {
            builder.Append("=S");
            builder.Append(value.Length);
            builder.Append(':');
            builder.Append(value);
        }
        builder.Append('\n');
    }
}
