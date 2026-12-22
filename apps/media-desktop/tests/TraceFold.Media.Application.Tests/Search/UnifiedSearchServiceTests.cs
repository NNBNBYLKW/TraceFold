using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Application.Tests.Search;

/// <summary>Pure supplied Host query services; no DB, filesystem, availability probe or source access is executed.</summary>
public sealed class UnifiedSearchServiceTests
{
    [Fact]
    public async Task Actual_unified_query_construction_and_library_service_keep_removed_and_archived_out_of_search()
    {
        LibraryAssetDto active = Card("Active") with { LifecycleState = LibraryLifecycleState.Active, LifecycleVersion = 1 };
        var raw = new RawLifecycleLibraryStore([active,
            Card("Archived") with { LifecycleState = LibraryLifecycleState.Archived, LifecycleVersion = 2 },
            Card("Removed") with { LifecycleState = LibraryLifecycleState.Removed, LifecycleVersion = 3 }]);
        var library = new LibraryQueryService(raw, new LifecycleSearchSettings(), new LifecycleSearchProbe());
        var other = new Queries();
        var service = new UnifiedSearchService(library, other, other);
        UnifiedSearchResult result = await service.SubmitAsync("query", TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleState.Active, Assert.IsType<LibraryQuery>(raw.Query).LifecycleState);
        Assert.Equal(active.Id, Assert.Single(result.Group(UnifiedSearchGroupKind.Library).Items).Id);
    }

    [Fact]
    public async Task Compatibility_submission_keeps_names_scope_and_explicit_request_can_match_music_tags()
    {
        LibraryAssetDto audio =
            Card("tag-only", kind: MediaKind.Audio);
        var raw = new ScopeAwareLibraryStore(audio);
        var library = new LibraryQueryService(
            raw,
            new LifecycleSearchSettings(),
            new LifecycleSearchProbe());
        var other = new Queries();
        var service = new UnifiedSearchService(library, other, other);

        UnifiedSearchResult names = await service.SubmitAsync(
            "artist",
            TestContext.Current.CancellationToken);
        UnifiedSearchResult tags = await service.SubmitScopedAsync(
            new UnifiedSearchRequest(
                "artist",
                LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibrarySearchScope.Names,
            names.LibrarySearchScope);
        Assert.Empty(names.Group(UnifiedSearchGroupKind.Library).Items);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            tags.LibrarySearchScope);
        Assert.Equal(
            audio.Id,
            Assert.Single(
                tags.Group(UnifiedSearchGroupKind.Library).Items).Id);
        Assert.Equal(
            [LibrarySearchScope.Names,
                LibrarySearchScope.NamesAndMusicTags],
            raw.Queries.Select(query => query.SearchScope));
    }

    [Fact]
    public async Task Invalid_explicit_library_scope_is_rejected_before_any_query()
    {
        var fixture = new Queries();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => fixture.Service().SubmitScopedAsync(
                new UnifiedSearchRequest(
                    "query",
                    (LibrarySearchScope)99),
                TestContext.Current.CancellationToken));

        Assert.Equal(0, fixture.Calls);
        Assert.Null(fixture.LibraryQuery);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n\u3000")]
    public async Task Empty_submission_queries_nothing_and_is_not_a_successful_global_zero(string? text)
    {
        var fixture = new Queries();
        UnifiedSearchResult result = await fixture.Service().SubmitAsync(text, TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchStatus.EmptyQuery, result.Status);
        Assert.Equal(0, fixture.Calls);
        Assert.Equal(Enum.GetValues<UnifiedSearchGroupKind>(), result.Groups.Select(group => group.Kind));
        Assert.All(result.Groups, group =>
        {
            Assert.Equal(UnifiedSearchGroupStatus.NotRequested, group.Status);
            Assert.Null(group.HasMore); Assert.Empty(group.Items);
        });
    }

