using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Search;

public sealed class SearchTargetSelectionTests
{
    [Fact]
    public async Task Library_result_opens_the_library_consumer_with_stable_id()
    {
        Guid id = Guid.NewGuid();
        Guid? openedId = null;
        SearchTargetSelection selection = Selection(
            library: (targetId, _) =>
            {
                openedId = targetId;
                return Task.FromResult<
                    LibraryProgrammaticSelectionRequest?>(
                    new(targetId, 1, 1));
            });

        string? pageKey = await selection.OpenAsync(
            Item(UnifiedSearchGroupKind.Library, id),
            TestContext.Current.CancellationToken);

        Assert.Equal("library", pageKey);
        Assert.Equal(id, openedId);
    }

    [Fact]
    public async Task Library_result_publishes_or_reverts_the_exact_selection_owner()
    {
        Guid id = Guid.NewGuid();
        var candidate = new LibraryProgrammaticSelectionRequest(
            id,
            RequestGeneration: 17,
            SelectionGeneration: 23);
        var published = new List<LibraryProgrammaticSelectionRequest>();
        var reverted = new List<LibraryProgrammaticSelectionRequest>();
        SearchTargetSelection selection = Selection(
            library: (_, _) => Task.FromResult<
                LibraryProgrammaticSelectionRequest?>(candidate),
            isLibrarySelectionCurrent: current =>
                current == candidate,
            publishLibrarySelectionPresentation: current =>
            {
                published.Add(current);
                return true;
            },
            revertLibrarySelectionPresentation: current =>
            {
                reverted.Add(current);
                return true;
            });

        Assert.Equal(
            "library",
            await selection.OpenAsync(
                Item(UnifiedSearchGroupKind.Library, id),
                TestContext.Current.CancellationToken));
        Assert.True(selection.IsLibrarySelectionCurrent(id));
        Assert.True(selection.PublishLibrarySelectionPresentation(
            id,
            out long requestGeneration,
            out long selectionGeneration));
        Assert.Equal(17, requestGeneration);
        Assert.Equal(23, selectionGeneration);
        Assert.False(selection.PublishLibrarySelectionPresentation(id));
        Assert.Equal([candidate], published);

        Assert.Equal(
            "library",
            await selection.OpenLibraryAssetAsync(
                id,
                TestContext.Current.CancellationToken));
        Assert.True(selection.RevertLibrarySelectionPresentation());
        Assert.False(selection.RevertLibrarySelectionPresentation());
        Assert.Equal([candidate], reverted);
    }

    [Fact]
    public async Task Inbox_result_missing_from_page_does_not_select_a_page()
    {
        SearchTargetSelection selection = Selection(
            inbox: static (_, _) => Task.FromResult(false));

        string? pageKey = await selection.OpenAsync(
            Item(UnifiedSearchGroupKind.Inbox, Guid.NewGuid()),
            TestContext.Current.CancellationToken);

        Assert.Null(pageKey);
    }

    [Fact]
    public async Task Taxonomy_group_passes_its_exact_kind_to_the_consumer()
    {
        Guid id = Guid.NewGuid();
        TaxonomyKind? openedKind = null;
        SearchTargetSelection selection = Selection(
            taxonomy: (targetId, kind, _) =>
            {
                Assert.Equal(id, targetId);
                openedKind = kind;
                return Task.FromResult(true);
            });

        string? pageKey = await selection.OpenAsync(
            Item(
                UnifiedSearchGroupKind.Series,
                id,
                TaxonomyKind.Series),
            TestContext.Current.CancellationToken);

        Assert.Equal("taxonomy", pageKey);
        Assert.Equal(TaxonomyKind.Series, openedKind!.Value);
    }

    [Fact]
    public async Task Taxonomy_group_rejects_an_inconsistent_returned_kind_before_opening()
    {
        int calls = 0;
        SearchTargetSelection selection = Selection(
            taxonomy: (_, _, _) =>
            {
                calls++;
                return Task.FromResult(true);
            });

        string? pageKey = await selection.OpenAsync(
            Item(
                UnifiedSearchGroupKind.Authors,
                Guid.NewGuid(),
                TaxonomyKind.Tag),
            TestContext.Current.CancellationToken);

        Assert.Null(pageKey);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Missing_page_target_is_reported_without_partial_page_key()
    {
        SearchTargetSelection selection = Selection(
            taxonomy: static (_, _, _) => Task.FromResult(false));

        string? pageKey = await selection.OpenAsync(
            Item(
                UnifiedSearchGroupKind.Tags,
                Guid.NewGuid(),
                TaxonomyKind.Tag),
            TestContext.Current.CancellationToken);

        Assert.Null(pageKey);
    }

    [Fact]
    public async Task Group_search_preserves_application_returned_literal_query()
    {
        const string query = "双  空格\u3000标题";
        string? openedQuery = null;
        SearchTargetSelection selection = Selection(
            librarySearch: (text, _) =>
            {
                openedQuery = text;
                return Task.CompletedTask;
            });

        string? pageKey = await selection.OpenGroupAsync(
            query,
            UnifiedSearchGroupKind.Library,
            TestContext.Current.CancellationToken);

        Assert.Equal("library", pageKey);
        Assert.Equal(query, openedQuery);
    }

    [Fact]
    public async Task Library_group_search_preserves_the_submitted_music_scope()
    {
        LibrarySearchScope? openedScope = null;
        SearchTargetSelection selection = Selection(
            libraryScopedSearch: (_, scope, _) =>
            {
                openedScope = scope;
                return Task.CompletedTask;
            });

        string? pageKey =
            await selection.OpenGroupWithLibrarySearchScopeAsync(
            "artist",
            UnifiedSearchGroupKind.Library,
            LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);

        Assert.Equal("library", pageKey);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            openedScope);
    }

