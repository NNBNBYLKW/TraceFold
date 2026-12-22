using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedComicSqliteFilesystem")]
public sealed class EfComicReadingStoreJsonBudgetTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oversized_snapshot_is_withheld_by_sql_before_the_store_materializes_it(bool embeddedNul)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicStoreFixture fixture = await ComicStoreFixture.CreateAsync(token);
        var archive = await ComicFixtures.ArchiveAsync(new[] { ("1.png", ComicFixtures.Png()) }, token);
        var published = await fixture.PublishAsync("book.cbz", archive, token);
        ComicVolumeState before = (await fixture.Store().LoadAsync(published.AssetId, token))!;
        // Retained owned fixture only: the NUL case has SQLite text length zero
        // despite its oversized suffix, so a plain length predicate is insufficient.
        string oversized = (embeddedNul ? "\0" : "") + new string(' ', 200_000) + "[]";
        await using (MediaDesktopDbContext seed = await fixture.Factory.CreateDbContextAsync(token))
            Assert.Equal(1, await seed.ComicOrderSnapshots
                .Where(row => row.Id == before.CurrentOrderSnapshotId && row.SourceVersionId == before.SourceVersionId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DisplayPageIdsJson, oversized), token));

        var commands = new SnapshotCommands();
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            { DataSource = fixture.Binding.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString())
            .AddInterceptors(commands).Options;
        var store = new EfComicReadingStore(new Factory(options), fixture.Binding);

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => store.LoadAsync(published.AssetId, token));

        Assert.Equal(ComicErrorCode.ArchiveLimit, failure.Code);
        // Error code alone also passes with the old client-side check. Require
        // the first/only snapshot SELECT to withhold the payload in SQL, without
        // a separate full-row fetch or a truncated-JSON parsing workaround.
        string sql = Assert.Single(commands.Queries);
        Assert.Contains("CASE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("length(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("instr(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("substr(", sql, StringComparison.OrdinalIgnoreCase);
        await using MediaDesktopDbContext verify = await fixture.Factory.CreateDbContextAsync(token);
        var version = await verify.ComicSourceVersions.AsNoTracking()
            .Where(row => row.Id == before.SourceVersionId && row.ComicAssetId == before.AssetId)
            .Select(row => new { row.OrderVersion, row.HistoryVersion, row.CurrentOrderSnapshotId }).SingleAsync(token);
        Assert.Equal(before.OrderVersion, version.OrderVersion);
        Assert.Equal(before.HistoryVersion, version.HistoryVersion);
        Assert.Equal(before.CurrentOrderSnapshotId, version.CurrentOrderSnapshotId);
        ComicReadingProgressRow progress = await verify.ComicReadingProgress.AsNoTracking()
            .SingleAsync(row => row.SourceVersionId == before.SourceVersionId, token);
        Assert.Equal(before.Progress.CurrentPageId, progress.CurrentPageId);
        Assert.Equal(before.Progress.Version, progress.ProgressVersion);
    }

    private sealed class Factory(DbContextOptions<MediaDesktopDbContext> options) : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);
    }

    private sealed class SnapshotCommands : DbCommandInterceptor
    {
        public List<string> Queries { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"comic_order_snapshots\"", StringComparison.OrdinalIgnoreCase))
                Queries.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