    [Theory]
    [InlineData("\u3000Double  Space\t", "Double  Space")]
    [InlineData("  全角\u3000标题  ", "全角\u3000标题")]
    [InlineData("  e\u0301\t书  ", "e\u0301\t书")]
    [InlineData("\u3000音\ud83c\udfb5\u3000", "音\ud83c\udfb5")]
    public async Task Boundary_trim_preserves_literal_internal_text_for_all_query_contracts(string text, string expected)
    {
        var fixture = new Queries();
        UnifiedSearchResult result = await fixture.Service().SubmitAsync(text, TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.QueryText);
        Assert.Equal(UnifiedSearchStatus.Completed, result.Status);
        Assert.Equal(expected, fixture.LibraryQuery!.SearchText);
        Assert.Equal(LibraryMediaFilter.All, fixture.LibraryQuery.Media);
        Assert.Equal(LibrarySortField.DisplayName, fixture.LibraryQuery.SortField);
        Assert.Equal(expected, fixture.InboxQuery!.Search);
        Assert.Null(fixture.InboxQuery.State);
        Assert.Equal(new[] { TaxonomyKind.Author, TaxonomyKind.Series, TaxonomyKind.Tag }, fixture.TaxonomyQueries.Select(query => query.Kind));
        Assert.All(fixture.TaxonomyQueries, query => Assert.Equal(expected, query.Text));
    }

    [Fact]
    public async Task Invalid_or_oversized_text_is_rejected_before_any_host_query()
    {
        var fixture = new Queries();
        UnifiedSearchResult tooLong = await fixture.Service().SubmitAsync(new string('x', 257), TestContext.Current.CancellationToken);
        UnifiedSearchResult control = await fixture.Service().SubmitAsync("x\0y", TestContext.Current.CancellationToken);
        UnifiedSearchResult unicode = await fixture.Service().SubmitAsync("\ud800", TestContext.Current.CancellationToken);
        UnifiedSearchResult lowSurrogate = await fixture.Service().SubmitAsync("x\udc00", TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchErrorCode.TextTooLong, tooLong.ErrorCode);
        Assert.Equal(UnifiedSearchErrorCode.InvalidText, control.ErrorCode);
        Assert.Equal(UnifiedSearchErrorCode.InvalidText, unicode.ErrorCode);
        Assert.Equal(UnifiedSearchErrorCode.InvalidText, lowSurrogate.ErrorCode);
        Assert.Equal(UnifiedSearchStatus.InvalidQuery, tooLong.Status);
        Assert.Equal(0, fixture.Calls);
    }

    [Fact]
    public async Task Library_excludes_only_confirmed_missing_and_keeps_returned_versions_kinds_and_availability()
    {
        var fixture = new Queries();
        fixture.LibraryRows = Enum.GetValues<LibraryAssetAvailability>().Select((state, index) =>
            Card(index.ToString(), state, index, MediaKind.Audio)).ToArray();
        Guid inboxId = Guid.NewGuid(), authorId = Guid.NewGuid();
        fixture.InboxRows = [new(inboxId, "pending.flac", "Pending", MediaKind.Audio,
            InboxItemState.RecoveryBlocked, "requires review", false, MetadataVersion: 17)];
        fixture.Terms[TaxonomyKind.Author] = [new(authorId, TaxonomyKind.Author, "Author", "AUTHOR", 3)];

        UnifiedSearchResult result = await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken);

