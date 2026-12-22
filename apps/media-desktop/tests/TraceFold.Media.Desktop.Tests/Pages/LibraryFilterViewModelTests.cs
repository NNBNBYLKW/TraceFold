using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibraryFilterViewModelTests
{
    [Fact]
    public void Missing_author_clears_selected_author_terms_in_the_draft()
    {
        var filter = CreateFilter();
        filter.Authors.Select(Term(TaxonomyKind.Author, "Alice"));

        filter.MissingAuthors = true;

        Assert.Empty(filter.Authors.SelectedTerms);
        Assert.True(filter.MissingAuthors);
    }

    [Fact]
    public void Selecting_author_clears_the_missing_author_draft()
    {
        var filter = CreateFilter();
        filter.MissingAuthors = true;

        filter.Authors.Select(Term(TaxonomyKind.Author, "Alice"));

        Assert.False(filter.MissingAuthors);
        Assert.Single(filter.Authors.SelectedTerms);
    }

    [Fact]
    public void Cancel_discards_draft_without_changing_applied_chips()
    {
        var filter = CreateFilter();
        filter.BeginEdit();
        filter.MissingTags = true;
        filter.CancelDraft();

        Assert.False(filter.AppliedQuery.MissingTags);
        Assert.Empty(filter.ActiveChips);
    }

    [Fact]
    public void Apply_builds_chips_and_removing_one_updates_applied_query()
    {
        var filter = CreateFilter();
        TaxonomyTermDto author = Term(TaxonomyKind.Author, "Alice");
        filter.Authors.Select(author);
        filter.MissingTags = true;

        LibraryQuery applied = filter.ApplyDraft();
        LibraryFilterChipViewModel authorChip = Assert.Single(
            filter.ActiveChips,
            chip => chip.Key == $"author:{author.Id:N}");

        authorChip.Remove();

        Assert.Equal([author.Id], applied.AuthorIds);
        Assert.Empty(filter.AppliedQuery.AuthorIds);
        Assert.True(filter.AppliedQuery.MissingTags);
    }

    [Fact]
    public void Comic_filter_is_a_real_media_query_and_localized_chip()
    {
        LibraryFilterViewModel filter = CreateFilter();
        filter.Media = LibraryMediaFilter.Comic;

        LibraryQuery applied = filter.ApplyDraft();

        Assert.Equal(LibraryMediaFilter.Comic, applied.Media);
        LibraryFilterChipViewModel chip =
            Assert.Single(filter.ActiveChips);
        Assert.Contains("漫画", chip.Label, StringComparison.Ordinal);
    }

    [Fact]
    public void Audio_filter_is_a_real_media_query_and_localized_chip()
    {
        LibraryFilterViewModel filter = CreateFilter();
        filter.Media = LibraryMediaFilter.Audio;

        LibraryQuery applied = filter.ApplyDraft();

        Assert.Equal(LibraryMediaFilter.Audio, applied.Media);
        LibraryFilterChipViewModel chip =
            Assert.Single(filter.ActiveChips);
        Assert.Contains("音频", chip.Label, StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_progress_filters_keep_legacy_and_resume_chips_distinct()
    {
        LibraryFilterViewModel filter = CreateFilter();
        filter.ReadingProgress =
            LibraryReadingProgressFilter.InProgress;
        filter.ApplyDraft();

        Assert.Contains(
            "阅读中",
            Assert.Single(
                filter.ActiveChips,
                chip => chip.Key == "reading-progress").Label,
            StringComparison.Ordinal);

        filter.BeginEdit();
        filter.ReadingProgress =
            LibraryReadingProgressFilter.HasSavedPosition;
        filter.ApplyDraft();

        Assert.Contains(
            "有续读位置",
            Assert.Single(
                filter.ActiveChips,
                chip => chip.Key == "reading-progress").Label,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Music_tag_search_scope_is_a_resettable_applied_condition()
    {
        LibraryFilterViewModel filter = CreateFilter();
        filter.SearchScope = LibrarySearchScope.NamesAndMusicTags;

        LibraryQuery applied = filter.ApplyDraft();
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            applied.SearchScope);
        LibraryFilterChipViewModel chip = Assert.Single(
            filter.ActiveChips,
            candidate => candidate.Key == "search-scope");
        Assert.Contains("音乐标签", chip.Label, StringComparison.Ordinal);

        LibraryQuery searched = filter.UpdateSearch("Lantern");
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            searched.SearchScope);

        chip.Remove();

        Assert.Equal(
            LibrarySearchScope.Names,
            filter.AppliedQuery.SearchScope);
        Assert.DoesNotContain(
            filter.ActiveChips,
            candidate => candidate.Key == "search-scope");
    }

    [Fact]
    public void Lifecycle_filter_survives_search_and_sort_until_its_chip_is_removed()
    {
        LibraryFilterViewModel filter = CreateFilter();
        filter.LifecycleState = LibraryLifecycleState.Archived;

        LibraryQuery applied = filter.ApplyDraft();
        Assert.Equal(LibraryLifecycleState.Archived, applied.LifecycleState);
        LibraryFilterChipViewModel chip = Assert.Single(
            filter.ActiveChips,
            candidate => candidate.Key == "lifecycle");
        Assert.Contains("已归档", chip.Label, StringComparison.Ordinal);

        LibraryQuery searched = filter.UpdateSearch("volume");
        Assert.Equal(LibraryLifecycleState.Archived, searched.LifecycleState);
        LibraryQuery sorted = filter.UpdateSort(
            LibrarySortField.DisplayName,
            LibrarySortDirection.Ascending);
        Assert.Equal(LibraryLifecycleState.Archived, sorted.LifecycleState);

        chip.Remove();

        Assert.Equal(
            LibraryLifecycleState.Active,
            filter.AppliedQuery.LifecycleState);
        Assert.DoesNotContain(
            filter.ActiveChips,
            candidate => candidate.Key == "lifecycle");
    }

    [Fact]
    public void Empty_results_reset_clears_search_without_changing_clear_all_contract()
    {
        LibraryFilterViewModel filter = CreateFilter();
        filter.LifecycleState = LibraryLifecycleState.Archived;
        filter.Media = LibraryMediaFilter.Comic;
        filter.MissingTags = true;
        filter.ApplyDraft();
        filter.UpdateSearch("volume");
        filter.UpdateSort(
            LibrarySortField.ActualFilename,
            LibrarySortDirection.Descending);

        LibraryQuery clearAll = filter.BuildClearedQuery();
        LibraryQuery reset = filter.BuildEmptyResultsResetQuery();

        Assert.Equal("volume", clearAll.SearchText);
        Assert.Equal(LibraryMediaFilter.All, clearAll.Media);
        Assert.Equal(LibraryLifecycleState.Active, clearAll.LifecycleState);
        Assert.False(clearAll.MissingTags);
        Assert.Equal(
            LibrarySortField.ActualFilename,
            clearAll.SortField);
        Assert.Equal(
            LibrarySortDirection.Descending,
            clearAll.SortDirection);

        Assert.Null(reset.SearchText);
        Assert.Equal(LibraryMediaFilter.All, reset.Media);
        Assert.Equal(LibraryLifecycleState.Active, reset.LifecycleState);
        Assert.False(reset.MissingTags);
        Assert.Equal(
            LibrarySortField.ActualFilename,
            reset.SortField);
        Assert.Equal(
            LibrarySortDirection.Descending,
            reset.SortDirection);
    }

    [Fact]
    public async Task Term_search_never_creates_free_text_taxonomy()
    {
        TaxonomyTermDto existing = Term(TaxonomyKind.Tag, "Nature");
        var taxonomy = new StubTaxonomySearchService(existing);
        var filter = new LibraryFilterViewModel(
            taxonomy,
            UiStringTestData.Library());

        await filter.Tags.SearchAsync(
            "Nature",
            TestContext.Current.CancellationToken);
        filter.Tags.Select(Assert.Single(filter.Tags.Suggestions));

        Assert.Equal(existing.Id, Assert.Single(filter.Tags.SelectedTerms).Id);
    }

    private static LibraryFilterViewModel CreateFilter() =>
        new(new StubTaxonomySearchService(), UiStringTestData.Library());

    private static TaxonomyTermDto Term(TaxonomyKind kind, string name) =>
        new(Guid.NewGuid(), kind, name, name.ToUpperInvariant(), 0);

    private sealed class StubTaxonomySearchService(params TaxonomyTermDto[] terms)
        : ITaxonomySearchService
    {
        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(
            TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaxonomyTermDto>>(
                terms.Where(term => term.Kind == kind).ToArray());
    }
}
