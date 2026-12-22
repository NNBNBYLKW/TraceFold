using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Desktop.Search;

public enum SearchNavigationOutcome
{
    Opened,
    TargetMissing,
    ShuttingDown,
    Failed,
    Superseded
}

public sealed record SearchNavigationResult(
    SearchNavigationOutcome Outcome,
    string? ErrorCode = null,
    long NavigationVersion = 0,
    long LibrarySelectionRequestGeneration = 0,
    long LibrarySelectionGeneration = 0);

public interface ISearchNavigationAdapter
{
    Task<SearchNavigationResult> OpenSearchPageAsync(
        CancellationToken cancellationToken);

    Task<SearchNavigationResult> OpenResultAsync(
        UnifiedSearchItem item,
        CancellationToken cancellationToken);

    Task<SearchNavigationResult> OpenGroupAsync(
        string query,
        UnifiedSearchGroupKind group,
        CancellationToken cancellationToken);

    Task<SearchNavigationResult> OpenActivityPageAsync(
        CancellationToken cancellationToken);

    Task<SearchNavigationResult> OpenInboxItemAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken);
}

public interface IScopedSearchNavigationAdapter
    : ISearchNavigationAdapter
{
    Task<SearchNavigationResult> OpenGroupWithLibrarySearchScopeAsync(
        string query,
        UnifiedSearchGroupKind group,
        LibrarySearchScope librarySearchScope,
        CancellationToken cancellationToken);
}

public interface ISoftwareImportNavigationAdapter
{
    Task<SearchNavigationResult> OpenSoftwareImportAssetAsync(
        Guid importOperationId,
        Guid assetId,
        CancellationToken cancellationToken);
}

public interface ILibraryAssetNavigationAdapter
{
    Task<SearchNavigationResult> OpenLibraryAssetAsync(
        Guid assetId,
        CancellationToken cancellationToken);
}

public interface ITaxonomyLibraryNavigationAdapter
{
    Task<SearchNavigationResult> OpenTaxonomyLibraryAsync(
        TaxonomyKind kind,
        Guid termId,
        string displayName,
        CancellationToken cancellationToken);
}

internal interface ISearchTargetSelection
{
    Task<string?> OpenAsync(
        UnifiedSearchItem item,
        CancellationToken cancellationToken);

    Task<string?> OpenGroupAsync(
        string query,
        UnifiedSearchGroupKind group,
        CancellationToken cancellationToken);

    Task<string?> OpenGroupWithLibrarySearchScopeAsync(
        string query,
        UnifiedSearchGroupKind group,
        LibrarySearchScope librarySearchScope,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException(
            "Scoped search navigation is unavailable.");

    Task<string?> OpenTaxonomyLibraryAsync(
        TaxonomyKind kind,
        Guid termId,
        string displayName,
        Func<bool> isNavigationCurrent,
        CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    Task<string?> OpenInboxAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken);

    Task<string?> OpenLibraryAssetAsync(
        Guid assetId,
        CancellationToken cancellationToken);

    bool IsLibrarySelectionCurrent(Guid assetId) => false;

    bool PublishLibrarySelectionPresentation(Guid assetId) => false;

    bool PublishLibrarySelectionPresentation(
        Guid assetId,
        out long requestGeneration,
        out long selectionGeneration)
    {
        requestGeneration = 0;
        selectionGeneration = 0;
        return PublishLibrarySelectionPresentation(assetId);
    }

    bool RevertLibrarySelectionPresentation() => false;
}

internal sealed class SearchTargetSelection : ISearchTargetSelection
{
    private readonly Func<
        Guid,
        CancellationToken,
        Task<LibraryProgrammaticSelectionRequest?>> _library;
    private readonly Func<Guid, CancellationToken, Task<bool>> _inbox;
    private readonly Func<
        Guid,
        TaxonomyKind,
        CancellationToken,
        Task<bool>> _taxonomy;
    private readonly Func<string, CancellationToken, Task> _librarySearch;
    private readonly Func<
        string,
        LibrarySearchScope,
        CancellationToken,
        Task> _libraryScopedSearch;
    private readonly Func<string, CancellationToken, Task> _inboxSearch;
    private readonly Func<
        string,
        TaxonomyKind,
        CancellationToken,
        Task> _taxonomySearch;
    private readonly Func<
        TaxonomyKind,
        Guid,
        string,
        Func<bool>,
        CancellationToken,
        Task>? _libraryTaxonomyListing;
    private readonly Func<LibraryProgrammaticSelectionRequest, bool>
        _isLibrarySelectionCurrent;
    private readonly Func<LibraryProgrammaticSelectionRequest, bool>
        _publishLibrarySelectionPresentation;
    private readonly Func<LibraryProgrammaticSelectionRequest, bool>
        _revertLibrarySelectionPresentation;
    private LibraryProgrammaticSelectionRequest? _pendingLibrarySelection;

