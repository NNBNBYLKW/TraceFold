using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Preview;

namespace TraceFold.Media.Application.Reading;

public enum EBookFormat
{
    Pdf = 0,
    Epub = 1
}

public sealed record EBookReaderOpenRequest(
    Guid AssetId,
    EBookFormat Format,
    long ExpectedMetadataVersion);

/// <summary>
/// A private byte snapshot bound to the current Host/space and one live
/// lifecycle read use. Content is not a source grant after the session closes.
/// </summary>
public sealed record EBookReaderDocument(
    Guid AssetId,
    Guid? SpaceId,
    long MetadataVersion,
    string ActualFilename,
    string DisplayName,
    long Length,
    string Sha256,
    EBookFormat Format);

public sealed record EBookReaderSpineItem(
    int SpineIndex0,
    string IdRef,
    string ArchivePath,
    string MediaType);

public enum EBookReaderTableOfContentsStatus
{
    Available = 0,
    Missing = 1,
    Invalid = 2,
    NoSupportedTargets = 3
}

public sealed record EBookReaderTocItem(
    int Order,
    int Depth,
    string Label,
    int SpineIndex0,
    string ArchivePath,
    string? Fragment)
{
    public bool HasFragment => !string.IsNullOrEmpty(Fragment);
}

public sealed class EBookReaderTableOfContents
{
    public EBookReaderTableOfContents(
        EBookReaderTableOfContentsStatus status,
        IReadOnlyList<EBookReaderTocItem>? items = null)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));

        Status = status;
        Items = items is null
            ? Array.Empty<EBookReaderTocItem>()
            : Array.AsReadOnly(items.ToArray());
    }

    public EBookReaderTableOfContentsStatus Status { get; }

    public IReadOnlyList<EBookReaderTocItem> Items { get; }

    public static EBookReaderTableOfContents Empty(
        EBookReaderTableOfContentsStatus status) =>
        new(status);
}

public enum EBookReaderChapterStatus
{
    Readable = 0,
    UnsupportedMediaType = 1,
    NoReadableText = 2,
    InvalidContent = 3,
    BudgetExceeded = 4
}

public sealed record EBookReaderChapterText(
    int SpineIndex0,
    int SpineCount,
    string IdRef,
    string ArchivePath,
    string MediaType,
    string Text,
    string? Heading,
    EBookReaderChapterStatus Status)
{
    public IReadOnlyList<EBookReaderChapterTextAnchor> Anchors
    {
        get;
        init;
    } = Array.Empty<EBookReaderChapterTextAnchor>();

    public bool HasReadableText =>
        Status == EBookReaderChapterStatus.Readable
        && Text.Length > 0;
}

public sealed record EBookReaderChapterTextAnchor(
    string Id,
    int Start,
    int Length);

public sealed record EBookReaderTextSearchHit(
    int SpineIndex0,
    string ChapterLabel,
    int Start0,
    int Length,
    string MatchedText,
    string Snippet);

public sealed record EBookReaderTextSearchResult(
    IReadOnlyList<EBookReaderTextSearchHit> Hits,
    int ScannedChapterCount,
    int UnavailableChapterCount,
    int ScannedCharacterCount,
    long ScannedInputBytes,
    bool Limited);

public sealed record EBookReaderBookmark(
    Guid Id,
    int PositionIndex0,
    int PositionCount,
    string Label,
    DateTimeOffset CreatedAtUtc)
{
    public EBookReaderBookmarkSelection? Selection { get; init; }
}

public sealed record EBookReaderBookmarkSearchHit(
    Guid AssetId,
    string BookTitle,
    EBookFormat Format,
    long SourceLength,
    string SourceSha256,
    EBookReaderBookmark Bookmark,
    bool BookTitleMatch,
    bool BookmarkLabelMatch);

public sealed record EBookReaderBookmarkSearchResult(
    IReadOnlyList<EBookReaderBookmarkSearchHit> Hits,
    bool Limited,
    bool HasAvailableBookmarks);

public enum EBookReaderBookmarkSearchDirection
{
    First,
    Next,
    Previous
}

public sealed record EBookReaderBookmarkSearchCursor(
    long CreatedAtUtcTicks,
    Guid BookmarkId)
{
    public static EBookReaderBookmarkSearchCursor FromHit(
        EBookReaderBookmarkSearchHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        return new(
            hit.Bookmark.CreatedAtUtc.UtcTicks,
            hit.Bookmark.Id);
    }
}

public sealed record EBookReaderBookmarkSearchPageRequest(
    string Query,
    EBookReaderBookmarkSearchDirection Direction,
    EBookReaderBookmarkSearchCursor? Cursor = null);

public sealed record EBookReaderBookmarkSearchPage(
    IReadOnlyList<EBookReaderBookmarkSearchHit> Hits,
    bool HasPrevious,
    bool HasNext,
    bool HasAvailableBookmarks);

public sealed record EBookReaderBookmarkSelection(
    int Start0,
    int Length,
    string Digest);

public sealed record EBookReaderBookmarkSelectionPreview(
    string Text,
    bool IsTruncated);

