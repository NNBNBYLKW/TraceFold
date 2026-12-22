using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class LibraryPagedSQLiteTests
{
    [Fact]
    public async Task Stable_sqlite_pages_match_full_library_search_and_skip_missing()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-d6-library-pages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var connection = new SqliteConnection(
                "Data Source=:memory:");
            await connection.OpenAsync(
                TestContext.Current.CancellationToken);
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options;
            var factory = new Factory(options);
            Guid[] ids =
            [
                Guid.Parse("00000000-0000-0000-0000-000000000002"),
                Guid.Parse("00000000-0000-0000-0000-000000000001"),
                Guid.Parse("00000000-0000-0000-0000-000000000006"),
                Guid.Parse("00000000-0000-0000-0000-000000000005"),
                Guid.Parse("00000000-0000-0000-0000-000000000004"),
                Guid.Parse("00000000-0000-0000-0000-000000000003"),
                Guid.Parse("00000000-0000-0000-0000-000000000007")
            ];
            await SeedAsync(
                root,
                factory,
                ids,
                TestContext.Current.CancellationToken);
            var store = new EfLibraryQueryStore(factory);
            var settings = new SettingsStore(root);
            var probe = new LocalLibraryAvailabilityProbe();
            var full = new LibraryQueryService(
                store,
                settings,
                probe);
            var paged = new LibraryPagedQueryService(
                store,
                settings,
                probe);
            LibraryQuery query = LibraryQuery.Create(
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
                LibrarySortDirection.Ascending);

            IReadOnlyList<LibraryAssetDto> expected =
                await full.SearchAsync(
                    query,
                    TestContext.Current.CancellationToken);
            LibraryPageWalkResult actual =
                await new LibraryPageWalker(paged).WalkAsync(
                    query,
                    3,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                expected.Select(item => item.Id),
                actual.Items.Select(item => item.Id));
            Assert.Equal(2, actual.PageCount);
            Assert.DoesNotContain(
                actual.Items,
                item => item.Id == ids[6]);
            Assert.Equal(
                [ids[5], ids[4], ids[1]],
                actual.Items.Take(3).Select(item => item.Id));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task SeedAsync(
        string root,
        IDbContextFactory<MediaDesktopDbContext> factory,
        Guid[] ids,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken);
        await context.Database.EnsureCreatedAsync(cancellationToken);
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-11-26T00:00:00Z");
        context.MediaAssets.AddRange(
            Row(ids[0], "nested/b/same.png", "Same", created),
            Row(ids[1], "nested/a/same.png", "Same", created),
            Row(ids[2], "second.png", "Second", created),
            Row(ids[3], "third.png", "Third", created),
            Row(ids[4], "fourth.png", "Fourth", created),
            Row(ids[5], "fifth.png", "Fifth", created),
            Row(ids[6], "missing.png", "Missing", created));
        await context.SaveChangesAsync(cancellationToken);
        foreach (string relative in new[]
                 {
                     "nested/b/same.png",
                     "nested/a/same.png",
                     "second.png",
                     "third.png",
                     "fourth.png",
                     "fifth.png"
                 })
        {
            string path = Path.Combine(
                root,
                relative.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(
                path,
                [1, 2, 3],
                cancellationToken);
        }
    }

    private static MediaAssetRow Row(
        Guid id,
        string relative,
        string displayName,
        DateTimeOffset created) =>
        new()
        {
            Id = id,
            MediaKind = MediaKind.Image,
            ActualFilename = Path.GetFileName(relative),
            RelativePath = relative,
            NormalizedRelativePath = relative.ToUpperInvariant(),
            DisplayName = displayName,
            Size = 3,
            Sha256 = new string('A', 64),
            MetadataVersion = 1,
            LifecycleState =
                TraceFold.Media.Application.LibraryLifecycle
                    .LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);
    }

    private sealed class SettingsStore(string root)
        : IDirectorySettingsStore
    {
        private readonly LibraryFolders _folders = new(
            Path.Combine(root, "inbox"),
            root,
            Path.Combine(root, "work"));

        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryFolders?>(_folders);

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