    public SearchTargetSelection(
        InboxViewModel inbox,
        LibraryViewModel library,
        TaxonomyViewModel taxonomy)
        : this(
            (library ?? throw new ArgumentNullException(nameof(library)))
                .OpenSearchTargetSelectionAsync,
            (inbox ?? throw new ArgumentNullException(nameof(inbox)))
                .OpenSearchTargetAsync,
            (taxonomy ?? throw new ArgumentNullException(nameof(taxonomy)))
                .OpenSearchTargetAsync,
            (query, cancellationToken) =>
                library.OpenSearchListingAsync(
                    query,
                    cancellationToken),
            inbox.OpenSearchListingAsync,
            taxonomy.OpenSearchListingAsync,
            (query, librarySearchScope, cancellationToken) =>
                library.OpenSearchListingAsync(
                    query,
                    librarySearchScope,
                    cancellationToken),
            library.IsProgrammaticSelectionRequestCurrent,
            library.PublishProgrammaticSelection,
            library.TryRevertProgrammaticSelection,
            (kind, termId, displayName, isNavigationCurrent, cancellationToken) =>
                library.OpenTaxonomyListingAsync(
                    kind,
                    termId,
                    displayName,
                    isNavigationCurrent,
                    cancellationToken))
    {
    }

    internal SearchTargetSelection(
        Func<
            Guid,
            CancellationToken,
            Task<LibraryProgrammaticSelectionRequest?>> library,
        Func<Guid, CancellationToken, Task<bool>> inbox,
        Func<Guid, TaxonomyKind, CancellationToken, Task<bool>> taxonomy,
        Func<string, CancellationToken, Task> librarySearch,
        Func<string, CancellationToken, Task> inboxSearch,
        Func<string, TaxonomyKind, CancellationToken, Task> taxonomySearch,
        Func<
            string,
            LibrarySearchScope,
            CancellationToken,
            Task>? libraryScopedSearch = null,
        Func<LibraryProgrammaticSelectionRequest, bool>?
            isLibrarySelectionCurrent = null,
        Func<LibraryProgrammaticSelectionRequest, bool>?
            publishLibrarySelectionPresentation = null,
        Func<LibraryProgrammaticSelectionRequest, bool>?
            revertLibrarySelectionPresentation = null,
        Func<
            TaxonomyKind,
            Guid,
            string,
            Func<bool>,
            CancellationToken,
            Task>? libraryTaxonomyListing = null)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _taxonomy = taxonomy
            ?? throw new ArgumentNullException(nameof(taxonomy));
        _librarySearch = librarySearch
            ?? throw new ArgumentNullException(nameof(librarySearch));
        _libraryScopedSearch = libraryScopedSearch
            ?? ((query, _, cancellationToken) =>
                _librarySearch(query, cancellationToken));
        _inboxSearch = inboxSearch
            ?? throw new ArgumentNullException(nameof(inboxSearch));
        _taxonomySearch = taxonomySearch
            ?? throw new ArgumentNullException(nameof(taxonomySearch));
        _isLibrarySelectionCurrent = isLibrarySelectionCurrent
            ?? (static _ => false);
        _publishLibrarySelectionPresentation =
            publishLibrarySelectionPresentation
            ?? (static _ => false);
        _revertLibrarySelectionPresentation =
            revertLibrarySelectionPresentation
            ?? (static _ => false);
        _libraryTaxonomyListing = libraryTaxonomyListing;
    }