public static class EBookReaderBookmarkSelectionRules
{
    private const int ContextCharacters = 32;

    public static bool IsValidRange(
        string? text,
        int start0,
        int length)
    {
        if (text is null
            || start0 < 0
            || length <= 0
            || start0 > text.Length - length)
        {
            return false;
        }

        int end = start0 + length;
        if (start0 > 0
            && char.IsHighSurrogate(text[start0 - 1])
            && char.IsLowSurrogate(text[start0]))
        {
            return false;
        }
        return end >= text.Length
            || !(char.IsHighSurrogate(text[end - 1])
                && char.IsLowSurrogate(text[end]));
    }

    public static bool TryCreate(
        string? text,
        int start0,
        int length,
        out EBookReaderBookmarkSelection? selection)
    {
        selection = null;
        if (!IsValidRange(text, start0, length)
            || text is not { } current
            || !ContainsNonWhitespace(current, start0, length))
        {
            return false;
        }

        selection = new EBookReaderBookmarkSelection(
            start0,
            length,
            CreateDigest(current, start0, length));
        return true;
    }

    public static bool Matches(
        string? text,
        EBookReaderBookmarkSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (text is not { } current
            || !IsValidStored(selection)
            || !IsValidRange(current, selection.Start0, selection.Length))
        {
            return false;
        }

        return string.Equals(
            selection.Digest,
            CreateDigest(current, selection.Start0, selection.Length),
            StringComparison.Ordinal);
    }

    public static bool IsValidStored(
        EBookReaderBookmarkSelection? selection) =>
        selection is
        {
            Start0: >= 0,
            Length: > 0,
            Digest.Length: 64
        }
        && selection.Digest.All(Uri.IsHexDigit);

    private static bool ContainsNonWhitespace(
        string text,
        int start0,
        int length)
    {
        int end = start0 + length;
        for (int index = start0; index < end; index += 1)
        {
            if (!char.IsWhiteSpace(text[index]))
                return true;
        }
        return false;
    }

    private static string CreateDigest(
        string text,
        int start0,
        int length)
    {
        int end = start0 + length;
        int contextStart = Math.Max(0, start0 - ContextCharacters);
        if (contextStart > 0
            && char.IsHighSurrogate(text[contextStart - 1])
            && char.IsLowSurrogate(text[contextStart]))
        {
            contextStart += 1;
        }
        int contextEnd = Math.Min(
            text.Length,
            end + ContextCharacters);
        if (contextEnd < text.Length
            && char.IsHighSurrogate(text[contextEnd - 1])
            && char.IsLowSurrogate(text[contextEnd]))
        {
            contextEnd -= 1;
        }

        var material = new StringBuilder(
            contextEnd - contextStart + 32);
        material.Append(start0.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        material.Append('\n');
        material.Append(length.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        material.Append('\n');
        material.Append(
            text,
            contextStart,
            start0 - contextStart);
        material.Append('\0');
        material.Append(text, start0, length);
        material.Append('\0');
        material.Append(text, end, contextEnd - end);
        return Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(material.ToString())));
    }
}

public enum EBookReaderBookmarkAddStatus
{
    Added = 0,
    LimitReached = 1,
    Unavailable = 2
}

public sealed record EBookReaderBookmarkAddResult(
    EBookReaderBookmarkAddStatus Status,
    EBookReaderBookmark? Bookmark);

public enum EBookReaderBookmarkRenameStatus
{
    Renamed = 0,
    Unchanged = 1,
    Conflict = 2,
    Unavailable = 3
}

public sealed record EBookReaderBookmarkRenameResult(
    EBookReaderBookmarkRenameStatus Status,
    EBookReaderBookmark? Bookmark);

public enum EBookReaderBookmarkDeleteStatus
{
    Deleted = 0,
    Conflict = 1,
    Unavailable = 2
}

public sealed record EBookReaderBookmarkDeleteResult(
    EBookReaderBookmarkDeleteStatus Status);

public sealed record EBookReaderProgress(
    int PositionIndex0,
    int PositionCount,
    DateTimeOffset UpdatedAtUtc);

public enum EBookReaderProgressSaveStatus
{
    Saved = 0,
    Unchanged = 1,
    Unavailable = 2
}

public sealed record EBookReaderProgressSaveResult(
    EBookReaderProgressSaveStatus Status,
    EBookReaderProgress? Progress);

public sealed class EBookReaderException : Exception
{
    public EBookReaderException(string code, Exception? innerException = null)
        : base(code, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class EBookReaderSession : IAsyncDisposable
{
    private readonly IPreviewReadLease _lease;
    private readonly object _owner;
    private int _disposed;

    internal EBookReaderSession(
        EBookReaderDocument document,
        byte[] content,
        IPreviewReadLease lease,
        object owner,
        IReadOnlyList<EBookReaderSpineItem>? spineItems = null,
        EBookReaderTableOfContents? tableOfContents = null)
    {
        Document = document;
        Content = content;
        _lease = lease;
        _owner = owner;
        SpineItems = spineItems is null
            ? Array.Empty<EBookReaderSpineItem>()
            : Array.AsReadOnly(spineItems.ToArray());
        TableOfContents = tableOfContents
            ?? EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Missing);
    }

    public EBookReaderDocument Document { get; }

    public ReadOnlyMemory<byte> Content { get; }

    public IReadOnlyList<EBookReaderSpineItem> SpineItems { get; }

    public EBookReaderTableOfContents TableOfContents { get; }

    public void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        _lease.EnsureActive();
    }

