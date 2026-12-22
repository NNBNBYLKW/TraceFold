using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Application.Search;

/// <summary>Inert, stateless composition of the current Host's existing query services.</summary>
public sealed class UnifiedSearchService : IUnifiedSearchScopedService
{
    private readonly ILibraryQueryService _library;
    private readonly IInboxQueryService _inbox;
    private readonly ITaxonomySearchService _taxonomy;
    private readonly int _limit;
    public UnifiedSearchService(ILibraryQueryService library, IInboxQueryService inbox,
        ITaxonomySearchService taxonomy, UnifiedSearchLimits? limits = null)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _taxonomy = taxonomy ?? throw new ArgumentNullException(nameof(taxonomy));
        _limit = (limits ?? new UnifiedSearchLimits()).ResultsPerGroup;
    }

    public Task<UnifiedSearchResult> SubmitAsync(
        string? text,
        CancellationToken cancellationToken) =>
        SubmitScopedAsync(
            new UnifiedSearchRequest(text),
            cancellationToken);

    public async Task<UnifiedSearchResult> SubmitScopedAsync(
        UnifiedSearchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.LibrarySearchScope))
            throw new ArgumentOutOfRangeException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        (string query, string? error) = ValidateAndTrim(request.Text);
        if (error is not null)
        {
            return NotRequested(
                query,
                UnifiedSearchStatus.InvalidQuery,
                error,
                request.LibrarySearchScope);
        }
        if (query.Length == 0)
        {
            return NotRequested(
                query,
                UnifiedSearchStatus.EmptyQuery,
                null,
                request.LibrarySearchScope);
        }
        var groups = new List<UnifiedSearchGroupResult>(5);
        // Sequential calls do not assume the existing Host services support
        // concurrent access or share a cross-group transactional snapshot.
        groups.Add(await QueryAsync(UnifiedSearchGroupKind.Library, UnifiedSearchErrorCode.LibraryFailed, async ct =>
        {
            IReadOnlyList<LibraryAssetDto> rows = await _library.SearchAsync(LibraryQuery.Create(query,
                LibraryMediaFilter.All, [], null, [], false, false, false, LibraryDisplayNameFilter.All,
                LibrarySortField.DisplayName, LibrarySortDirection.Ascending,
                searchScope: request.LibrarySearchScope), ct);
            return Project(rows, row => row.Availability != LibraryAssetAvailability.ConfirmedMissing,
                row => new(UnifiedSearchGroupKind.Library, row.Id, Name(row.DisplayName, row.ActualFilename),
                    row.MetadataVersion, row.MediaKind, row.Availability ?? LibraryAssetAvailability.Unknown,
                    ActualFilename: row.ActualFilename, EntryKind: row.EntryKind,
                    MusicTitle: row.MediaKind == MediaKind.Audio
                        ? row.AudioMetadata?.Title?.Value
                        : null), ct);
        }, cancellationToken));
        groups.Add(await QueryAsync(UnifiedSearchGroupKind.Inbox, UnifiedSearchErrorCode.InboxFailed, async ct =>
        {
            IReadOnlyList<InboxCardDto> rows = await _inbox.SearchAsync(new(query, null), ct);
            return Project(rows, static _ => true, row => new(UnifiedSearchGroupKind.Inbox, row.Id,
                Name(row.DisplayName, row.ActualFilename), row.MetadataVersion, row.MediaKind,
                InboxState: row.State, ActualFilename: row.ActualFilename), ct);
        }, cancellationToken));
        groups.Add(await TaxonomyAsync(UnifiedSearchGroupKind.Authors, TaxonomyKind.Author, query,
            UnifiedSearchErrorCode.AuthorsFailed, cancellationToken));
        groups.Add(await TaxonomyAsync(UnifiedSearchGroupKind.Series, TaxonomyKind.Series, query,
            UnifiedSearchErrorCode.SeriesFailed, cancellationToken));
        groups.Add(await TaxonomyAsync(UnifiedSearchGroupKind.Tags, TaxonomyKind.Tag, query,
            UnifiedSearchErrorCode.TagsFailed, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        int failed = groups.Count(group => group.Status == UnifiedSearchGroupStatus.Failed);
        return new(query, failed == 0 ? UnifiedSearchStatus.Completed : failed == groups.Count
            ? UnifiedSearchStatus.Failed : UnifiedSearchStatus.PartiallyFailed,
            groups.AsReadOnly(), null, request.LibrarySearchScope);
    }

    private Task<UnifiedSearchGroupResult> TaxonomyAsync(UnifiedSearchGroupKind group, TaxonomyKind kind,
        string query, string failureCode, CancellationToken token) => QueryAsync(group, failureCode, async ct =>
    {
        IReadOnlyList<TaxonomyTermDto> rows = await _taxonomy.SearchAsync(kind, query, ct);
        return Project(rows, static _ => true, row =>
        {
            if (row.Kind != kind) throw new InvalidOperationException("search.invalid_returned_taxonomy_kind");
            return new(group, row.Id, row.DisplayName, null, TaxonomyKind: row.Kind, ReferenceCount: row.ReferenceCount);
        }, ct);
    }, token);

    private async Task<UnifiedSearchGroupResult> QueryAsync(UnifiedSearchGroupKind kind, string failureCode,
        Func<CancellationToken, Task<IReadOnlyList<UnifiedSearchItem>>> query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            IReadOnlyList<UnifiedSearchItem> items = await query(token);
            token.ThrowIfCancellationRequested();
            return new(kind, UnifiedSearchGroupStatus.Succeeded,
                Array.AsReadOnly(items.Take(_limit).ToArray()), items.Count > _limit, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return new(kind, UnifiedSearchGroupStatus.Failed, Array.Empty<UnifiedSearchItem>(), null, failureCode);
        }
    }

    private IReadOnlyList<UnifiedSearchItem> Project<T>(IReadOnlyList<T> rows, Func<T, bool> include,
        Func<T, UnifiedSearchItem> convert, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(rows);
        // Existing services may already materialize the full matching set. This
        // output cap is not a SQL/scan/memory bound on those dependencies.
        var items = new List<UnifiedSearchItem>();
        var ids = new HashSet<Guid>();
        int count = rows.Count;
        if (count < 0) throw new InvalidOperationException("search.invalid_returned_count");
        for (int index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            T row = rows[index];
            if (!include(row)) continue;
            UnifiedSearchItem item = convert(row);
            if (item.Id == Guid.Empty || item.MetadataVersion < 0 || !ids.Add(item.Id))
                throw new InvalidOperationException("search.invalid_returned_identity");
            items.Add(item);
        }
        token.ThrowIfCancellationRequested();
        return items.OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.DisplayName, StringComparer.Ordinal).ThenBy(item => item.Id)
            .Take(_limit + 1).ToArray();
    }

    private static string Name(string displayName, string filename) =>
        string.IsNullOrWhiteSpace(displayName) ? filename : displayName;

    private static UnifiedSearchResult NotRequested(
        string query,
        UnifiedSearchStatus status,
        string? error,
        LibrarySearchScope librarySearchScope) =>
        new(query, status, Array.AsReadOnly(Enum.GetValues<UnifiedSearchGroupKind>().Select(kind =>
            new UnifiedSearchGroupResult(kind, UnifiedSearchGroupStatus.NotRequested,
                Array.Empty<UnifiedSearchItem>(), null, null)).ToArray()),
            error,
            librarySearchScope);

    private static (string Query, string? Error) ValidateAndTrim(string? text)
    {
        if (text is null) return (string.Empty, null);
        if (text.Length > UnifiedSearchLimits.MaximumTextLength) return (string.Empty, UnifiedSearchErrorCode.TextTooLong);
        // Existing stores match persisted display names/filenames literally.
        // Query-only Unicode normalization or internal whitespace folding would
        // make an unchanged title fail to match its own submitted text.
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (char.IsControl(character) && !char.IsWhiteSpace(character))
                return (string.Empty, UnifiedSearchErrorCode.InvalidText);
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                    return (string.Empty, UnifiedSearchErrorCode.InvalidText);
                index++;
            }
            else if (char.IsLowSurrogate(character)) return (string.Empty, UnifiedSearchErrorCode.InvalidText);
        }
        return (text.Trim(), null);
    }
}
