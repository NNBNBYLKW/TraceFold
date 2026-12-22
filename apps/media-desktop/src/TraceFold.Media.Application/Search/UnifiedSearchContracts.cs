using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Application.Search;

public enum UnifiedSearchGroupKind { Library, Inbox, Authors, Series, Tags }
public enum UnifiedSearchGroupStatus { NotRequested, Succeeded, Failed }
public enum UnifiedSearchStatus { EmptyQuery, InvalidQuery, Completed, PartiallyFailed, Failed }

public static class UnifiedSearchErrorCode
{
    public const string TextTooLong = "search.text_too_long";
    public const string InvalidText = "search.invalid_text";
    public const string LibraryFailed = "search.library_failed";
    public const string InboxFailed = "search.inbox_failed";
    public const string AuthorsFailed = "search.authors_failed";
    public const string SeriesFailed = "search.series_failed";
    public const string TagsFailed = "search.tags_failed";
}

public sealed class UnifiedSearchLimits
{
    public const int MaximumTextLength = 256;
    public const int MaximumResultsPerGroup = 100;
    public UnifiedSearchLimits(int resultsPerGroup = 20)
    {
        if (resultsPerGroup is < 1 or > MaximumResultsPerGroup)
            throw new ArgumentOutOfRangeException(nameof(resultsPerGroup));
        ResultsPerGroup = resultsPerGroup;
    }
    public int ResultsPerGroup { get; }
}

/// <summary>
/// Navigation identity and returned facts, not a source/command grant. Identity
/// is (Group, Id). Taxonomy exposes no mutation version, so MetadataVersion is null.
/// Only Library carries availability; a listed hit is not proof it can be opened.
/// </summary>
public sealed record UnifiedSearchItem(UnifiedSearchGroupKind Group, Guid Id, string DisplayName,
    long? MetadataVersion, MediaKind? MediaKind = null, LibraryAssetAvailability? Availability = null,
    InboxItemState? InboxState = null, TaxonomyKind? TaxonomyKind = null,
    string? ActualFilename = null, int? ReferenceCount = null, LibraryAssetEntryKind? EntryKind = null,
    string? MusicTitle = null);

/// <summary>Failed/NotRequested has unknown HasMore, never a successful zero-result assertion.</summary>
public sealed record UnifiedSearchGroupResult(UnifiedSearchGroupKind Kind, UnifiedSearchGroupStatus Status,
    IReadOnlyList<UnifiedSearchItem> Items, bool? HasMore, string? ErrorCode);

public sealed record UnifiedSearchResult(string QueryText, UnifiedSearchStatus Status,
    IReadOnlyList<UnifiedSearchGroupResult> Groups, string? ErrorCode,
    LibrarySearchScope LibrarySearchScope = LibrarySearchScope.Names)
{
    public UnifiedSearchGroupResult Group(UnifiedSearchGroupKind kind) => Groups.Single(group => group.Kind == kind);
}

public sealed record UnifiedSearchRequest(
    string? Text,
    LibrarySearchScope LibrarySearchScope = LibrarySearchScope.Names);

public interface IUnifiedSearchService
{
    /// <summary>
    /// Explicit submission against dependencies captured from the current Host.
    /// No space ID, DB, path or cursor parameter; caller cancels superseded requests.
    /// Caller cancellation propagates as OCE, never a partial/empty success.
    /// </summary>
    Task<UnifiedSearchResult> SubmitAsync(string? text, CancellationToken cancellationToken);
}

/// <summary>Explicit capability for callers that request music-tag matching.</summary>
public interface IUnifiedSearchScopedService : IUnifiedSearchService
{
    Task<UnifiedSearchResult> SubmitScopedAsync(
        UnifiedSearchRequest request,
        CancellationToken cancellationToken);
}