    public async Task<string?> OpenAsync(
        UnifiedSearchItem item,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        _pendingLibrarySelection = null;
        switch (item.Group)
        {
            case UnifiedSearchGroupKind.Library:
                _pendingLibrarySelection = await _library(
                    item.Id,
                    cancellationToken);
                return _pendingLibrarySelection is null
                    ? null
                    : "library";
            case UnifiedSearchGroupKind.Inbox:
                return await _inbox(
                        item.Id,
                        cancellationToken)
                    ? "inbox"
                    : null;
            case UnifiedSearchGroupKind.Authors:
                return item.TaxonomyKind == TaxonomyKind.Author
                    && await _taxonomy(
                        item.Id,
                        TaxonomyKind.Author,
                        cancellationToken)
                        ? "taxonomy"
                        : null;
            case UnifiedSearchGroupKind.Series:
                return item.TaxonomyKind == TaxonomyKind.Series
                    && await _taxonomy(
                        item.Id,
                        TaxonomyKind.Series,
                        cancellationToken)
                        ? "taxonomy"
                        : null;
            case UnifiedSearchGroupKind.Tags:
                return item.TaxonomyKind == TaxonomyKind.Tag
                    && await _taxonomy(
                        item.Id,
                        TaxonomyKind.Tag,
                        cancellationToken)
                        ? "taxonomy"
                        : null;
            default:
                return null;
        }
    }

    public async Task<string?> OpenGroupAsync(
        string query,
        UnifiedSearchGroupKind group,
        CancellationToken cancellationToken)
    {
        _pendingLibrarySelection = null;
        return await OpenGroupWithLibrarySearchScopeAsync(
            query,
            group,
            LibrarySearchScope.Names,
            cancellationToken);
    }

    public async Task<string?> OpenGroupWithLibrarySearchScopeAsync(
        string query,
        UnifiedSearchGroupKind group,
        LibrarySearchScope librarySearchScope,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (!Enum.IsDefined(librarySearchScope))
            throw new ArgumentOutOfRangeException(nameof(librarySearchScope));
        _pendingLibrarySelection = null;
        switch (group)
        {
            case UnifiedSearchGroupKind.Library:
                await _libraryScopedSearch(
                    query,
                    librarySearchScope,
                    cancellationToken);
                return "library";
            case UnifiedSearchGroupKind.Inbox:
                await _inboxSearch(query, cancellationToken);
                return "inbox";
            case UnifiedSearchGroupKind.Authors:
                await _taxonomySearch(
                    query,
                    TaxonomyKind.Author,
                    cancellationToken);
                return "taxonomy";
            case UnifiedSearchGroupKind.Series:
                await _taxonomySearch(
                    query,
                    TaxonomyKind.Series,
                    cancellationToken);
                return "taxonomy";
            case UnifiedSearchGroupKind.Tags:
                await _taxonomySearch(
                    query,
                    TaxonomyKind.Tag,
                    cancellationToken);
                return "taxonomy";
            default:
                return null;
        }
    }

