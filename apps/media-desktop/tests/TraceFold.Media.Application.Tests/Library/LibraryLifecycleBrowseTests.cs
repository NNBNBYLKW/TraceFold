using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

/// <summary>Metadata/Task substitutes only; no file, database, availability or Host I/O.</summary>
public sealed class LibraryLifecycleBrowseTests
{
    [Fact]
    public void Old_create_and_default_remain_active_and_explicit_state_is_preserved()
    {
        LibraryQuery old = LibraryQuery.Create(null, LibraryMediaFilter.All, [], null, [], false, false, false,
            LibraryDisplayNameFilter.All, LibrarySortField.CreatedAt, LibrarySortDirection.Descending);
        Assert.Equal(LibraryLifecycleState.Active, LibraryQuery.Default.LifecycleState);
        Assert.Equal(LibraryLifecycleState.Active, old.LifecycleState);
        Assert.Equal(LibraryLifecycleState.Archived, Query(LibraryLifecycleState.Archived).LifecycleState);
        Assert.Equal(LibraryLifecycleState.Removed, Query(LibraryLifecycleState.Removed).LifecycleState);
    }

    [Fact]
    public async Task Unified_search_sends_an_active_query_to_the_library_service()
    {
        var queries = new SearchQueries();
        var service = new UnifiedSearchService(queries, queries, queries);

        UnifiedSearchResult result = await service.SubmitAsync("book", TestContext.Current.CancellationToken);

        LibraryQuery query = Assert.IsType<LibraryQuery>(queries.LibraryQuery);
        Assert.Equal(LibraryLifecycleState.Active, query.LifecycleState);
        Assert.Equal("book", query.SearchText);
        Assert.Equal(1, queries.LibraryCalls);
        Assert.Equal(UnifiedSearchGroupStatus.Succeeded,
            result.Group(UnifiedSearchGroupKind.Library).Status);
    }

    [Theory]
    [InlineData(LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Removed)]
    public async Task Nonactive_search_preserves_state_and_version_without_settings_or_availability_probe(LibraryLifecycleState state)
    {
        LibraryAssetDto card = Card(state);
        var store = new Store { Cards = [card] };
        var settings = new Settings { FailOnRead = true };
        var probe = new Probe { FailOnRead = true };
        var service = new LibraryQueryService(store, settings, probe);
        LibraryAssetDto result = Assert.Single(await service.SearchAsync(Query(state), TestContext.Current.CancellationToken));
        Assert.Equal(state, result.LifecycleState);
        Assert.Equal(card.LifecycleVersion, result.LifecycleVersion);
        Assert.Null(result.Availability);
        Assert.Equal(0, settings.Reads);
        Assert.Equal(0, probe.Reads);
        Assert.Equal(state, store.LastQuery!.LifecycleState);
        Assert.Equal(1, store.SearchCalls);
    }

