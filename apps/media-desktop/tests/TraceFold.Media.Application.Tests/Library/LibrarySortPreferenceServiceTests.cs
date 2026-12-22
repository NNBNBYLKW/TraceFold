using TraceFold.Media.Application.Library;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibrarySortPreferenceServiceTests
{
    [Fact]
    public async Task Invalid_persisted_sort_falls_back_to_created_descending()
    {
        var store = new StubSortStore(
            new PersistedLibrarySortPreference("unknown", false));
        var service = new LibrarySortPreferenceService(store);

        LibrarySortPreference result = await service.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(LibrarySortPreference.Default, result);
    }

    [Fact]
    public async Task Album_track_persisted_sort_is_loaded_without_changing_old_values()
    {
        var store = new StubSortStore(
            new PersistedLibrarySortPreference("album_track", false));
        var service = new LibrarySortPreferenceService(store);

        LibrarySortPreference result = await service.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(LibrarySortField.AlbumTrack, result.Field);
        Assert.Equal(
            LibrarySortDirection.Ascending,
            result.Direction);
        Assert.Equal(LibrarySortField.CreatedAt, default(LibrarySortField));
        Assert.Equal(LibrarySortField.DisplayName, (LibrarySortField)1);
        Assert.Equal(LibrarySortField.ActualFilename, (LibrarySortField)2);
        Assert.Equal(LibrarySortField.MediaKind, (LibrarySortField)3);
        Assert.Equal(LibrarySortField.AlbumTrack, (LibrarySortField)4);
    }

    private sealed class StubSortStore(PersistedLibrarySortPreference persisted)
        : ILibrarySortPreferenceStore
    {
        public Task<PersistedLibrarySortPreference> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(persisted);

        public Task<string?> SaveAsync(
            LibrarySortPreference preference,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }
}
