using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class D6ReadingProgressFixtureTests
{
    [Fact]
    public async Task Prepared_fixture_materializes_both_production_progress_queries()
    {
        string? databasePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D6_PROGRESS_FIXTURE_DB");
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            Assert.Skip(
                "TRACEFOLD_D6_PROGRESS_FIXTURE_DB is required for package fixture validation.");
        }

        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(
                $"Data Source={Path.GetFullPath(databasePath)};Pooling=False")
            .Options;
        var factory = new FixtureContextFactory(options);
        var comicQuery = new EfComicReadingProgressQuery(factory);
        var ebookQuery = new EfEBookReadingProgressQuery(factory);
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            var candidates = await EfComicReadingProgressQuery
                .CreatePageQuery(context, 0, 100)
                .ToArrayAsync(TestContext.Current.CancellationToken);
            Assert.True(
                candidates.Length == 26,
                $"comic candidates={candidates.Length}");
            Guid[] candidateVersions = candidates
                .Select(candidate => candidate.SourceVersionId)
                .Distinct()
                .ToArray();
            var details = await EfComicReadingProgressQuery
                .CreateDetailQuery(
                    context,
                    candidateVersions)
                .ToArrayAsync(TestContext.Current.CancellationToken);
            Assert.True(
                details.Length == 26,
                $"comic candidates={candidates.Length}; details={details.Length}");
            Guid[] pageVersions = details
                .Where(detail =>
                    detail.PageCount >= 1
                    && detail.PageCount <= 8192)
                .Select(detail => detail.SourceVersionId)
                .ToArray();
            var pageFacts = await EfComicReadingProgressQuery
                .CreatePageFactsQuery(
                    context,
                    pageVersions)
                .ToArrayAsync(TestContext.Current.CancellationToken);
            Assert.True(
                pageFacts.Length == 130,
                $"comic candidates={candidates.Length}; details={details.Length}; pageFacts={pageFacts.Length}");
            Assert.Equal(
                26,
                pageFacts
                    .GroupBy(page => page.SourceVersionId)
                    .Count(group => group.Count() == 5));
        }

        ComicReadingProgressListPage comicFirst =
            await comicQuery.QueryAsync(
                0,
                25,
                searchText: null,
                TestContext.Current.CancellationToken);
        ComicReadingProgressListPage comicSecond =
            await comicQuery.QueryAsync(
                25,
                25,
                searchText: null,
                TestContext.Current.CancellationToken);
        ComicReadingProgressListItem[] comics =
            comicFirst.Items.Concat(comicSecond.Items).ToArray();
        Assert.Equal(25, comicFirst.Items.Count);
        Assert.True(comicFirst.HasMore);
        Assert.Single(comicSecond.Items);
        Assert.False(comicSecond.HasMore);
        Assert.Equal(26, comics.Length);
        ComicReadingProgressListItem comicMarker =
            Assert.Single(
                comics,
                item => item.DisplayName == "D6 Marker Comic");
        Assert.Equal("D6-Comic-Marker-26.cbz", comicMarker.FileName);
        Assert.Equal(2, comicMarker.PageNumber);
        Assert.Equal(5, comicMarker.PageCount);
        Assert.DoesNotContain(
            comics,
            item => item.DisplayName == "D6 NoProgress Comic");
        foreach (ComicReadingProgressListItem expected in comics)
        {
            ComicReadingProgressListItem? currentComic =
                await comicQuery.FindCurrentAsync(
                    expected.AssetId,
                    TestContext.Current.CancellationToken);
            Assert.NotNull(currentComic);
            Assert.Equal(expected.CurrentPageId, currentComic.CurrentPageId);
            Assert.Equal(expected.PageNumber, currentComic.PageNumber);
            Assert.Equal(expected.PageCount, currentComic.PageCount);
        }

        EBookReadingProgressListPage ebookFirst =
            await ebookQuery.QueryAsync(
                0,
                25,
                searchText: null,
                TestContext.Current.CancellationToken);
        EBookReadingProgressListPage ebookSecond =
            await ebookQuery.QueryAsync(
                25,
                25,
                searchText: null,
                TestContext.Current.CancellationToken);
        EBookReadingProgressListItem[] ebooks =
            ebookFirst.Items.Concat(ebookSecond.Items).ToArray();
        Assert.Equal(25, ebookFirst.Items.Count);
        Assert.True(ebookFirst.HasMore);
        Assert.Single(ebookSecond.Items);
        Assert.False(ebookSecond.HasMore);
        Assert.Equal(26, ebooks.Length);
        EBookReadingProgressListItem pdfMarker =
            Assert.Single(
                ebooks,
                item => item.DisplayName == "D6 Marker PDF Page 2");
        Assert.Equal(
            "TraceFold-D6-Resume-PDF-3pages.pdf",
            pdfMarker.FileName);
        Assert.Equal(EBookFormat.Pdf, pdfMarker.Format);
        Assert.Equal(1, pdfMarker.PositionIndex0);
        Assert.Equal(3, pdfMarker.PositionCount);
        EBookReadingProgressListItem epubMarker =
            Assert.Single(
                ebooks,
                item => item.DisplayName == "D6 Marker EPUB Chapter 3");
        Assert.Equal(
            "TraceFold-D6-Resume-EPUB2-NCX.epub",
            epubMarker.FileName);
        Assert.Equal(EBookFormat.Epub, epubMarker.Format);
        Assert.Equal(2, epubMarker.PositionIndex0);
        Assert.Equal(3, epubMarker.PositionCount);
        Assert.DoesNotContain(
            ebooks,
            item => item.DisplayName == "D6 NoProgress EBook");
        foreach (EBookReadingProgressListItem expected in ebooks)
        {
            EBookReadingProgressListItem? current =
                await ebookQuery.FindCurrentAsync(
                    expected.AssetId,
                    TestContext.Current.CancellationToken);
            Assert.NotNull(current);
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
