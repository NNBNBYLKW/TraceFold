using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class N25ReadingProgressFixtureTests
{
    [Fact]
    public async Task Prepared_fixture_exposes_comic_and_same_name_ebooks_through_production_queries()
    {
        string? databasePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_N25_PROGRESS_FIXTURE_DB");
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            Assert.Skip(
                "TRACEFOLD_N25_PROGRESS_FIXTURE_DB is required for package fixture validation.");
        }

        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(
                $"Data Source={Path.GetFullPath(databasePath)};Pooling=False")
            .Options;
        var factory = new FixtureContextFactory(options);
        var comicQuery = new EfComicReadingProgressQuery(factory);
        var ebookQuery = new EfEBookReadingProgressQuery(factory);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        ComicReadingProgressListPage comics =
            await comicQuery.QueryAsync(
                0,
                25,
                searchText: null,
                cancellationToken);
        ComicReadingProgressListItem comic = Assert.Single(comics.Items);
        Assert.False(comics.HasMore);
        Assert.Equal(
            "TraceFold-N25-Comic-5pages.cbz",
            comic.FileName);
        Assert.Equal(ComicSourceKind.CbzArchive, comic.SourceKind);
        Assert.Equal(1, comic.PageNumber);
        Assert.Equal(5, comic.PageCount);
        ComicReadingProgressListItem? currentComic =
            await comicQuery.FindCurrentAsync(
                comic.AssetId,
                cancellationToken);
        Assert.NotNull(currentComic);
        Assert.Equal(comic.CurrentPageId, currentComic.CurrentPageId);
        Assert.Equal(comic.ProgressVersion, currentComic.ProgressVersion);

        EBookReadingProgressListPage ebooks =
            await ebookQuery.QueryAsync(
                0,
                25,
                searchText: null,
                cancellationToken);
        Assert.Equal(2, ebooks.Items.Count);
        Assert.False(ebooks.HasMore);
        Assert.Single(
            ebooks.Items.Select(item => item.DisplayName).Distinct());
        Assert.Equal(
            2,
            ebooks.Items.Select(item => item.FileName).Distinct().Count());
        Assert.Equal(
            2,
            ebooks.Items.Select(item => item.AssetId).Distinct().Count());
        Assert.All(
            ebooks.Items,
            item => Assert.Equal("Same Reading Item", item.DisplayName));
        foreach (EBookReadingProgressListItem expected in ebooks.Items)
        {
            EBookReadingProgressListItem? current =
                await ebookQuery.FindCurrentAsync(
                    expected.AssetId,
                    cancellationToken);
            Assert.NotNull(current);
            Assert.Equal(expected.FileName, current.FileName);
            Assert.Equal(expected.Format, current.Format);
            Assert.Equal(expected.SourceLength, current.SourceLength);
            Assert.Equal(expected.SourceSha256, current.SourceSha256);
            Assert.Equal(expected.PositionIndex0, current.PositionIndex0);
            Assert.Equal(expected.PositionCount, current.PositionCount);
        }
    }

    private sealed class FixtureContextFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new MediaDesktopDbContext(options));
        }
    }
}
