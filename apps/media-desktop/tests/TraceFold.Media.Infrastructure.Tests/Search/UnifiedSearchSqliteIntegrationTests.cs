using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Search;

public sealed class UnifiedSearchSqliteIntegrationTests
{
    [Fact]
    public async Task Current_host_search_returns_five_stable_sqlite_groups()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid libraryId = await database.SeedFormalAssetAsync(
            "needle-book.cbz",
            "Needle Book",
            metadataVersion: 7,
            mediaKind: MediaKind.Comic);
        Guid inboxId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 5,
            displayName: "Needle Draft");
        Guid authorId = await database.SeedTaxonomyAsync(
            TaxonomyKind.Author,
            "Needle Author");
        Guid seriesId = await database.SeedTaxonomyAsync(
            TaxonomyKind.Series,
            "Needle Series");
        Guid tagId = await database.SeedTaxonomyAsync(
            TaxonomyKind.Tag,
            "Needle Tag");
        await using SearchHost host = await SearchHost.CreateAsync(database);

        UnifiedSearchResult result = await host.Search.SubmitAsync(
            "  Needle  ",
            TestContext.Current.CancellationToken);

        Assert.Equal("Needle", result.QueryText);
        Assert.Equal(UnifiedSearchStatus.Completed, result.Status);
        Assert.Equal(5, result.Groups.Count);
        Assert.All(
            result.Groups,
            group => Assert.Equal(
                UnifiedSearchGroupStatus.Succeeded,
                group.Status));

        UnifiedSearchItem library = Assert.Single(
            result.Group(UnifiedSearchGroupKind.Library).Items);
        Assert.Equal(libraryId, library.Id);
        Assert.True(library.MetadataVersion.HasValue);
        Assert.Equal(7L, library.MetadataVersion.Value);
        Assert.NotNull(library.MediaKind);
        Assert.Equal(MediaKind.Comic, library.MediaKind.Value);
        Assert.NotNull(library.Availability);
        Assert.Equal(
            LibraryAssetAvailability.Unknown,
            library.Availability.Value);

        UnifiedSearchItem inbox = Assert.Single(
            result.Group(UnifiedSearchGroupKind.Inbox).Items);
        Assert.Equal(inboxId, inbox.Id);
        Assert.True(inbox.MetadataVersion.HasValue);
        Assert.Equal(5L, inbox.MetadataVersion.Value);
        Assert.NotNull(inbox.InboxState);
        Assert.Equal(InboxItemState.ReadyToTag, inbox.InboxState.Value);

        AssertTerm(
            result.Group(UnifiedSearchGroupKind.Authors),
            authorId,
            TaxonomyKind.Author);
        AssertTerm(
            result.Group(UnifiedSearchGroupKind.Series),
            seriesId,
            TaxonomyKind.Series);
        AssertTerm(
            result.Group(UnifiedSearchGroupKind.Tags),
            tagId,
            TaxonomyKind.Tag);
        Assert.Same(
            host.Search,
            host.ConcreteSearch);
    }

    [Fact]
    public async Task Current_host_search_caps_each_group_and_reports_more()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.SeedFormalAssetAsync(
            "limit-one.png",
            "Limit One",
            metadataVersion: 1);
        await database.SeedFormalAssetAsync(
            "limit-two.png",
            "Limit Two",
            metadataVersion: 2);
        await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 1,
            displayName: "Limit Draft One");
        await database.SeedInboxItemAsync(
            InboxItemState.ConflictBlocked,
            metadataVersion: 2,
            displayName: "Limit Draft Two");
        await database.SeedTaxonomyAsync(TaxonomyKind.Author, "Limit Author One");
        await database.SeedTaxonomyAsync(TaxonomyKind.Author, "Limit Author Two");
        await database.SeedTaxonomyAsync(TaxonomyKind.Series, "Limit Series One");
        await database.SeedTaxonomyAsync(TaxonomyKind.Series, "Limit Series Two");
        await database.SeedTaxonomyAsync(TaxonomyKind.Tag, "Limit Tag One");
        await database.SeedTaxonomyAsync(TaxonomyKind.Tag, "Limit Tag Two");
        await using SearchHost host = await SearchHost.CreateAsync(
            database,
            resultsPerGroup: 1);

        UnifiedSearchResult result = await host.Search.SubmitAsync(
            "limit",
            TestContext.Current.CancellationToken);

        Assert.Equal(UnifiedSearchStatus.Completed, result.Status);
        Assert.All(
            result.Groups,
            group =>
            {
                Assert.Equal(
                    UnifiedSearchGroupStatus.Succeeded,
                    group.Status);
                Assert.Single(group.Items);
                Assert.NotNull(group.HasMore);
                Assert.True(group.HasMore.Value);
            });
    }

    [Fact]
    public async Task Empty_submission_does_not_assert_five_zero_results()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        await database.SeedFormalAssetAsync(
            "blank.png",
            "Blank",
            metadataVersion: 0);
        await using SearchHost host = await SearchHost.CreateAsync(database);

        UnifiedSearchResult result = await host.Search.SubmitAsync(
            " \t ",
            TestContext.Current.CancellationToken);

        Assert.Equal(UnifiedSearchStatus.EmptyQuery, result.Status);
        Assert.Equal(string.Empty, result.QueryText);
        Assert.Equal(5, result.Groups.Count);
        Assert.All(
            result.Groups,
            group =>
            {
                Assert.Equal(
                    UnifiedSearchGroupStatus.NotRequested,
                    group.Status);
                Assert.Empty(group.Items);
                Assert.Null(group.HasMore);
                Assert.Null(group.ErrorCode);
            });
    }

    [Fact]
    public async Task Independent_explicit_path_hosts_do_not_share_query_results()
    {
        await using TestMediaDatabase firstDatabase =
            await TestMediaDatabase.CreateAsync();
        await using TestMediaDatabase secondDatabase =
            await TestMediaDatabase.CreateAsync();
        await firstDatabase.MigrateAsync();
        await secondDatabase.MigrateAsync();
        Guid firstId = await firstDatabase.SeedFormalAssetAsync(
            "shared-first.png",
            "Shared Needle First",
            metadataVersion: 1);
        Guid secondId = await secondDatabase.SeedFormalAssetAsync(
            "shared-second.png",
            "Shared Needle Second",
            metadataVersion: 2);
        await using SearchHost firstHost =
            await SearchHost.CreateAsync(firstDatabase);
        await using SearchHost secondHost =
            await SearchHost.CreateAsync(secondDatabase);

        Task<UnifiedSearchResult> firstTask = firstHost.Search.SubmitAsync(
            "shared needle",
            TestContext.Current.CancellationToken);
        Task<UnifiedSearchResult> secondTask = secondHost.Search.SubmitAsync(
            "shared needle",
            TestContext.Current.CancellationToken);
        UnifiedSearchResult[] results =
            await Task.WhenAll(firstTask, secondTask);
        UnifiedSearchResult firstResult = results[0];
        UnifiedSearchResult secondResult = results[1];

        Guid[] firstIds = firstResult.Groups
            .SelectMany(group => group.Items)
            .Select(item => item.Id)
            .ToArray();
        Guid[] secondIds = secondResult.Groups
            .SelectMany(group => group.Items)
            .Select(item => item.Id)
            .ToArray();
        Assert.Contains(firstId, firstIds);
        Assert.DoesNotContain(secondId, firstIds);
        Assert.Contains(secondId, secondIds);
        Assert.DoesNotContain(firstId, secondIds);
        Assert.Equal(
            firstDatabase.DatabasePath,
            firstHost.RegisteredPaths.DatabasePath);
        Assert.Equal(
            secondDatabase.DatabasePath,
            secondHost.RegisteredPaths.DatabasePath);
        Assert.NotEqual(
            firstHost.RegisteredPaths.DatabasePath,
            secondHost.RegisteredPaths.DatabasePath);
        Assert.NotSame(firstHost.Search, secondHost.Search);
    }

    [Fact]
    public async Task Raw_unicode_space_query_matches_unmodified_library_text()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        const string title = "全角　标题";
        Guid libraryId = await database.SeedFormalAssetAsync(
            "unicode-space.png",
            title,
            metadataVersion: 3);
        string persistedBefore = await ReadPersistedTitleAsync(
            database,
            libraryId);
        await using SearchHost host = await SearchHost.CreateAsync(database);

        UnifiedSearchResult result = await host.Search.SubmitAsync(
            title,
            TestContext.Current.CancellationToken);
        string persistedAfter = await ReadPersistedTitleAsync(
            database,
            libraryId);

        UnifiedSearchItem item = Assert.Single(
            result.Group(UnifiedSearchGroupKind.Library).Items);
        Assert.Equal(libraryId, item.Id);
        Assert.Equal(title, item.DisplayName);
        Assert.Equal(persistedBefore, persistedAfter);
        Assert.Equal(title, persistedAfter);
    }

    private static Task<string> ReadPersistedTitleAsync(
        TestMediaDatabase database,
        Guid assetId) =>
        database.ScalarAsync<string>(
            "SELECT display_name FROM media_assets WHERE id = $id",
            ("$id", assetId));

    private static void AssertTerm(
        UnifiedSearchGroupResult group,
        Guid id,
        TaxonomyKind kind)
    {
        UnifiedSearchItem item = Assert.Single(group.Items);
        Assert.Equal(id, item.Id);
        Assert.Null(item.MetadataVersion);
        Assert.Equal(kind, item.TaxonomyKind!.Value);
    }

    private sealed class SearchHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private SearchHost(ServiceProvider provider, AppDataPaths paths)
        {
            _provider = provider;
            RegisteredPaths = provider
                .GetRequiredService<IAppDataPathProvider>()
                .GetPaths();
            Search = provider.GetRequiredService<IUnifiedSearchService>();
            ConcreteSearch = provider.GetRequiredService<UnifiedSearchService>();
        }

        public AppDataPaths RegisteredPaths { get; }

        public IUnifiedSearchService Search { get; }

        public UnifiedSearchService ConcreteSearch { get; }

        public static Task<SearchHost> CreateAsync(
            TestMediaDatabase database,
            int resultsPerGroup = 20)
        {
            string root = Path.GetDirectoryName(database.DatabasePath)!;
            var paths = new AppDataPaths(
                root,
                database.DatabasePath,
                Path.Combine(root, "logs"),
                Path.Combine(root, "work"));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<
                IHostApplicationLifetime,
                TestHostLifetime>();
            services.AddMediaApplication();
            services.AddSingleton(new UnifiedSearchLimits(resultsPerGroup));
            services.AddMediaInfrastructureWithPaths(paths);
            return Task.FromResult(new SearchHost(
                services.BuildServiceProvider(
                    new ServiceProviderOptions
                    {
                        ValidateOnBuild = true,
                        ValidateScopes = true
                    }),
                paths));
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }

    private sealed class TestHostLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();
        private readonly CancellationTokenSource _stopped = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => _stopped.Token;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose()
        {
            _stopping.Dispose();
            _stopped.Dispose();
        }
    }
}