    [Fact]
    public async Task Inbox_group_search_opens_the_inbox_consumer()
    {
        const string query = "待处理  项目";
        string? openedQuery = null;
        SearchTargetSelection selection = Selection(
            inboxSearch: (text, _) =>
            {
                openedQuery = text;
                return Task.CompletedTask;
            });

        string? pageKey = await selection.OpenGroupAsync(
            query,
            UnifiedSearchGroupKind.Inbox,
            TestContext.Current.CancellationToken);

        Assert.Equal("inbox", pageKey);
        Assert.Equal(query, openedQuery);
    }

    [Theory]
    [InlineData(UnifiedSearchGroupKind.Authors, TaxonomyKind.Author)]
    [InlineData(UnifiedSearchGroupKind.Series, TaxonomyKind.Series)]
    [InlineData(UnifiedSearchGroupKind.Tags, TaxonomyKind.Tag)]
    public async Task Taxonomy_group_search_opens_the_exact_taxonomy_kind(
        UnifiedSearchGroupKind group,
        TaxonomyKind expectedKind)
    {
        const string query = "词条\u3000项目";
        string? openedQuery = null;
        TaxonomyKind? openedKind = null;
        SearchTargetSelection selection = Selection(
            taxonomySearch: (text, kind, _) =>
            {
                openedQuery = text;
                openedKind = kind;
                return Task.CompletedTask;
            });

        string? pageKey = await selection.OpenGroupAsync(
            query,
            group,
            TestContext.Current.CancellationToken);

        Assert.Equal("taxonomy", pageKey);
        Assert.Equal(query, openedQuery);
        Assert.Equal(expectedKind, openedKind!.Value);
    }

    [Fact]
    public void Matching_request_and_stable_id_own_cleanup()
    {
        Guid targetId = Guid.NewGuid();
        Assert.True(SearchSelectionOwnership.StillOwns(
            4,
            4,
            targetId,
            targetId,
            targetId));
    }

    [Fact]
    public void Newer_user_selection_generation_blocks_cleanup()
    {
        Guid targetId = Guid.NewGuid();
        Assert.False(SearchSelectionOwnership.StillOwns(
            4,
            5,
            targetId,
            targetId,
            targetId));
    }

    [Fact]
    public void Different_selected_identity_blocks_cleanup()
    {
        Guid targetId = Guid.NewGuid();
        Assert.False(SearchSelectionOwnership.StillOwns(
            4,
            4,
            targetId,
            Guid.NewGuid(),
            Guid.NewGuid()));
    }

    private static SearchTargetSelection Selection(
        Func<
            Guid,
            CancellationToken,
            Task<LibraryProgrammaticSelectionRequest?>>? library = null,
        Func<Guid, CancellationToken, Task<bool>>? inbox = null,
        Func<Guid, TaxonomyKind, CancellationToken, Task<bool>>? taxonomy = null,
        Func<string, CancellationToken, Task>? librarySearch = null,
        Func<string, CancellationToken, Task>? inboxSearch = null,
        Func<string, TaxonomyKind, CancellationToken, Task>? taxonomySearch = null,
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
            revertLibrarySelectionPresentation = null) =>
        new(
            library ?? (static (_, _) => Task.FromResult<
                LibraryProgrammaticSelectionRequest?>(null)),
            inbox ?? (static (_, _) => Task.FromResult(false)),
            taxonomy ?? (static (_, _, _) => Task.FromResult(false)),
            librarySearch ?? (static (_, _) => Task.CompletedTask),
            inboxSearch ?? (static (_, _) => Task.CompletedTask),
            taxonomySearch ?? (static (_, _, _) => Task.CompletedTask),
            libraryScopedSearch,
            isLibrarySelectionCurrent,
            publishLibrarySelectionPresentation,
            revertLibrarySelectionPresentation);

    private static UnifiedSearchItem Item(
        UnifiedSearchGroupKind group,
        Guid id,
        TaxonomyKind? kind = null) =>
        new(group, id, "Result", 1, TaxonomyKind: kind);
}
