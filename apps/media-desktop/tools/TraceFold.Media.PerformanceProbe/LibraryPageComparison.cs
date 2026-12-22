using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.PerformanceProbe;

internal static class LibraryPageComparison
{
    private const string Usage =
        "library-pages --database <absolute-existing-db> --library-root <absolute-existing-dir> --result <absolute-new-json> --page-size <1..200>";

    public static async Task<int> RunAsync(string[] args)
    {
        if (!TryParse(
                args,
                out string database,
                out string libraryRoot,
                out string resultPath,
                out int pageSize))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (!File.Exists(database)
            || !Directory.Exists(libraryRoot)
            || File.Exists(resultPath)
            || !Directory.Exists(Path.GetDirectoryName(resultPath)))
        {
            Console.Error.WriteLine("library-pages.inputs_invalid");
            return 2;
        }

        string databaseHashBefore = await HashAsync(database);
        long databaseBytesBefore = new FileInfo(database).Length;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connectionString)
            .Options;
        var factory = new Factory(options);
        var store = new EfLibraryQueryStore(factory);
        var settings = new SettingsStore(libraryRoot);
        var availability = new LocalLibraryAvailabilityProbe(factory);
        var fullService = new LibraryQueryService(
            store,
            settings,
            availability);
        var pageService = new LibraryPagedQueryService(
            store,
            settings,
            availability);
        LibraryQuery query = LibraryQuery.Default;

        long fullStarted = Stopwatch.GetTimestamp();
        IReadOnlyList<LibraryAssetDto> full = await fullService.SearchAsync(
            query,
            CancellationToken.None);
        double fullMs = Stopwatch.GetElapsedTime(
            fullStarted,
            Stopwatch.GetTimestamp()).TotalMilliseconds;

        long pagesStarted = Stopwatch.GetTimestamp();
        LibraryPageWalkResult pages =
            await new LibraryPageWalker(pageService).WalkAsync(
                query,
                pageSize,
                CancellationToken.None);
        double pagesMs = Stopwatch.GetElapsedTime(
            pagesStarted,
            Stopwatch.GetTimestamp()).TotalMilliseconds;

        LibraryPageResult first = await pageService.SearchAsync(
            new LibraryPageRequest(query, null, pageSize),
            CancellationToken.None);
        LibraryPageResult stale = await pageService.SearchAsync(
            new LibraryPageRequest(
                query with
                {
                    DisplayName =
                        LibraryDisplayNameFilter.ActualFilename
                },
                first.NextCursor,
                pageSize),
            CancellationToken.None);

        string databaseHashAfter = await HashAsync(database);
        long databaseBytesAfter = new FileInfo(database).Length;
        Guid[] fullIds = full.Select(item => item.Id).ToArray();
        Guid[] pageIds = pages.Items.Select(item => item.Id).ToArray();
        var result = new
        {
            schema = "tracefold.library-pages.consumer/v1",
            status =
                fullIds.SequenceEqual(pageIds)
                && stale.Status == LibraryPageResultStatus.StaleCursor
                    ? "Passed_StableDataEquivalent"
                    : "Failed",
            database,
            databaseBytesBefore,
            databaseHashBefore,
            databaseBytesAfter,
            databaseHashAfter,
            databaseReadOnlyConnection = true,
            libraryRoot,
            pageSize,
            fullCount = full.Count,
            pagedCount = pages.Items.Count,
            pageCount = pages.PageCount,
            pageSizes = pages.PageSizes,
            sameAssetIdSequence = fullIds.SequenceEqual(pageIds),
            sameDisplayNameSequence = full.Select(item => item.DisplayName)
                .SequenceEqual(pages.Items.Select(item => item.DisplayName)),
            firstPageCount = first.Items.Count,
            firstHasMore = first.HasMore,
            firstNextOffset = first.NextCursor?.Offset,
            changedQueryStatus = stale.Status.ToString(),
            changedQueryError = stale.ErrorCode,
            fullElapsedMs = fullMs,
            pagedElapsedMs = pagesMs,
            note =
                "Stable synthetic data only. Offset cursors are query-bound but are not a cross-request snapshot; restart on any library mutation."
        };
        await using FileStream output = new(
            resultPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            81920,
            FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(
            output,
            result,
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
        await output.FlushAsync();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            result.status,
            result.fullCount,
            result.pageCount,
            result.sameAssetIdSequence,
            result.changedQueryStatus,
            resultPath
        }));
        return result.status == "Passed_StableDataEquivalent" ? 0 : 1;
    }

    private static bool TryParse(
        string[] args,
        out string database,
        out string libraryRoot,
        out string resultPath,
        out int pageSize)
    {
        database = string.Empty;
        libraryRoot = string.Empty;
        resultPath = string.Empty;
        pageSize = 0;
        if (args.Length != 9
            || args[0] != "library-pages"
            || args[1] != "--database"
            || args[3] != "--library-root"
            || args[5] != "--result"
            || args[7] != "--page-size"
            || !Path.IsPathFullyQualified(args[2])
            || !Path.IsPathFullyQualified(args[4])
            || !Path.IsPathFullyQualified(args[6])
            || !int.TryParse(args[8], out pageSize)
            || pageSize is < 1 or > 200)
        {
            return false;
        }
        database = Path.GetFullPath(args[2]);
        libraryRoot = Path.GetFullPath(args[4]);
        resultPath = Path.GetFullPath(args[6]);
        return true;
    }

    private static async Task<string> HashAsync(string path)
    {
        await using FileStream input = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(
            await SHA256.HashDataAsync(input));
    }

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);
    }

    private sealed class SettingsStore(string libraryRoot)
        : IDirectorySettingsStore
    {
        private readonly LibraryFolders _folders = new(
            Path.Combine(libraryRoot, "..", "inbox"),
            libraryRoot,
            Path.Combine(libraryRoot, "..", "work"));

        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryFolders?>(_folders);

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
