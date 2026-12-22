using TraceFold.Media.Application.Library;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryQueryContractsTests
{
    [Fact]
    public void Media_filter_values_preserve_storage_compatibility()
    {
        Assert.Equal(
            [
                LibraryMediaFilter.All,
                LibraryMediaFilter.Image,
                LibraryMediaFilter.Video,
                LibraryMediaFilter.Comic,
                LibraryMediaFilter.Audio,
                LibraryMediaFilter.Software,
                LibraryMediaFilter.EBook
            ],
            Enum.GetValues<LibraryMediaFilter>());

        Assert.Equal(0, (int)LibraryMediaFilter.All);
        Assert.Equal(1, (int)LibraryMediaFilter.Image);
        Assert.Equal(2, (int)LibraryMediaFilter.Video);
        Assert.Equal(3, (int)LibraryMediaFilter.Comic);
        Assert.Equal(4, (int)LibraryMediaFilter.Audio);
        Assert.Equal(5, (int)LibraryMediaFilter.Software);
        Assert.Equal(6, (int)LibraryMediaFilter.EBook);
    }

    [Fact]
    public void Query_rejects_missing_authors_with_selected_authors()
    {
        Assert.Throws<ArgumentException>(() => LibraryQuery.Create(
            searchText: null,
            LibraryMediaFilter.All,
            [Guid.NewGuid()],
            seriesId: null,
            tagIds: [],
            missingAuthors: true,
            missingSeries: false,
            missingTags: false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending));
    }

    [Fact]
    public void Query_trims_search_and_deduplicates_ids_without_reordering()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();

        LibraryQuery query = LibraryQuery.Create(
            "  杭州  ",
            LibraryMediaFilter.Image,
            [first, second, first],
            seriesId: null,
            tagIds: [],
            missingAuthors: false,
            missingSeries: false,
            missingTags: false,
            LibraryDisplayNameFilter.Customized,
            LibrarySortField.DisplayName,
            LibrarySortDirection.Ascending);

        Assert.Equal("杭州", query.SearchText);
        Assert.Equal([first, second], query.AuthorIds);
        Assert.Equal(LibrarySearchScope.Names, query.SearchScope);
    }

    [Fact]
    public void Search_scope_rejects_undefined_values()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LibraryQuery.Create(
            "Lantern",
            LibraryMediaFilter.All,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending,
            searchScope: (LibrarySearchScope)99));
    }
}