    [Fact]
    public async Task Nonactive_search_rejects_wrong_state_and_unknown_version_without_availability_observation()
    {
        var store = new Store { Cards = [Card(LibraryLifecycleState.Removed)] };
        var settings = new Settings { FailOnRead = true };
        var probe = new Probe { FailOnRead = true };
        var service = new LibraryQueryService(store, settings, probe);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SearchAsync(Query(LibraryLifecycleState.Archived), TestContext.Current.CancellationToken));
        store.Cards = [Card(LibraryLifecycleState.Archived) with { LifecycleVersion = null }];
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SearchAsync(Query(LibraryLifecycleState.Archived), TestContext.Current.CancellationToken));

        Assert.Equal(2, store.SearchCalls);
        Assert.Equal(0, settings.Reads);
        Assert.Equal(0, probe.Reads);
    }

    [Fact]
    public async Task Active_search_does_not_leak_known_archived_or_removed_rows_from_a_bad_projection()
    {
        LibraryAssetDto active = Card(LibraryLifecycleState.Active);
        var store = new Store { Cards = [active, Card(LibraryLifecycleState.Archived), Card(LibraryLifecycleState.Removed)] };
        var probe = new Probe();
        var service = new LibraryQueryService(store, new Settings(), probe);
        Assert.Equal(active.Id, Assert.Single(await service.SearchAsync(LibraryQuery.Default, TestContext.Current.CancellationToken)).Id);
        Assert.Equal(1, probe.ObservedPaths);
    }

    [Fact]
    public async Task Old_details_remain_available_for_active_records_after_availability_annotation()
    {
        LibraryAssetDto card = Card(LibraryLifecycleState.Active);
        var details = new LibraryAssetDetailsDto(card, Metadata(card.Id), 10, new string('A', 64));
        var store = new Store { LegacyDetails = details };
        var settings = new Settings();
        var probe = new Probe();
        var service = new LibraryQueryService(store, settings, probe);

        LibraryAssetDetailsDto result = Assert.IsType<LibraryAssetDetailsDto>(
            await service.GetDetailsAsync(card.Id, TestContext.Current.CancellationToken));

        Assert.Equal(1, store.LegacyDetailCalls);
        Assert.Equal(1, settings.Reads);
        Assert.Equal(1, probe.Reads);
        Assert.Equal(card.RelativePath, result.Card.RelativePath);
        Assert.Equal(LibraryAssetAvailability.Available, result.Card.Availability);
        Assert.Same(details.Metadata, result.Metadata);
    }

    [Theory]
    [InlineData(LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Removed)]
    public async Task Old_details_never_promote_nonactive_records_to_previewable_details(LibraryLifecycleState state)
    {
        LibraryAssetDto card = Card(state);
        var store = new Store { LegacyDetails = new(card, Metadata(card.Id), 10, new string('A', 64)) };
        var settings = new Settings { FailOnRead = true };
        var probe = new Probe { FailOnRead = true };
        var service = new LibraryQueryService(store, settings, probe);
        Assert.Null(await service.GetDetailsAsync(card.Id, TestContext.Current.CancellationToken));
        Assert.Equal(0, settings.Reads);
        Assert.Equal(0, probe.Reads);
    }

    [Theory]
    [InlineData(LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Removed)]
    public async Task Explicit_metadata_details_bind_state_and_version_and_return_no_path_or_source_lease(LibraryLifecycleState state)
    {
        Guid id = Guid.NewGuid();
        var request = new LibraryMetadataOnlyDetailsRequest(id, state, 3);
        var dto = new LibraryMetadataOnlyDetailsDto(id, "book.cbz", "Book", MediaKind.Comic,
            DateTimeOffset.UnixEpoch, 4, state, 3, Metadata(id), 10, new string('A', 64));
        var store = new Store { MetadataDetails = dto };
        var settings = new Settings { FailOnRead = true };
        var probe = new Probe { FailOnRead = true };
        var service = new LibraryQueryService(store, settings, probe);
        Assert.Same(dto, await service.GetMetadataOnlyDetailsAsync(request, TestContext.Current.CancellationToken));
        Assert.Same(request, store.LastMetadataRequest);
        Assert.Equal(0, settings.Reads);
        Assert.Equal(0, probe.Reads);
        Assert.Equal(1, store.MetadataDetailCalls);
        Assert.DoesNotContain(typeof(LibraryMetadataOnlyDetailsDto).GetProperties(), property =>
            property.Name.Contains("Path", StringComparison.Ordinal)
            || property.Name.Contains("Lease", StringComparison.Ordinal)
            || property.Name.Contains("Preview", StringComparison.Ordinal)
            || property.Name.Contains("Access", StringComparison.Ordinal)
            || property.Name.Contains("Autoplay", StringComparison.Ordinal)
            || property.Name.Contains("Source", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(AssetIdMismatch)]
    [InlineData(LifecycleStateMismatch)]
    [InlineData(LifecycleVersionMismatch)]
    public async Task Metadata_details_reject_every_response_identity_mismatch(int mismatch)
    {
        Guid id = Guid.NewGuid();
        var request = new LibraryMetadataOnlyDetailsRequest(id, LibraryLifecycleState.Archived, 3);
        var store = new Store
        {
            MetadataDetails = new(
                mismatch == AssetIdMismatch ? Guid.NewGuid() : id,
                "book.cbz",
                "Book",
                MediaKind.Comic,
                DateTimeOffset.UnixEpoch,
                4,
                mismatch == LifecycleStateMismatch
                    ? LibraryLifecycleState.Removed
                    : LibraryLifecycleState.Archived,
                mismatch == LifecycleVersionMismatch ? 4 : 3,
                Metadata(id),
                10,
                new string('A', 64))
        };
        var service = new LibraryQueryService(store, new Settings { FailOnRead = true }, new Probe { FailOnRead = true });

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetMetadataOnlyDetailsAsync(
            request, TestContext.Current.CancellationToken));
        Assert.Equal(1, store.MetadataDetailCalls);
    }

    [Theory]
    [InlineData(true, LibraryLifecycleState.Archived, 1L)]
    [InlineData(false, LibraryLifecycleState.Active, 1L)]
    [InlineData(false, LibraryLifecycleState.Archived, 0L)]
    [InlineData(false, LibraryLifecycleState.Removed, -1L)]
    public async Task Invalid_metadata_only_selector_does_not_call_the_store(
        bool emptyAssetId, LibraryLifecycleState state, long lifecycleVersion)
    {
        var store = new Store();
        var service = new LibraryQueryService(store, new Settings(), new Probe());

        await Assert.ThrowsAsync<ArgumentException>(() => service.GetMetadataOnlyDetailsAsync(
            new(emptyAssetId ? Guid.Empty : Guid.NewGuid(), state, lifecycleVersion),
            TestContext.Current.CancellationToken));
        Assert.Null(store.LastMetadataRequest);
        Assert.Equal(0, store.MetadataDetailCalls);
    }

    private static LibraryQuery Query(LibraryLifecycleState state) => LibraryQuery.Create(null, LibraryMediaFilter.All, [], null, [],
        false, false, false, LibraryDisplayNameFilter.All, LibrarySortField.CreatedAt, LibrarySortDirection.Descending, state);
    private static LibraryAssetDto Card(LibraryLifecycleState state) => new(Guid.NewGuid(), "book.cbz", "Book", MediaKind.Comic,
        DateTimeOffset.UnixEpoch, 4, RelativePath: "books/book.cbz", Availability: LibraryAssetAvailability.Available,
        LifecycleVersion: 3, LifecycleState: state);
    private static MetadataDocument Metadata(Guid id) => new(new MetadataOwner(MetadataOwnerKind.MediaAsset, id), null, [], null, [], 4);

    private sealed class Store : ILibraryQueryStore
    {
        public IReadOnlyList<LibraryAssetDto> Cards = [];
        public LibraryAssetDetailsDto? LegacyDetails;
        public LibraryMetadataOnlyDetailsDto? MetadataDetails;
        public LibraryQuery? LastQuery;
        public LibraryMetadataOnlyDetailsRequest? LastMetadataRequest;
        public int SearchCalls;
        public int LegacyDetailCalls;
        public int MetadataDetailCalls;
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(LibraryQuery query, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            SearchCalls++;
            LastQuery = query;
            return Task.FromResult(Cards);
        }
        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            LegacyDetailCalls++;
            return Task.FromResult(LegacyDetails);
        }
        public Task<LibraryMetadataOnlyDetailsDto?> GetMetadataOnlyDetailsAsync(LibraryMetadataOnlyDetailsRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            MetadataDetailCalls++;
            LastMetadataRequest = request;
            return Task.FromResult(MetadataDetails);
        }
    }

    private sealed class Settings : IDirectorySettingsStore
    {
        public bool FailOnRead;
        public int Reads;
        public Task<LibraryFolders?> LoadAsync(CancellationToken token)
        {
            Reads++; if (FailOnRead) throw new InvalidOperationException("Metadata-only browsing must not load settings.");
            return Task.FromResult<LibraryFolders?>(new(@"T:\not-created-inbox", @"T:\not-created-library", @"T:\not-created-work"));
        }
        public Task SaveAsync(LibraryFolders folders, CancellationToken token) => throw new InvalidOperationException("No settings write.");
    }
    private sealed class Probe : ILibraryAvailabilityProbe
    {
        public bool FailOnRead;
        public int Reads, ObservedPaths;
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(string root, IReadOnlyList<string> paths, CancellationToken token)
        {
            Reads++; ObservedPaths += paths.Count;
            if (FailOnRead) throw new InvalidOperationException("Metadata-only browsing must not probe content.");
            return ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(paths.Select(_ => LibraryAssetAvailability.Available).ToArray());
        }
    }

    private sealed class SearchQueries : ILibraryQueryService, IInboxQueryService, ITaxonomySearchService
    {
        public int LibraryCalls;
        public LibraryQuery? LibraryQuery;

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LibraryCalls++;
            LibraryQuery = query;
            return Task.FromResult<IReadOnlyList<LibraryAssetDto>>(Array.Empty<LibraryAssetDto>());
        }

        Task<LibraryAssetDetailsDto?> ILibraryQueryService.GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<IReadOnlyList<InboxCardDto>> IInboxQueryService.SearchAsync(
            InboxQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<InboxCardDto>>(Array.Empty<InboxCardDto>());
        }

        Task<InboxDetailsDto?> IInboxQueryService.GetDetailsAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        Task IInboxQueryService.ClearMissingAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<IReadOnlyList<TaxonomyTermDto>> ITaxonomySearchService.SearchAsync(
            TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<TaxonomyTermDto>>(Array.Empty<TaxonomyTermDto>());
        }
    }

    private const int AssetIdMismatch = 0;
    private const int LifecycleStateMismatch = 1;
    private const int LifecycleVersionMismatch = 2;
}