        UnifiedSearchGroupResult library = result.Group(UnifiedSearchGroupKind.Library);
        Assert.DoesNotContain(library.Items, item => item.Availability == LibraryAssetAvailability.ConfirmedMissing);
        Assert.Contains(library.Items, item => item.Availability == LibraryAssetAvailability.AccessDenied);
        Assert.Contains(library.Items, item => item.Availability == LibraryAssetAvailability.InvalidPath);
        Assert.Contains(library.Items, item => item.Availability == LibraryAssetAvailability.Unknown);
        Assert.All(library.Items, item =>
        {
            LibraryAssetDto original = Assert.Single(fixture.LibraryRows, row => row.Id == item.Id);
            Assert.Equal(original.MetadataVersion, item.MetadataVersion);
            Assert.Equal(original.MediaKind, item.MediaKind);
            Assert.Equal(original.Availability, item.Availability);
        });
        UnifiedSearchItem inbox = Assert.Single(result.Group(UnifiedSearchGroupKind.Inbox).Items);
        Assert.Equal(inboxId, inbox.Id); Assert.Equal(17, inbox.MetadataVersion);
        Assert.Equal(InboxItemState.RecoveryBlocked, inbox.InboxState);
        UnifiedSearchItem author = Assert.Single(result.Group(UnifiedSearchGroupKind.Authors).Items);
        Assert.Equal(authorId, author.Id); Assert.Equal(TaxonomyKind.Author, author.TaxonomyKind);
        Assert.Null(author.MetadataVersion); // Actual ITaxonomySearchService supplies no mutation token.
        Assert.Equal(3, author.ReferenceCount);
    }

    [Fact]
    public async Task Ebook_kind_is_preserved_in_library_and_inbox_results()
    {
        var fixture = new Queries();
        LibraryAssetDto libraryBook =
            Card("library-book", kind: MediaKind.EBook) with
            {
                ActualFilename = "library-book.epub",
                RelativePath = "library-book.epub"
            };
        Guid inboxId = Guid.NewGuid();
        fixture.LibraryRows = [libraryBook];
        fixture.InboxRows =
        [
            new(
                inboxId,
                "inbox-book.pdf",
                "Inbox book",
                MediaKind.EBook,
                InboxItemState.ReadyToTag,
                "ready",
                true)
        ];

        UnifiedSearchResult result = await fixture.Service().SubmitAsync(
            "book",
            TestContext.Current.CancellationToken);

        UnifiedSearchItem libraryItem = Assert.Single(
            result.Group(UnifiedSearchGroupKind.Library).Items);
        UnifiedSearchItem inboxItem = Assert.Single(
            result.Group(UnifiedSearchGroupKind.Inbox).Items);
        Assert.Equal(MediaKind.EBook, libraryItem.MediaKind);
        Assert.Equal(MediaKind.EBook, inboxItem.MediaKind);
        Assert.Equal(libraryBook.Id, libraryItem.Id);
        Assert.Equal(inboxId, inboxItem.Id);
    }

    [Fact]
    public async Task Groups_are_independently_limited_and_has_more_counts_only_listable_library_hits()
    {
        var fixture = new Queries();
        fixture.LibraryRows = [Card("z"), Card("c"), Card("a"), Card("b"), Card("0-missing", LibraryAssetAvailability.ConfirmedMissing)];
        fixture.InboxRows = Enumerable.Range(0, 3).Select(index => new InboxCardDto(Guid.NewGuid(), index + ".png",
            index.ToString(), MediaKind.Image, InboxItemState.ReadyToTag, "ready", true)).ToArray();
        fixture.Terms[TaxonomyKind.Tag] = Enumerable.Range(0, 3)
            .Select(index => new TaxonomyTermDto(Guid.NewGuid(), TaxonomyKind.Tag, index.ToString(), index.ToString(), 0)).ToArray();

        UnifiedSearchResult result = await fixture.Service(2).SubmitAsync("query", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "a", "b" }, result.Group(UnifiedSearchGroupKind.Library).Items.Select(item => item.DisplayName));
        Assert.True(result.Group(UnifiedSearchGroupKind.Library).HasMore);
        Assert.True(result.Group(UnifiedSearchGroupKind.Inbox).HasMore);
        Assert.True(result.Group(UnifiedSearchGroupKind.Tags).HasMore);
        Assert.False(result.Group(UnifiedSearchGroupKind.Authors).HasMore);
        Assert.All(result.Groups, group => Assert.True(group.Items.Count <= 2));
        fixture.LibraryRows = [Card("only"), Card("missing", LibraryAssetAvailability.ConfirmedMissing)];
        Assert.False((await fixture.Service(2).SubmitAsync("query", TestContext.Current.CancellationToken))
            .Group(UnifiedSearchGroupKind.Library).HasMore);
    }

    [Fact]
    public async Task Tied_names_use_stable_ids_rather_than_provider_enumeration_order()
    {
        LibraryAssetDto a = Card("Same") with { Id = Guid.Parse("00000000-0000-0000-0000-000000000001") };
        LibraryAssetDto b = Card("Same") with { Id = Guid.Parse("00000000-0000-0000-0000-000000000002") };
        var fixture = new Queries { LibraryRows = [b, a] };
        Guid[] first = (await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken))
            .Group(UnifiedSearchGroupKind.Library).Items.Select(item => item.Id).ToArray();
        fixture.LibraryRows = [a, b];
        Guid[] second = (await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken))
            .Group(UnifiedSearchGroupKind.Library).Items.Select(item => item.Id).ToArray();
        Assert.Equal(new[] { a.Id, b.Id }, first); Assert.Equal(first, second);
    }

    [Fact]
    public async Task One_failed_group_is_explicit_partial_failure_while_other_groups_remain_usable()
    {
        var fixture = new Queries { InboxFailure = new IOException("fixture.unavailable") };
        fixture.LibraryRows = [Card("known")];
        UnifiedSearchResult result = await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchStatus.PartiallyFailed, result.Status);
        UnifiedSearchGroupResult failed = result.Group(UnifiedSearchGroupKind.Inbox);
        Assert.Equal(UnifiedSearchGroupStatus.Failed, failed.Status);
        Assert.Equal(UnifiedSearchErrorCode.InboxFailed, failed.ErrorCode);
        Assert.Null(failed.HasMore); Assert.Empty(failed.Items);
        Assert.Single(result.Group(UnifiedSearchGroupKind.Library).Items);
        Assert.Equal(UnifiedSearchGroupStatus.Succeeded, result.Group(UnifiedSearchGroupKind.Tags).Status);
        Assert.Equal(5, fixture.Calls);
    }

    [Fact]
    public async Task All_failed_groups_are_not_reported_as_a_completed_empty_search()
    {
        var fixture = new Queries { LibraryFailure = new IOException(), InboxFailure = new IOException(), TaxonomyFailure = new IOException() };
        UnifiedSearchResult result = await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchStatus.Failed, result.Status);
        Assert.All(result.Groups, group =>
        { Assert.Equal(UnifiedSearchGroupStatus.Failed, group.Status); Assert.Null(group.HasMore); Assert.NotNull(group.ErrorCode); });
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated_and_does_not_continue_as_partial_or_empty_success()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = new Queries { OnLibrary = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service().SubmitAsync("query", cancellation.Token));
        Assert.Equal(1, fixture.Calls);
        Assert.Null(fixture.InboxQuery); Assert.Empty(fixture.TaxonomyQueries);
    }

    [Fact]
    public async Task Dependency_cancellation_without_caller_cancel_is_a_failed_group_not_a_user_cancel()
    {
        var fixture = new Queries { InboxFailure = new OperationCanceledException("fixture.dependency_timeout") };
        UnifiedSearchResult result = await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchStatus.PartiallyFailed, result.Status);
        Assert.Equal(UnifiedSearchGroupStatus.Failed, result.Group(UnifiedSearchGroupKind.Inbox).Status);
        Assert.Equal(UnifiedSearchGroupStatus.Succeeded, result.Group(UnifiedSearchGroupKind.Tags).Status);
    }

    [Fact]
    public async Task Invalid_duplicate_identity_is_a_group_failure_not_an_ambiguous_navigation_list()
    {
        LibraryAssetDto row = Card("one");
        var fixture = new Queries { LibraryRows = [row, row with { DisplayName = "other" }] };
        UnifiedSearchResult result = await fixture.Service().SubmitAsync("query", TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchGroupStatus.Failed, result.Group(UnifiedSearchGroupKind.Library).Status);
        Assert.Null(result.Group(UnifiedSearchGroupKind.Library).HasMore);
    }

    private static LibraryAssetDto Card(string name, LibraryAssetAvailability state = LibraryAssetAvailability.Available,
        long version = 8, MediaKind kind = MediaKind.Comic) => new(Guid.NewGuid(), name + ".cbz", name, kind,
        DateTimeOffset.UnixEpoch, version, RelativePath: name + ".cbz", Availability: state);

    private sealed class RawLifecycleLibraryStore(IReadOnlyList<LibraryAssetDto> rows) : ILibraryQueryStore
    {
        public LibraryQuery? Query;
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(LibraryQuery query, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Query = query; return Task.FromResult(rows); }
        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class ScopeAwareLibraryStore(LibraryAssetDto audio) :
        ILibraryQueryStore
    {
        public List<LibraryQuery> Queries { get; } = [];

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Queries.Add(query);
            IReadOnlyList<LibraryAssetDto> rows =
                query.SearchScope == LibrarySearchScope.Names
                    ? []
                    : [audio];
            return Task.FromResult(rows);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid id,
            CancellationToken token) =>
            throw new NotSupportedException();
    }
    private sealed class LifecycleSearchSettings : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(CancellationToken token) => Task.FromResult<LibraryFolders?>(
            new(@"T:\not-created-inbox", @"T:\not-created-library", @"T:\not-created-work"));
        public Task SaveAsync(LibraryFolders folders, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class LifecycleSearchProbe : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(string root, IReadOnlyList<string> paths, CancellationToken token) =>
            ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(paths.Select(_ => LibraryAssetAvailability.Available).ToArray());
    }

    private sealed class Queries : ILibraryQueryService, IInboxQueryService, ITaxonomySearchService
    {
        public IReadOnlyList<LibraryAssetDto> LibraryRows { get; set; } = [];
        public IReadOnlyList<InboxCardDto> InboxRows { get; set; } = [];
        public Dictionary<TaxonomyKind, IReadOnlyList<TaxonomyTermDto>> Terms { get; } = [];
        public Exception? LibraryFailure { get; init; }
        public Exception? InboxFailure { get; init; }
        public Exception? TaxonomyFailure { get; init; }
        public Action? OnLibrary { get; init; }
        public int Calls { get; private set; }
        public LibraryQuery? LibraryQuery { get; private set; }
        public InboxQuery? InboxQuery { get; private set; }
        public List<(TaxonomyKind Kind, string? Text)> TaxonomyQueries { get; } = [];
        public UnifiedSearchService Service(int limit = 20) => new(this, this, this, new(limit));
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(LibraryQuery query, CancellationToken cancellationToken)
        {
            Calls++; LibraryQuery = query; OnLibrary?.Invoke();
            return LibraryFailure is null ? Task.FromResult(LibraryRows) : Task.FromException<IReadOnlyList<LibraryAssetDto>>(LibraryFailure);
        }
        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(InboxQuery query, CancellationToken cancellationToken)
        {
            Calls++; InboxQuery = query;
            return InboxFailure is null ? Task.FromResult(InboxRows) : Task.FromException<IReadOnlyList<InboxCardDto>>(InboxFailure);
        }
        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(TaxonomyKind kind, string? query, CancellationToken cancellationToken)
        {
            Calls++; TaxonomyQueries.Add((kind, query));
            return TaxonomyFailure is null ? Task.FromResult(Terms.GetValueOrDefault(kind) ?? Array.Empty<TaxonomyTermDto>())
                : Task.FromException<IReadOnlyList<TaxonomyTermDto>>(TaxonomyFailure);
        }
        Task<LibraryAssetDetailsDto?> ILibraryQueryService.GetDetailsAsync(Guid assetId, CancellationToken cancellationToken) => throw new NotSupportedException();
        Task<InboxDetailsDto?> IInboxQueryService.GetDetailsAsync(Guid inboxItemId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ClearMissingAsync(Guid inboxItemId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