    public async Task<string?> OpenInboxAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        _pendingLibrarySelection = null;
        if (inboxItemId == Guid.Empty)
            return null;
        return await _inbox(inboxItemId, cancellationToken)
            ? "inbox"
            : null;
    }

    public async Task<string?> OpenLibraryAssetAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        _pendingLibrarySelection = null;
        if (assetId == Guid.Empty)
            return null;
        _pendingLibrarySelection = await _library(
            assetId,
            cancellationToken);
        return _pendingLibrarySelection is null
            ? null
            : "library";
    }

    public async Task<string?> OpenTaxonomyLibraryAsync(
        TaxonomyKind kind,
        Guid termId,
        string displayName,
        Func<bool> isNavigationCurrent,
        CancellationToken cancellationToken)
    {
        _pendingLibrarySelection = null;
        if (!Enum.IsDefined(kind)
            || kind is not (
            TaxonomyKind.Author
            or TaxonomyKind.Series
            or TaxonomyKind.Tag)
            || termId == Guid.Empty
            || string.IsNullOrWhiteSpace(displayName)
            || _libraryTaxonomyListing is null)
        {
            return null;
        }
        await _libraryTaxonomyListing(
            kind,
            termId,
            displayName.Trim(),
            isNavigationCurrent,
            cancellationToken);
        return "library";
    }

    public bool IsLibrarySelectionCurrent(Guid assetId) =>
        _pendingLibrarySelection is
            {
                AssetId: var pendingAssetId
            } pending
        && assetId != Guid.Empty
        && pendingAssetId == assetId
        && _isLibrarySelectionCurrent(pending);

    public bool PublishLibrarySelectionPresentation(Guid assetId)
    {
        if (_pendingLibrarySelection is not
                {
                    AssetId: var pendingAssetId
                } pending
            || assetId == Guid.Empty
            || pendingAssetId != assetId
            || !_publishLibrarySelectionPresentation(pending))
        {
            return false;
        }

        _pendingLibrarySelection = null;
        return true;
    }

    public bool PublishLibrarySelectionPresentation(
        Guid assetId,
        out long requestGeneration,
        out long selectionGeneration)
    {
        requestGeneration = 0;
        selectionGeneration = 0;
        if (_pendingLibrarySelection is not
                {
                    AssetId: var pendingAssetId
                } pending
            || assetId == Guid.Empty
            || pendingAssetId != assetId
            || !_publishLibrarySelectionPresentation(pending))
        {
            return false;
        }

        requestGeneration = pending.RequestGeneration;
        selectionGeneration = pending.SelectionGeneration;
        _pendingLibrarySelection = null;
        return true;
    }

    public bool RevertLibrarySelectionPresentation()
    {
        LibraryProgrammaticSelectionRequest? pending =
            _pendingLibrarySelection;
        _pendingLibrarySelection = null;
        return pending is { } request
            && _revertLibrarySelectionPresentation(request);
    }
}