    internal void EnsureOwnedBy(object owner)
    {
        if (!ReferenceEquals(_owner, owner))
        {
            throw new EBookReaderException(
                "ebook.reader.session_owner_mismatch");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
            return;

        try
        {
            await _lease.DisposeAsync();
        }
        catch
        {
            Volatile.Write(ref _disposed, 0);
            throw;
        }
    }
}

public interface IEBookReaderService
{
    Task<EBookReaderSession> OpenAsync(
        EBookReaderOpenRequest request,
        CancellationToken cancellationToken);

    Task<EBookReaderChapterText> ReadChapterTextAsync(
        EBookReaderSession session,
        int spineIndex0,
        CancellationToken cancellationToken);

    Task<EBookReaderTextSearchResult> SearchEpubTextAsync(
        EBookReaderSession session,
        string query,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<EBookReaderBookmark>> ListBookmarksAsync(
        EBookReaderSession session,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkAddResult> AddBookmarkAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        string label,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkAddResult> AddSelectionBookmarkAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        string label,
        string chapterText,
        int selectionStart0,
        int selectionLength,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkRenameResult> RenameBookmarkAsync(
        EBookReaderSession session,
        EBookReaderBookmark selected,
        string label,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkDeleteResult> DeleteBookmarkAsync(
        EBookReaderSession session,
        EBookReaderBookmark selected,
        CancellationToken cancellationToken);

    Task<EBookReaderProgress?> GetProgressAsync(
        EBookReaderSession session,
        CancellationToken cancellationToken);

    Task<EBookReaderProgressSaveResult> SaveProgressAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        CancellationToken cancellationToken);

    ValueTask RetryRetainedCleanupAsync(
        CancellationToken cancellationToken);
}

public interface IEBookReaderBookmarkStore
{
    Task<IReadOnlyList<EBookReaderBookmark>> ListAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkAddResult> AddAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        string label,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkAddResult> AddSelectionAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        string label,
        EBookReaderBookmarkSelection selection,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkRenameResult> RenameAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        Guid bookmarkId,
        int expectedPositionIndex0,
        int expectedPositionCount,
        string expectedLabel,
        string label,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkRenameResult> RenameWithSelectionAsync(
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
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkDeleteResult> DeleteWithSelectionAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        Guid bookmarkId,
        int expectedPositionIndex0,
        int expectedPositionCount,
        EBookReaderBookmarkSelection? expectedSelection,
        string expectedLabel,
        CancellationToken cancellationToken);
}

public interface IEBookReaderBookmarkSearch
{
    Task<EBookReaderBookmarkSearchResult> SearchAsync(
        string query,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkSearchPage> SearchPageAsync(
        EBookReaderBookmarkSearchPageRequest request,
        CancellationToken cancellationToken);

    Task<EBookReaderBookmarkSearchHit?> FindExactAsync(
        Guid assetId,
        Guid bookmarkId,
        CancellationToken cancellationToken);
}

public interface IEBookReaderBookmarkSelectionPreviewService
{
    Task<EBookReaderBookmarkSelectionPreview> ReadSelectionPreviewAsync(
        EBookReaderBookmarkSearchHit expected,
        CancellationToken cancellationToken);
}

public interface IEBookReaderProgressStore
{
    Task<EBookReaderProgress?> GetAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        CancellationToken cancellationToken);

    Task<EBookReaderProgressSaveResult> SaveAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        CancellationToken cancellationToken);
}

public interface IEBookReaderFileVerifier
{
    void EnsureExactRegularFile(
        FileStream stream,
        string expectedCanonicalPath);
}

public static class EBookReaderLimits
{
    public const long MaximumDocumentBytes = 256L * 1024 * 1024;
    public const long MaximumChapterBytes = 4L * 1024 * 1024;
    public const int MaximumChapterXmlDepth = 64;
    public const int MaximumChapterTextCharacters = 200_000;
    public const int MaximumSearchQueryCharacters = 128;
    public const int MaximumSearchHits = 256;
    public const int MaximumSearchScannedCharacters = 8_000_000;
    public const long MaximumSearchInputBytes = 32L * 1024 * 1024;
    public const int MaximumBookmarksPerDocument = 128;
    public const int MaximumBookmarkSearchHits = 64;
    public const int MaximumBookmarkLabelCharacters = 120;
    public const int MaximumBookmarkSelectionPreviewCharacters = 160;

    public static string RequiredExtension(EBookFormat format) =>
        format switch
        {
            EBookFormat.Pdf => ".pdf",
            EBookFormat.Epub => ".epub",
            _ => throw new EBookReaderException(
                "ebook.reader.unsupported_format")
        };
}
