using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfEBookReaderBookmarkStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory)
    : IEBookReaderBookmarkStore,
        IEBookReaderBookmarkSearch
{
    private readonly IDbContextFactory<MediaDesktopDbContext>
        _contextFactory = contextFactory
        ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public async Task<EBookReaderBookmarkSearchResult> SearchAsync(
        string query,
        CancellationToken cancellationToken)
    {
        EBookReaderBookmarkSearchPage page = await SearchPageAsync(
            new(
                query,
                EBookReaderBookmarkSearchDirection.First),
            cancellationToken);
        return new EBookReaderBookmarkSearchResult(
            page.Hits,
            page.HasNext,
            page.HasAvailableBookmarks);
    }

    public async Task<EBookReaderBookmarkSearchPage> SearchPageAsync(
        EBookReaderBookmarkSearchPageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string normalizedQuery = ValidateSearchQuery(request.Query);
        if (request.Direction == EBookReaderBookmarkSearchDirection.First
            && request.Cursor is not null
            || request.Direction
                != EBookReaderBookmarkSearchDirection.First
            && request.Cursor is null)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_bookmark_search_cursor");
        }
        if (request.Cursor is { } invalidCursor
            && (invalidCursor.CreatedAtUtcTicks < 0
                || invalidCursor.BookmarkId == Guid.Empty))
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_bookmark_search_cursor");
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<BookmarkSearchSourceRow> available =
            BuildAvailableQuery(context);
        string pattern = $"%{EscapeLike(normalizedQuery)}%";
        IQueryable<BookmarkSearchSourceRow> filtered = available.Where(row =>
            EF.Functions.Like(
                row.Bookmark.Label,
                pattern,
                "\\")
            || row.DisplayName != null
                && EF.Functions.Like(
                    row.DisplayName,
                    pattern,
                    "\\")
            || EF.Functions.Like(
                row.ActualFilename,
                pattern,
                "\\"));
        IQueryable<BookmarkSearchSourceRow> pageQuery =
            request.Direction switch
            {
                EBookReaderBookmarkSearchDirection.First => filtered
                    .OrderBy(row => row.Bookmark.CreatedAtUtcTicks)
                    .ThenBy(row => row.Bookmark.Id),
                EBookReaderBookmarkSearchDirection.Next => filtered
                    .Where(row =>
                        row.Bookmark.CreatedAtUtcTicks
                            > request.Cursor!.CreatedAtUtcTicks
                        || row.Bookmark.CreatedAtUtcTicks
                            == request.Cursor.CreatedAtUtcTicks
                            && row.Bookmark.Id.CompareTo(
                                request.Cursor.BookmarkId) > 0)
                    .OrderBy(row => row.Bookmark.CreatedAtUtcTicks)
                    .ThenBy(row => row.Bookmark.Id),
                EBookReaderBookmarkSearchDirection.Previous => filtered
                    .Where(row =>
                        row.Bookmark.CreatedAtUtcTicks
                            < request.Cursor!.CreatedAtUtcTicks
                        || row.Bookmark.CreatedAtUtcTicks
                            == request.Cursor.CreatedAtUtcTicks
                            && row.Bookmark.Id.CompareTo(
                                request.Cursor.BookmarkId) < 0)
                    .OrderByDescending(row =>
                        row.Bookmark.CreatedAtUtcTicks)
                    .ThenByDescending(row => row.Bookmark.Id),
                _ => throw new EBookReaderException(
                    "ebook.reader.invalid_bookmark_search_cursor")
            };
        BookmarkSearchSourceRow[] rows = await pageQuery
            .Take(EBookReaderLimits.MaximumBookmarkSearchHits + 1)
            .ToArrayAsync(cancellationToken);
        bool hasExtra =
            rows.Length > EBookReaderLimits.MaximumBookmarkSearchHits;
        EBookReaderBookmarkSearchHit[] hits = request.Direction
            == EBookReaderBookmarkSearchDirection.Previous
                ? rows
                    .Take(EBookReaderLimits.MaximumBookmarkSearchHits)
                    .Reverse()
                    .Select(row => ToSearchHit(row, normalizedQuery))
                    .ToArray()
                : rows
                    .Take(EBookReaderLimits.MaximumBookmarkSearchHits)
                    .Select(row => ToSearchHit(row, normalizedQuery))
                    .ToArray();
        bool hasPrevious = request.Direction switch
        {
            EBookReaderBookmarkSearchDirection.First => false,
            EBookReaderBookmarkSearchDirection.Next => true,
            _ => hasExtra
        };
        bool hasNext = request.Direction switch
        {
            EBookReaderBookmarkSearchDirection.Previous => true,
            _ => hasExtra
        };
        bool hasAvailableBookmarks = hits.Length > 0
            || await available.AnyAsync(cancellationToken);
        return new EBookReaderBookmarkSearchPage(
            Array.AsReadOnly(hits),
            hasPrevious,
            hasNext,
            hasAvailableBookmarks);
    }

    public async Task<EBookReaderBookmarkSearchHit?> FindExactAsync(
        Guid assetId,
        Guid bookmarkId,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty || bookmarkId == Guid.Empty)
        {
            return null;
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        BookmarkSearchSourceRow[] rows = await BuildAvailableQuery(context)
            .Where(row =>
                row.Bookmark.AssetId == assetId
                && row.Bookmark.Id == bookmarkId)
            .Take(1)
            .ToArrayAsync(cancellationToken);
        return rows.Length == 0
            ? null
            : ToSearchHit(rows[0], query: string.Empty);
    }

    public async Task<IReadOnlyList<EBookReaderBookmark>> ListAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        CancellationToken cancellationToken)
    {
        if (!IsValidIdentity(
                assetId,
                sourceLength,
                sourceSha256,
                format))
        {
            return Array.Empty<EBookReaderBookmark>();
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        string normalizedSha = sourceSha256.ToUpperInvariant();
        EBookBookmarkRow[] rows = await (
                from bookmark in context.EBookBookmarks.AsNoTracking()
                join asset in context.MediaAssets.AsNoTracking()
                    on bookmark.AssetId equals asset.Id
                where asset.Id == assetId
                    && asset.MediaKind == MediaKind.EBook
                    && asset.Size == sourceLength
                    && asset.Sha256 == normalizedSha
                    && asset.LifecycleState ==
                        LibraryLifecycleState.Active
                    && bookmark.SourceLength == sourceLength
                    && bookmark.SourceSha256 == normalizedSha
                    && bookmark.Format == format
                orderby bookmark.CreatedAtUtcTicks,
                    bookmark.Id
                select bookmark)
            .Take(EBookReaderLimits.MaximumBookmarksPerDocument)
            .ToArrayAsync(cancellationToken);
        return Array.AsReadOnly(rows.Select(ToContract).ToArray());
    }

    public Task<EBookReaderBookmarkAddResult> AddAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        string label,
        CancellationToken cancellationToken) =>
        AddCoreAsync(
            assetId,
            sourceLength,
            sourceSha256,
            format,
            positionIndex0,
            positionCount,
            label,
            selection: null,
            cancellationToken);

    public Task<EBookReaderBookmarkAddResult> AddSelectionAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        string label,
        EBookReaderBookmarkSelection selection,
        CancellationToken cancellationToken)
    {
        if (format != EBookFormat.Epub
            || !EBookReaderBookmarkSelectionRules.IsValidStored(
                selection))
        {
            return Task.FromResult(Unavailable());
        }

        return AddCoreAsync(
            assetId,
            sourceLength,
            sourceSha256,
            format,
            positionIndex0,
            positionCount,
            label,
            selection,
            cancellationToken);
    }

    private async Task<EBookReaderBookmarkAddResult> AddCoreAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        string label,
        EBookReaderBookmarkSelection? selection,
        CancellationToken cancellationToken)
    {
        string normalizedLabel = label?.Trim() ?? string.Empty;
        if (!IsValidIdentity(
                assetId,
                sourceLength,
                sourceSha256,
                format)
            || positionCount <= 0
            || positionIndex0 < 0
            || positionIndex0 >= positionCount
            || (selection is not null
                && (format != EBookFormat.Epub
                    || !EBookReaderBookmarkSelectionRules.IsValidStored(
                        selection)))
            || normalizedLabel.Length == 0
            || normalizedLabel.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters)
        {
            return Unavailable();
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using MediaDesktopDbContext context =
                await _contextFactory.CreateDbContextAsync(
                    cancellationToken);
            await using IDbContextTransaction transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);
            if (!await IsBoundAssetAsync(
                    context,
                    assetId,
                    sourceLength,
                    sourceSha256,
                    format,
                    cancellationToken))
            {
                return Unavailable();
            }

            string normalizedSha = sourceSha256.ToUpperInvariant();
            int count = await context.EBookBookmarks.CountAsync(
                item =>
                    item.AssetId == assetId
                    && item.SourceLength == sourceLength
                    && item.SourceSha256 == normalizedSha
                    && item.Format == format,
                cancellationToken);
            if (count
                >= EBookReaderLimits.MaximumBookmarksPerDocument)
            {
                return new EBookReaderBookmarkAddResult(
                    EBookReaderBookmarkAddStatus.LimitReached,
                    null);
            }

            DateTimeOffset createdAtUtc = DateTimeOffset.UtcNow;
            var row = new EBookBookmarkRow
            {
                Id = Guid.NewGuid(),
                AssetId = assetId,
                SourceLength = sourceLength,
                SourceSha256 = normalizedSha,
                Format = format,
                PositionIndex0 = positionIndex0,
                PositionCount = positionCount,
                SelectionStart0 = selection?.Start0,
                SelectionLength = selection?.Length,
                SelectionDigest = selection?.Digest,
                Label = normalizedLabel,
                CreatedAtUtc = createdAtUtc,
                CreatedAtUtcTicks = createdAtUtc.UtcTicks
            };
            context.EBookBookmarks.Add(row);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Added,
                ToContract(row));
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<EBookReaderBookmarkDeleteResult>
        DeleteWithSelectionAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        Guid bookmarkId,
        int expectedPositionIndex0,
        int expectedPositionCount,
        EBookReaderBookmarkSelection? expectedSelection,
        string expectedLabel,
        CancellationToken cancellationToken)
    {
        if (bookmarkId == Guid.Empty
            || !IsValidIdentity(
                assetId,
                sourceLength,
                sourceSha256,
                format)
            || expectedPositionCount <= 0
            || expectedPositionIndex0 < 0
            || expectedPositionIndex0 >= expectedPositionCount
            || (expectedSelection is not null
                && (format != EBookFormat.Epub
                    || !EBookReaderBookmarkSelectionRules.IsValidStored(
                        expectedSelection)))
            || string.IsNullOrEmpty(expectedLabel)
            || expectedLabel.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters)
        {
            return new EBookReaderBookmarkDeleteResult(
                EBookReaderBookmarkDeleteStatus.Unavailable);
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using MediaDesktopDbContext context =
                await _contextFactory.CreateDbContextAsync(
                    cancellationToken);
            await using IDbContextTransaction transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);
            if (!await IsBoundAssetAsync(
                    context,
                    assetId,
                    sourceLength,
                    sourceSha256,
                    format,
                    cancellationToken))
            {
                return new EBookReaderBookmarkDeleteResult(
                    EBookReaderBookmarkDeleteStatus.Unavailable);
            }

            string normalizedSha = sourceSha256.ToUpperInvariant();
            EBookBookmarkRow? current = await context.EBookBookmarks
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item =>
                        item.Id == bookmarkId
                        && item.AssetId == assetId
                        && item.SourceLength == sourceLength
                        && item.SourceSha256 == normalizedSha
                        && item.Format == format,
                    cancellationToken);
            if (current is null)
            {
                return new EBookReaderBookmarkDeleteResult(
                    EBookReaderBookmarkDeleteStatus.Unavailable);
            }
            if (current.PositionIndex0 != expectedPositionIndex0
                || current.PositionCount != expectedPositionCount
                || !SelectionEquals(
                    current.SelectionStart0,
                    current.SelectionLength,
                    current.SelectionDigest,
                    expectedSelection)
                || !StringComparer.Ordinal.Equals(
                    current.Label,
                    expectedLabel))
            {
                return new EBookReaderBookmarkDeleteResult(
                    EBookReaderBookmarkDeleteStatus.Conflict);
            }

            int removed = await context.EBookBookmarks
                .Where(item =>
                    item.Id == bookmarkId
                    && item.AssetId == assetId
                    && item.SourceLength == sourceLength
                    && item.SourceSha256 == normalizedSha
                    && item.Format == format
                    && item.PositionIndex0 == expectedPositionIndex0
                    && item.PositionCount == expectedPositionCount
                    && item.SelectionStart0
                        == (expectedSelection == null
                            ? null
                            : expectedSelection.Start0)
                    && item.SelectionLength
                        == (expectedSelection == null
                            ? null
                            : expectedSelection.Length)
                    && item.SelectionDigest
                        == (expectedSelection == null
                            ? null
                            : expectedSelection.Digest)
                    && item.Label == expectedLabel)
                .ExecuteDeleteAsync(cancellationToken);
            if (removed != 1)
            {
                return new EBookReaderBookmarkDeleteResult(
                    EBookReaderBookmarkDeleteStatus.Conflict);
            }
            await transaction.CommitAsync(cancellationToken);
            return new EBookReaderBookmarkDeleteResult(
                EBookReaderBookmarkDeleteStatus.Deleted);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<EBookReaderBookmarkRenameResult> RenameAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        Guid bookmarkId,
        int expectedPositionIndex0,
        int expectedPositionCount,
        string expectedLabel,
        string label,
        CancellationToken cancellationToken) =>
        RenameWithSelectionAsync(
            assetId,
            sourceLength,
            sourceSha256,
            format,
            bookmarkId,
            expectedPositionIndex0,
            expectedPositionCount,
            expectedSelection: null,
            expectedLabel,
            label,
            cancellationToken);

    public async Task<EBookReaderBookmarkRenameResult>
        RenameWithSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            Guid bookmarkId,
            int expectedPositionIndex0,
            int expectedPositionCount,
            EBookReaderBookmarkSelection? expectedSelection,
            string expectedLabel,
            string label,
            CancellationToken cancellationToken)
    {
        string normalizedLabel = label?.Trim() ?? string.Empty;
        if (bookmarkId == Guid.Empty
            || !IsValidIdentity(
                assetId,
                sourceLength,
                sourceSha256,
                format)
            || expectedPositionCount <= 0
            || expectedPositionIndex0 < 0
            || expectedPositionIndex0 >= expectedPositionCount
            || (expectedSelection is not null
                && (format != EBookFormat.Epub
                    || !EBookReaderBookmarkSelectionRules.IsValidStored(
                        expectedSelection)))
            || string.IsNullOrEmpty(expectedLabel)
            || expectedLabel.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters
            || normalizedLabel.Length == 0
            || normalizedLabel.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters)
        {
            return RenameUnavailable();
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using MediaDesktopDbContext context =
                await _contextFactory.CreateDbContextAsync(
                    cancellationToken);
            await using IDbContextTransaction transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);
            if (!await IsBoundAssetAsync(
                    context,
                    assetId,
                    sourceLength,
                    sourceSha256,
                    format,
                    cancellationToken))
            {
                return RenameUnavailable();
            }

            string normalizedSha = sourceSha256.ToUpperInvariant();
            EBookBookmarkRow? current = await context.EBookBookmarks
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item =>
                        item.Id == bookmarkId
                        && item.AssetId == assetId
                        && item.SourceLength == sourceLength
                        && item.SourceSha256 == normalizedSha
                        && item.Format == format,
                    cancellationToken);
            if (current is null)
                return RenameUnavailable();
            if (current.PositionIndex0 != expectedPositionIndex0
                || current.PositionCount != expectedPositionCount
                || !SelectionEquals(
                    current.SelectionStart0,
                    current.SelectionLength,
                    current.SelectionDigest,
                    expectedSelection)
                || !StringComparer.Ordinal.Equals(
                    current.Label,
                    expectedLabel))
            {
                return RenameConflict();
            }
            if (StringComparer.Ordinal.Equals(
                    current.Label,
                    normalizedLabel))
            {
                return new EBookReaderBookmarkRenameResult(
                    EBookReaderBookmarkRenameStatus.Unchanged,
                    ToContract(current));
            }

            int updated = await context.EBookBookmarks
                .Where(item =>
                    item.Id == bookmarkId
                    && item.AssetId == assetId
                    && item.SourceLength == sourceLength
                    && item.SourceSha256 == normalizedSha
                    && item.Format == format
                    && item.PositionIndex0 == expectedPositionIndex0
                    && item.PositionCount == expectedPositionCount
                    && item.SelectionStart0
                        == (expectedSelection == null
                            ? null
                            : expectedSelection.Start0)
                    && item.SelectionLength
                        == (expectedSelection == null
                            ? null
                            : expectedSelection.Length)
                    && item.SelectionDigest
                        == (expectedSelection == null
                            ? null
                            : expectedSelection.Digest)
                    && item.Label == expectedLabel)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        item => item.Label,
                        normalizedLabel),
                    cancellationToken);
            if (updated != 1)
                return RenameConflict();
            await transaction.CommitAsync(cancellationToken);
            current.Label = normalizedLabel;
            return new EBookReaderBookmarkRenameResult(
                EBookReaderBookmarkRenameStatus.Renamed,
                ToContract(current));
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static async Task<bool> IsBoundAssetAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        CancellationToken cancellationToken)
    {
        MediaAssetRow? asset = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == assetId,
                cancellationToken);
        return asset is not null
            && asset.MediaKind == MediaKind.EBook
            && asset.Size == sourceLength
            && asset.LifecycleState
                == LibraryLifecycleState.Active
            && StringComparer.OrdinalIgnoreCase.Equals(
                asset.Sha256,
                sourceSha256)
            && Path.GetExtension(asset.ActualFilename).Equals(
                EBookReaderLimits.RequiredExtension(format),
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidIdentity(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format) =>
        assetId != Guid.Empty
        && sourceLength > 0
        && Enum.IsDefined(format)
        && sourceSha256 is { Length: 64 }
        && sourceSha256.All(Uri.IsHexDigit);

    private static bool Contains(string? value, string query) =>
        value?.Contains(
            query,
            StringComparison.OrdinalIgnoreCase) == true;

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static string ValidateSearchQuery(string query)
    {
        string normalizedQuery = query?.Trim() ?? string.Empty;
        if (normalizedQuery.Length == 0
            || normalizedQuery.Length
                > EBookReaderLimits.MaximumSearchQueryCharacters)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_bookmark_search_query");
        }
        return normalizedQuery;
    }

    private static IQueryable<BookmarkSearchSourceRow>
        BuildAvailableQuery(MediaDesktopDbContext context) =>
        from bookmark in context.EBookBookmarks.AsNoTracking()
        join asset in context.MediaAssets.AsNoTracking()
            on bookmark.AssetId equals asset.Id
        where asset.MediaKind == MediaKind.EBook
            && asset.LifecycleState == LibraryLifecycleState.Active
            && asset.Size == bookmark.SourceLength
            && EF.Functions.Collate(
                asset.Sha256,
                "NOCASE") == bookmark.SourceSha256
            && ((bookmark.Format == EBookFormat.Pdf
                    && EF.Functions.Like(
                        asset.ActualFilename,
                        "%.pdf"))
                || (bookmark.Format == EBookFormat.Epub
                    && EF.Functions.Like(
                        asset.ActualFilename,
                        "%.epub")))
        select new BookmarkSearchSourceRow
        {
            Bookmark = bookmark,
            DisplayName = asset.DisplayName,
            ActualFilename = asset.ActualFilename
        };

    private static EBookReaderBookmarkSearchHit ToSearchHit(
        BookmarkSearchSourceRow row,
        string query)
    {
        string title = string.IsNullOrWhiteSpace(row.DisplayName)
            ? row.ActualFilename
            : row.DisplayName;
        return new EBookReaderBookmarkSearchHit(
            row.Bookmark.AssetId,
            title,
            row.Bookmark.Format,
            row.Bookmark.SourceLength,
            row.Bookmark.SourceSha256,
            ToContract(row.Bookmark),
            query.Length == 0 || Contains(row.DisplayName, query)
                || Contains(row.ActualFilename, query),
            query.Length == 0
                || Contains(row.Bookmark.Label, query));
    }

    private static bool SelectionEquals(
        int? currentStart0,
        int? currentLength,
        string? currentDigest,
        EBookReaderBookmarkSelection? expected)
    {
        if (expected is null)
        {
            return currentStart0 is null
                && currentLength is null
                && currentDigest is null;
        }
        return currentStart0 == expected.Start0
            && currentLength == expected.Length
            && StringComparer.Ordinal.Equals(
                currentDigest,
                expected.Digest);
    }

    private static EBookReaderBookmark ToContract(EBookBookmarkRow row) =>
        new(
            row.Id,
            row.PositionIndex0,
            row.PositionCount,
            row.Label,
            row.CreatedAtUtc)
        {
            Selection = row.SelectionStart0 is int start0
                && row.SelectionLength is int length
                && row.SelectionDigest is { } digest
                ? new EBookReaderBookmarkSelection(
                    start0,
                    length,
                    digest)
                : null
        };

    private static EBookReaderBookmarkAddResult Unavailable() =>
        new(EBookReaderBookmarkAddStatus.Unavailable, null);

    private static EBookReaderBookmarkRenameResult
        RenameUnavailable() =>
        new(EBookReaderBookmarkRenameStatus.Unavailable, null);

    private static EBookReaderBookmarkRenameResult RenameConflict() =>
        new(EBookReaderBookmarkRenameStatus.Conflict, null);

    private sealed class BookmarkSearchSourceRow
    {
        public required EBookBookmarkRow Bookmark { get; init; }

        public string? DisplayName { get; init; }

        public required string ActualFilename { get; init; }
    }
}