internal sealed class SearchNavigationAdapter(
    IMetadataEditorRegistry editorRegistry,
    IUiWriteGate uiWrites,
    ShellViewModel shell,
    ISearchTargetSelection targetSelection,
    IRecentSoftwareImportService? softwareImports = null,
    ITaxonomyLookup? taxonomyLookup = null)
    : IScopedSearchNavigationAdapter,
        ISoftwareImportNavigationAdapter,
        ILibraryAssetNavigationAdapter,
        ITaxonomyLibraryNavigationAdapter
{
    private readonly SemaphoreSlim _navigationGate = new(1, 1);

    public Task<SearchNavigationResult> OpenSearchPageAsync(
        CancellationToken cancellationToken) =>
        NavigateAsync(
            (_, _) => Task.FromResult<string?>("search"),
            cancellationToken);

    public Task<SearchNavigationResult> OpenResultAsync(
        UnifiedSearchItem item,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        return NavigateAsync(
            (_, token) => targetSelection.OpenAsync(item, token),
            cancellationToken,
            librarySelectionAssetId:
                item.Group == UnifiedSearchGroupKind.Library
                    ? item.Id
                    : null);
    }

    public Task<SearchNavigationResult> OpenTaxonomyLibraryAsync(
        TaxonomyKind kind,
        Guid termId,
        string displayName,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(kind)
            || kind is not (
            TaxonomyKind.Author
            or TaxonomyKind.Series
            or TaxonomyKind.Tag)
            || termId == Guid.Empty
            || string.IsNullOrWhiteSpace(displayName))
        {
            return Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing,
                "desktop.search.taxonomy_identity_invalid"));
        }
        return NavigateAsync(
            async (pageNavigationVersion, token) =>
            {
                if (taxonomyLookup is null)
                    return null;
                IReadOnlyList<TaxonomyReferenceValidationResult> results =
                    await taxonomyLookup.ValidateReferencesAsync(
                        [(kind, termId)],
                        token);
                if (results.Count != 1
                    || !results[0].Succeeded
                    || results[0].Kind != kind
                    || results[0].Id != termId)
                {
                    return null;
                }
                token.ThrowIfCancellationRequested();
                if (!shell.IsPageNavigationCurrent(
                        pageNavigationVersion))
                {
                    return null;
                }
                try
                {
                    return await targetSelection.OpenTaxonomyLibraryAsync(
                        kind,
                        termId,
                        displayName.Trim(),
                        () => shell.IsPageNavigationCurrent(
                            pageNavigationVersion),
                        token);
                }
                catch (InvalidOperationException)
                    when (!shell.IsPageNavigationCurrent(
                        pageNavigationVersion))
                {
                    return null;
                }
            },
            cancellationToken);
    }

    public Task<SearchNavigationResult> OpenGroupAsync(
        string query,
        UnifiedSearchGroupKind group,
        CancellationToken cancellationToken) =>
        OpenGroupWithLibrarySearchScopeAsync(
            query,
            group,
            LibrarySearchScope.Names,
            cancellationToken);

    public Task<SearchNavigationResult>
        OpenGroupWithLibrarySearchScopeAsync(
        string query,
        UnifiedSearchGroupKind group,
        LibrarySearchScope librarySearchScope,
        CancellationToken cancellationToken) =>
        NavigateAsync(
            (_, token) =>
                targetSelection.OpenGroupWithLibrarySearchScopeAsync(
                query,
                group,
                librarySearchScope,
                token),
            cancellationToken);

    public Task<SearchNavigationResult> OpenActivityPageAsync(
        CancellationToken cancellationToken) =>
        NavigateAsync(
            (_, _) => Task.FromResult<string?>("activity"),
            cancellationToken);

    public Task<SearchNavigationResult> OpenInboxItemAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken) =>
        NavigateAsync(
            (_, token) => targetSelection.OpenInboxAsync(
                inboxItemId,
                token),
            cancellationToken);

    public Task<SearchNavigationResult> OpenLibraryAssetAsync(
        Guid assetId,
        CancellationToken cancellationToken) =>
        assetId == Guid.Empty
            ? Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing,
                "desktop.navigation.invalid_asset"))
            : NavigateAsync(
                (_, token) => targetSelection.OpenLibraryAssetAsync(
                    assetId,
                    token),
                cancellationToken,
                librarySelectionAssetId: assetId);

    public Task<SearchNavigationResult> OpenSoftwareImportAssetAsync(
        Guid importOperationId,
        Guid assetId,
        CancellationToken cancellationToken) =>
        NavigateAsync(
            async (pageNavigationVersion, token) =>
            {
                IRecentSoftwareImportService? service = softwareImports;
                if (service is null
                    || !await service.ValidateLibraryNavigationAsync(
                        importOperationId,
                        assetId,
                        token))
                {
                    return null;
                }
                token.ThrowIfCancellationRequested();
                if (!shell.IsPageNavigationCurrent(
                        pageNavigationVersion))
                {
                    return null;
                }
                return await targetSelection.OpenLibraryAssetAsync(
                    assetId,
                    token);
            },
            cancellationToken,
            librarySelectionAssetId: assetId);

    private async Task<SearchNavigationResult> NavigateAsync(
        Func<long, CancellationToken, Task<string?>> openTarget,
        CancellationToken cancellationToken,
        Guid? librarySelectionAssetId = null)
    {
        long hostGeneration = shell.HostBindingGeneration;
        long pageNavigationVersion = shell.BeginPageNavigation();
        await _navigationGate.WaitAsync(cancellationToken);
        try
        {
            if (hostGeneration != shell.HostBindingGeneration)
                return Superseded(pageNavigationVersion);

            IMediaOperationLease? write = null;
            bool pageNavigationCommitted = false;
            try
            {
                write = uiWrites.Begin(cancellationToken);
                CancellationToken operationToken =
                    write.CancellationToken;
                try
                {
                    await editorRegistry.FlushAllAsync(operationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                    when (operationToken.IsCancellationRequested)
                {
                    return ShuttingDown(pageNavigationVersion);
                }
                catch
                {
                    return new(
                        SearchNavigationOutcome.Failed,
                        "desktop.search.metadata_flush_failed",
                        pageNavigationVersion);
                }

                if (operationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return ShuttingDown(pageNavigationVersion);
                }
                if (hostGeneration != shell.HostBindingGeneration
                    || !shell.IsPageNavigationCurrent(pageNavigationVersion))
                {
                    return Superseded(pageNavigationVersion);
                }
                string? pageKey = await openTarget(
                    pageNavigationVersion,
                    operationToken);
                if (operationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return ShuttingDown(pageNavigationVersion);
                }
                if (hostGeneration != shell.HostBindingGeneration
                    || !shell.IsPageNavigationCurrent(pageNavigationVersion))
                {
                    return Superseded(pageNavigationVersion);
                }
                if (pageKey is null)
                {
                    return new(
                        SearchNavigationOutcome.TargetMissing,
                        "desktop.search.target_missing",
                        pageNavigationVersion);
                }
                if (librarySelectionAssetId is Guid selectionAssetId
                    && !targetSelection.IsLibrarySelectionCurrent(
                        selectionAssetId))
                {
                    return new(
                        SearchNavigationOutcome.TargetMissing,
                        "desktop.search.target_missing",
                        pageNavigationVersion);
                }

                if (!shell.TryCommitPageNavigation(
                        pageNavigationVersion,
                        pageKey))
                {
                    return Superseded(pageNavigationVersion);
                }
                pageNavigationCommitted = true;
                long publishedRequestGeneration = 0;
                long publishedSelectionGeneration = 0;
                if (librarySelectionAssetId is Guid publishedAssetId
                    && !targetSelection
                        .PublishLibrarySelectionPresentation(
                            publishedAssetId,
                            out publishedRequestGeneration,
                            out publishedSelectionGeneration))
                {
                    return new(
                        SearchNavigationOutcome.Failed,
                        "desktop.search.selection_presentation_failed",
                        pageNavigationVersion);
                }
                return new(
                    SearchNavigationOutcome.Opened,
                    NavigationVersion: pageNavigationVersion,
                    LibrarySelectionRequestGeneration:
                        publishedRequestGeneration,
                    LibrarySelectionGeneration:
                        publishedSelectionGeneration);
            }
            catch (MediaOperationRejectedException)
            {
                return new(
                    SearchNavigationOutcome.ShuttingDown,
                    "desktop.search.shutting_down",
                    pageNavigationVersion);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
                when (write?.CancellationToken.IsCancellationRequested
                    == true)
            {
                return ShuttingDown(pageNavigationVersion);
            }
            catch
            {
                return new(
                    SearchNavigationOutcome.Failed,
                    "desktop.search.navigation_failed",
                    pageNavigationVersion);
            }
            finally
            {
                try
                {
                    if (write is not null)
                        await write.DisposeAsync();
                }
                finally
                {
                    if (librarySelectionAssetId.HasValue
                        && !pageNavigationCommitted)
                    {
                        targetSelection
                            .RevertLibrarySelectionPresentation();
                    }
                }
            }
        }
        finally
        {
            _navigationGate.Release();
        }
    }

    private static SearchNavigationResult ShuttingDown(long navigationVersion) =>
        new(
            SearchNavigationOutcome.ShuttingDown,
            "desktop.search.shutting_down",
            navigationVersion);

    private static SearchNavigationResult Superseded(long navigationVersion) =>
        new(
            SearchNavigationOutcome.Superseded,
            "desktop.search.navigation_superseded",
            navigationVersion);
}
