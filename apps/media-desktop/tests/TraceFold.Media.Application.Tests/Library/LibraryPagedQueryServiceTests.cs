using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryPagedQueryServiceTests
{
    [Fact]
    public async Task Missing_rows_are_skipped_while_filling_the_page_and_last_page_is_exact()
    {
        Guid[] ids = Enumerable.Range(0, 8)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        LibraryAssetDto[] rows =
        [
            Asset(ids[0], "same.png", "Same"),
            Asset(ids[1], "same.png", "Same"),
            Asset(ids[2], "three.png", "Three"),
            Asset(ids[3], "four.png", "Four"),
            Asset(ids[4], "five.png", "Five"),
            Asset(ids[5], "six.png", "Six"),
            Asset(ids[6], "seven.png", "Seven"),
            Asset(ids[7], "eight.png", "Eight")
        ];
        var states = new Dictionary<Guid, LibraryAssetAvailability>
        {
            [ids[0]] = LibraryAssetAvailability.ConfirmedMissing,
            [ids[1]] = LibraryAssetAvailability.ConfirmedMissing,
            [ids[2]] = LibraryAssetAvailability.Available,
            [ids[3]] = LibraryAssetAvailability.Available,
            [ids[4]] = LibraryAssetAvailability.Available,
            [ids[5]] = LibraryAssetAvailability.Available,
            [ids[6]] = LibraryAssetAvailability.Available,
            [ids[7]] = LibraryAssetAvailability.Available
        };
        var service = CreateService(rows, states);

        LibraryPageResult first = await service.SearchAsync(
            new LibraryPageRequest(LibraryQuery.Default, null, 3),
            TestContext.Current.CancellationToken);

        Assert.Equal(LibraryPageResultStatus.Success, first.Status);
        Assert.Equal(3, first.Items.Count);
        Assert.Equal([ids[2], ids[3], ids[4]],
            first.Items.Select(item => item.Id));
        Assert.True(first.HasMore);
        Assert.Equal(5, first.NextCursor!.Offset);

        LibraryPageResult last = await service.SearchAsync(
            new LibraryPageRequest(
                LibraryQuery.Default,
                first.NextCursor,
                3),
            TestContext.Current.CancellationToken);

        Assert.Equal([ids[5], ids[6], ids[7]],
            last.Items.Select(item => item.Id));
        Assert.False(last.HasMore);
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task Query_change_makes_old_cursor_stale_but_equivalent_id_order_is_reused()
    {
        Guid authorA = Guid.NewGuid();
        Guid authorB = Guid.NewGuid();
        LibraryQuery query = LibraryQuery.Create(
            null,
            LibraryMediaFilter.All,
            [authorA, authorB],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.DisplayName,
            LibrarySortDirection.Ascending);
        var service = CreateService(
            [
                Asset(Guid.NewGuid(), "a.png", "A"),
                Asset(Guid.NewGuid(), "b.png", "B")
            ],
            new Dictionary<Guid, LibraryAssetAvailability>());
        LibraryPageResult first = await service.SearchAsync(
            new LibraryPageRequest(query, null, 1),
            TestContext.Current.CancellationToken);

        LibraryPageResult reordered = await service.SearchAsync(
            new LibraryPageRequest(
                query with { AuthorIds = [authorB, authorA] },
                first.NextCursor,
                1),
            TestContext.Current.CancellationToken);
        Assert.Equal(LibraryPageResultStatus.Success, reordered.Status);

        LibraryPageResult changed = await service.SearchAsync(
            new LibraryPageRequest(
                query with { SearchText = "changed" },
                first.NextCursor,
                1),
            TestContext.Current.CancellationToken);
        Assert.Equal(LibraryPageResultStatus.StaleCursor, changed.Status);
        Assert.Equal("library.page_cursor_stale", changed.ErrorCode);

        LibraryPageResult changedScope = await service.SearchAsync(
            new LibraryPageRequest(
                query with
                {
                    SearchScope = LibrarySearchScope.NamesAndMusicTags
                },
                first.NextCursor,
                1),
            TestContext.Current.CancellationToken);
        Assert.Equal(
            LibraryPageResultStatus.StaleCursor,
            changedScope.Status);
        Assert.Equal("library.page_cursor_stale", changedScope.ErrorCode);
    }

    [Fact]
    public async Task Null_search_and_literal_null_text_do_not_share_a_cursor_identity()
    {
        var service = CreateService(
            [
                Asset(Guid.NewGuid(), "a.png", "A"),
                Asset(Guid.NewGuid(), "b.png", "B")
            ],
            new Dictionary<Guid, LibraryAssetAvailability>());
        LibraryPageResult first = await service.SearchAsync(
            new LibraryPageRequest(
                LibraryQuery.Create(
                    null,
                    LibraryMediaFilter.All,
                    [],
                    null,
                    [],
                    false,
                    false,
                    false,
                    LibraryDisplayNameFilter.All,
                    LibrarySortField.DisplayName,
                    LibrarySortDirection.Ascending),
                null,
                1),
            TestContext.Current.CancellationToken);
        Assert.Equal(service.ReadScopeId, first.NextCursor!.ReadScopeId);

        LibraryPageResult literal = await service.SearchAsync(
            new LibraryPageRequest(
                LibraryQuery.Create(
                    "<null>",
                    LibraryMediaFilter.All,
                    [],
                    null,
                    [],
                    false,
                    false,
                    false,
                    LibraryDisplayNameFilter.All,
                    LibrarySortField.DisplayName,
                    LibrarySortDirection.Ascending),
                first.NextCursor,
                1),
            TestContext.Current.CancellationToken);

        Assert.Equal(LibraryPageResultStatus.StaleCursor, literal.Status);
        Assert.Equal("library.page_cursor_stale", literal.ErrorCode);
    }

    [Fact]
    public async Task Cursor_from_another_read_scope_is_stale()
    {
        LibraryAssetDto[] rows =
        [
            Asset(Guid.NewGuid(), "a.png", "A"),
            Asset(Guid.NewGuid(), "b.png", "B")
        ];
        LibraryPagedQueryService firstService = CreateService(
            rows,
            new Dictionary<Guid, LibraryAssetAvailability>());
        LibraryPagedQueryService secondService = CreateService(
            rows,
            new Dictionary<Guid, LibraryAssetAvailability>());
        LibraryPageResult first = await firstService.SearchAsync(
            new LibraryPageRequest(LibraryQuery.Default, null, 1),
            TestContext.Current.CancellationToken);

        LibraryPageResult crossed = await secondService.SearchAsync(
            new LibraryPageRequest(
                LibraryQuery.Default,
                first.NextCursor,
                1),
            TestContext.Current.CancellationToken);

        Assert.NotEqual(firstService.ReadScopeId, secondService.ReadScopeId);
        Assert.Equal(LibraryPageResultStatus.StaleCursor, crossed.Status);
        Assert.Equal("library.page_cursor_stale", crossed.ErrorCode);
    }

    [Fact]
    public async Task Visible_lookahead_excludes_missing_tail_from_has_more()
    {
        Guid visible = Guid.NewGuid();
        Guid[] missing =
        [
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid()
        ];
        var states = missing.ToDictionary(
            id => id,
            _ => LibraryAssetAvailability.ConfirmedMissing);
        var service = CreateService(
            [
                Asset(visible, "visible.png", "Visible"),
                Asset(missing[0], "m1.png", "M1"),
                Asset(missing[1], "m2.png", "M2"),
                Asset(missing[2], "m3.png", "M3")
            ],
            states);

        LibraryPageResult page = await service.SearchAsync(
            new LibraryPageRequest(LibraryQuery.Default, null, 1),
            TestContext.Current.CancellationToken);

        Assert.Equal([visible], page.Items.Select(item => item.Id));
        Assert.False(page.HasMore);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task Raw_offset_and_visible_lookahead_skip_hidden_rows_without_short_pages()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Guid missing = Guid.NewGuid();
        LibraryAssetDto archived = Asset(
            Guid.NewGuid(),
            "archived.png",
            "Archived") with
        {
            LifecycleState =
                TraceFold.Media.Application.LibraryLifecycle
                    .LibraryLifecycleState.Archived,
            LifecycleVersion = 2
        };
        var service = CreateService(
            [
                Asset(first, "first.png", "First"),
                archived,
                Asset(missing, "missing.png", "Missing"),
                Asset(second, "second.png", "Second")
            ],
            new Dictionary<Guid, LibraryAssetAvailability>
            {
                [missing] = LibraryAssetAvailability.ConfirmedMissing
            });

        LibraryPageResult pageOne = await service.SearchAsync(
            new LibraryPageRequest(LibraryQuery.Default, null, 1),
            TestContext.Current.CancellationToken);
        LibraryPageResult pageTwo = await service.SearchAsync(
            new LibraryPageRequest(
                LibraryQuery.Default,
                pageOne.NextCursor,
                1),
            TestContext.Current.CancellationToken);

        Assert.Equal([first], pageOne.Items.Select(item => item.Id));
        Assert.True(pageOne.HasMore);
        Assert.Equal(3, pageOne.NextCursor!.Offset);
        Assert.Equal([second], pageTwo.Items.Select(item => item.Id));
        Assert.False(pageTwo.HasMore);
        Assert.Null(pageTwo.NextCursor);
    }

    [Fact]
    public async Task Missing_rows_before_a_visible_row_produce_a_visible_cursor()
    {
        Guid missing = Guid.NewGuid();
        Guid visible = Guid.NewGuid();
        var service = CreateService(
            [
                Asset(missing, "missing.png", "Missing"),
                Asset(visible, "visible.png", "Visible")
            ],
            new Dictionary<Guid, LibraryAssetAvailability>
            {
                [missing] = LibraryAssetAvailability.ConfirmedMissing
            });

        LibraryPageResult first = await service.SearchAsync(
            new LibraryPageRequest(LibraryQuery.Default, null, 1),
            TestContext.Current.CancellationToken);

        Assert.Equal([visible], first.Items.Select(item => item.Id));
        Assert.False(first.HasMore);
        Assert.Null(first.NextCursor);
    }

    [Fact]
    public async Task Visible_lookahead_crosses_raw_batches_without_advancing_by_visible_count()
    {
        Guid first = Guid.NewGuid();
        Guid last = Guid.NewGuid();
        LibraryAssetDto[] rows =
        [
            Asset(first, "first.png", "First"),
            .. Enumerable.Range(0, 70)
                .Select(index => Asset(
                    Guid.NewGuid(),
                    $"missing-{index:D2}.png",
                    $"Missing {index:D2}")),
            Asset(last, "last.png", "Last")
        ];
        var states = rows
            .Skip(1)
            .Take(70)
            .ToDictionary(
                row => row.Id,
                _ => LibraryAssetAvailability.ConfirmedMissing);
        var service = CreateService(rows, states);

        LibraryPageResult firstPage = await service.SearchAsync(
            new LibraryPageRequest(LibraryQuery.Default, null, 1),
            TestContext.Current.CancellationToken);
        LibraryPageResult secondPage = await service.SearchAsync(
            new LibraryPageRequest(
                LibraryQuery.Default,
                firstPage.NextCursor,
                1),
            TestContext.Current.CancellationToken);

        Assert.Equal([first], firstPage.Items.Select(item => item.Id));
        Assert.True(firstPage.HasMore);
        Assert.Equal(71, firstPage.NextCursor!.Offset);
        Assert.Equal([last], secondPage.Items.Select(item => item.Id));
        Assert.False(secondPage.HasMore);
        Assert.Null(secondPage.NextCursor);
    }

    [Fact]
    public async Task Raw_offset_contract_violation_is_rejected_stably()
    {
        LibraryAssetDto visible = Asset(
            Guid.NewGuid(),
            "visible.png",
            "Visible");
        var service = new LibraryPagedQueryService(
            new MismatchedOffsetStore(visible),
            new FixedSettingsStore(
                new LibraryFolders(
                    @"T:\fixture\inbox",
                    @"T:\fixture\library",
                    @"T:\fixture\work")),
            new FixedProbe(
                new Dictionary<Guid, LibraryAssetAvailability>()));

        InvalidOperationException error =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SearchAsync(
                    new LibraryPageRequest(
                        LibraryQuery.Default,
                        null,
                        1),
                    TestContext.Current.CancellationToken));

        Assert.Equal("library.page_offset_not_advanced", error.Message);
    }

    [Fact]
    public async Task Paged_query_rejects_invalid_favorite_observation()
    {
        LibraryAssetDto invalid = Asset(
            Guid.NewGuid(),
            "invalid.png",
            "Invalid") with
        {
            IsFavorite = false,
            FavoriteVersion = null
        };
        var service = CreateService(
            [invalid],
            new Dictionary<Guid, LibraryAssetAvailability>());

        InvalidOperationException error =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SearchAsync(
                    new LibraryPageRequest(
                        LibraryQuery.Default,
                        null,
                        1),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "library.favorite_query_binding_mismatch",
            error.Message);
    }

    [Fact]
    public async Task Full_and_paged_queries_share_the_favorite_binding_contract()
    {
        LibraryAssetDto invalid = Asset(
            Guid.NewGuid(),
            "invalid.png",
            "Invalid") with
        {
            IsFavorite = false,
            FavoriteVersion = null
        };
        var store = new OrderedStore([invalid]);
        var settings = new FixedSettingsStore(
            new LibraryFolders(
                @"T:\fixture\inbox",
                @"T:\fixture\library",
                @"T:\fixture\work"));
        var probe = new FixedProbe(
            new Dictionary<Guid, LibraryAssetAvailability>());
        var full = new LibraryQueryService(store, settings, probe);
        var paged = new LibraryPagedQueryService(store, settings, probe);

        InvalidOperationException fullError =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                full.SearchAsync(
                    LibraryQuery.Default,
                    TestContext.Current.CancellationToken));
        InvalidOperationException pagedError =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                paged.SearchAsync(
                    new LibraryPageRequest(
                        LibraryQuery.Default,
                        null,
                        1),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "library.favorite_query_binding_mismatch",
            fullError.Message);
        Assert.Equal(fullError.Message, pagedError.Message);
    }

    [Fact]
    public async Task Walker_rejects_the_same_asset_crossing_page_boundaries()
    {
        Guid id = Guid.NewGuid();
        LibraryAssetDto asset = Asset(id, "same.png", "Same");
        var walker = new LibraryPageWalker(new DuplicatePageService(asset));

        InvalidOperationException error =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                walker.WalkAsync(
                    LibraryQuery.Default,
                    1,
                    TestContext.Current.CancellationToken));

        Assert.Equal("library.page_duplicate_asset", error.Message);
    }

    private static LibraryPagedQueryService CreateService(
        IReadOnlyList<LibraryAssetDto> rows,
        IReadOnlyDictionary<Guid, LibraryAssetAvailability> states) =>
        new(
            new OrderedStore(rows),
            new FixedSettingsStore(
                new LibraryFolders(
                    @"T:\fixture\inbox",
                    @"T:\fixture\library",
                    @"T:\fixture\work")),
            new FixedProbe(states));

    private static LibraryAssetDto Asset(
        Guid id,
        string filename,
        string displayName) =>
        new(
            id,
            filename,
            displayName,
            MediaKind.Image,
            DateTimeOffset.Parse("2026-11-26T00:00:00Z"),
            RelativePath: filename);

    private sealed class OrderedStore(
        IReadOnlyList<LibraryAssetDto> rows)
        : ILibraryPagedQueryStore, ILibraryQueryStore
    {
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(rows);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryAssetDetailsDto?>(null);
        }

        public Task<LibraryQueryBatch> SearchBatchAsync(
            LibraryQuery query,
            int offset,
            int limit,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LibraryAssetDto[] items = rows
                .Skip(offset)
                .Take(limit)
                .ToArray();
            return Task.FromResult(new LibraryQueryBatch(
                items,
                offset + items.Length < rows.Count,
                offset + items.Length));
        }
    }

    private sealed class FixedSettingsStore(LibraryFolders folders)
        : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryFolders?>(folders);

        public Task SaveAsync(
            LibraryFolders value,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FixedProbe(
        IReadOnlyDictionary<Guid, LibraryAssetAvailability> states)
        : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<string> relativePaths,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                relativePaths.Select(_ =>
                    LibraryAssetAvailability.Available).ToArray());

        public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
            ProbeStorageRootAsync(
                string rootDirectory,
                LibraryStorageRoot root,
                IReadOnlyList<LibraryAvailabilityEntry> entries,
                CancellationToken cancellationToken) =>
                ValueTask.FromResult<
                    IReadOnlyList<LibraryAssetAvailability>>(
                    entries.Select(entry =>
                        entry.AssetId is Guid id
                        && states.TryGetValue(id, out var state)
                            ? state
                            : LibraryAssetAvailability.Available)
                        .ToArray());
    }

    private sealed class MismatchedOffsetStore(LibraryAssetDto asset)
        : ILibraryPagedQueryStore
    {
        public Task<LibraryQueryBatch> SearchBatchAsync(
            LibraryQuery query,
            int offset,
            int limit,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new LibraryQueryBatch(
                [asset],
                false,
                offset + 2));
        }
    }

    private sealed class DuplicatePageService(LibraryAssetDto asset)
        : ILibraryPagedQueryService
    {
        private int _calls;

        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int call = _calls++;
            return Task.FromResult(new LibraryPageResult(
                LibraryPageResultStatus.Success,
                [asset],
                call == 0,
                call == 0
                    ? new LibraryPageCursor(1, "same", ReadScopeId)
                    : null,
                null));
        }
    }
}
