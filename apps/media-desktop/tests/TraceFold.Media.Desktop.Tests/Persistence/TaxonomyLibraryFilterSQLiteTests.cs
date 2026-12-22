using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class TaxonomyLibraryFilterSQLiteTests
{
    [Fact]
    public async Task Taxonomy_listing_filters_real_sqlite_by_kind_id_and_active_lifecycle()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        Guid firstAuthorId = Guid.NewGuid();
        Guid secondAuthorId = Guid.NewGuid();
        Guid seriesId = Guid.NewGuid();
        Guid firstTagId = Guid.NewGuid();
        Guid secondTagId = Guid.NewGuid();
        Guid firstAssetId = Guid.NewGuid();
        Guid secondAssetId = Guid.NewGuid();
        Guid archivedAssetId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-18T00:00:00Z");

        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            context.TaxonomyTerms.AddRange(
                Term(firstAuthorId, "author", "Same", now),
                Term(secondAuthorId, "author", "Other", now),
                Term(seriesId, "series", "Same", now),
                Term(firstTagId, "tag", "Same", now),
                Term(secondTagId, "tag", "Other", now));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            context.MediaAssets.AddRange(
                Asset(
                    firstAssetId,
                    "same-active-1.png",
                    seriesId,
                    LibraryLifecycleState.Active,
                    now),
                Asset(
                    secondAssetId,
                    "same-active-2.png",
                    null,
                    LibraryLifecycleState.Active,
                    now),
                Asset(
                    archivedAssetId,
                    "same-archived.png",
                    seriesId,
                    LibraryLifecycleState.Archived,
                    now));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            context.MediaAssetAuthors.AddRange(
                new MediaAssetAuthorRow
                {
                    MediaAssetId = firstAssetId,
                    AuthorId = firstAuthorId,
                    Ordinal = 0
                },
                new MediaAssetAuthorRow
                {
                    MediaAssetId = secondAssetId,
                    AuthorId = secondAuthorId,
                    Ordinal = 0
                },
                new MediaAssetAuthorRow
                {
                    MediaAssetId = archivedAssetId,
                    AuthorId = firstAuthorId,
                    Ordinal = 0
                });
            context.MediaAssetTags.AddRange(
                new MediaAssetTagRow
                {
                    MediaAssetId = firstAssetId,
                    TagId = firstTagId,
                    Ordinal = 0
                },
                new MediaAssetTagRow
                {
                    MediaAssetId = secondAssetId,
                    TagId = secondTagId,
                    Ordinal = 0
                },
                new MediaAssetTagRow
                {
                    MediaAssetId = archivedAssetId,
                    TagId = firstTagId,
                    Ordinal = 0
                });
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var taxonomy = new EfTaxonomyStore(factory);
        LibraryQuery activeSameName = LibraryQuery.Create(
            "Same",
            LibraryMediaFilter.All,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.DisplayName,
            LibrarySortDirection.Ascending);
        Guid[] sameNameResults = (await store.SearchAsync(
            activeSameName,
            TestContext.Current.CancellationToken))
            .Select(item => item.Id)
            .ToArray();
        Assert.Equal(2, sameNameResults.Length);
        Assert.Contains(firstAssetId, sameNameResults);
        Assert.Contains(secondAssetId, sameNameResults);
        Assert.Equal(
            [firstAssetId],
            (await store.SearchAsync(
                activeSameName with { AuthorIds = [firstAuthorId] },
                TestContext.Current.CancellationToken))
                .Select(item => item.Id));
        Assert.Equal(
            [firstAssetId],
            (await store.SearchAsync(
                activeSameName with { SeriesId = seriesId },
                TestContext.Current.CancellationToken))
                .Select(item => item.Id));
        Assert.Equal(
            [firstAssetId],
            (await store.SearchAsync(
                activeSameName with { TagIds = [firstTagId] },
                TestContext.Current.CancellationToken))
                .Select(item => item.Id));
        Assert.Empty(await store.SearchAsync(
            activeSameName with { TagIds = [Guid.NewGuid()] },
            TestContext.Current.CancellationToken));

        IReadOnlyList<TaxonomyReferenceValidationResult> valid =
            await taxonomy.ValidateReferencesAsync(
                [(TaxonomyKind.Author, firstAuthorId)],
                TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(valid).Succeeded);
        IReadOnlyList<TaxonomyReferenceValidationResult> mismatch =
            await taxonomy.ValidateReferencesAsync(
                [(TaxonomyKind.Tag, firstAuthorId)],
                TestContext.Current.CancellationToken);
        Assert.Equal(
            "metadata.taxonomy_kind_mismatch",
            Assert.Single(mismatch).ErrorCode);
        IReadOnlyList<TaxonomyReferenceValidationResult> missing =
            await taxonomy.ValidateReferencesAsync(
                [(TaxonomyKind.Series, Guid.NewGuid())],
                TestContext.Current.CancellationToken);
        Assert.Equal(
            "metadata.taxonomy_missing",
            Assert.Single(missing).ErrorCode);
    }

    private static TaxonomyTermRow Term(
        Guid id,
        string kind,
        string displayName,
        DateTimeOffset now) =>
        new()
        {
            Id = id,
            Kind = kind,
            DisplayName = displayName,
            NormalizedName = displayName.ToUpperInvariant(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

    private static MediaAssetRow Asset(
        Guid id,
        string relative,
        Guid? seriesId,
        LibraryLifecycleState lifecycle,
        DateTimeOffset now) =>
        new()
        {
            Id = id,
            MediaKind = MediaKind.Image,
            ActualFilename = relative,
            RelativePath = relative,
            NormalizedRelativePath = relative.ToUpperInvariant(),
            DisplayName = "Same",
            Size = 3,
            Sha256 = new string('A', 64),
            SeriesId = seriesId,
            MetadataVersion = 1,
            LifecycleState = lifecycle,
            LifecycleVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);
    }
}
