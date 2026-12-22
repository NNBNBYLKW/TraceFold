using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class LibraryAvailabilityPersistenceTests
{
    [Fact]
    public async Task Search_hides_confirmed_missing_and_reveals_restored_records()
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await database.InsertStage1SettingsAsync(
            Path.Combine(root.Path, "inbox"),
            library,
            Path.Combine(root.Path, "work"));
        Guid presentId = await database.SeedFormalAssetAsync(
            "present.jpg",
            displayName: null,
            metadataVersion: 0);
        Guid restoredId = await database.SeedFormalAssetAsync(
            "restored.jpg",
            displayName: null,
            metadataVersion: 0);
        string presentRelativePath = await ReadAssetRelativePathAsync(
            database,
            presentId);
        string restoredRelativePath = await ReadAssetRelativePathAsync(
            database,
            restoredId);
        string presentPath = Path.Combine(library, presentRelativePath);
        string restoredPath = Path.Combine(library, restoredRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(presentPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(restoredPath)!);
        await File.WriteAllTextAsync(
            presentPath,
            "present",
            TestContext.Current.CancellationToken);
        var query = new LibraryQueryService(
            new EfLibraryQueryStore(database.CreateContextFactory()),
            new EfDirectorySettingsStore(database.CreateContextFactory()),
            new LocalLibraryAvailabilityProbe());

        LibraryAssetDto initial = Assert.Single(await query.SearchAsync(
            LibraryQuery.Default,
            TestContext.Current.CancellationToken));
        Assert.Equal(presentId, initial.Id);
        Assert.Equal(presentRelativePath, initial.RelativePath);
        Assert.Equal(
            LibraryAssetAvailability.Available,
            initial.Availability);

        await File.WriteAllTextAsync(
            restoredPath,
            "restored",
            TestContext.Current.CancellationToken);
        IReadOnlyList<LibraryAssetDto> restored = await query.SearchAsync(
            LibraryQuery.Default,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            new[] { presentId, restoredId }.Order(),
            restored.Select(card => card.Id).Order());

        File.Delete(presentPath);
        File.Delete(restoredPath);
        Assert.Empty(await query.SearchAsync(
            LibraryQuery.Default,
            TestContext.Current.CancellationToken));
    }

    private static async Task<string> ReadAssetRelativePathAsync(
        TestMediaDatabase database,
        Guid assetId)
    {
        await using MediaDesktopDbContext context =
            database.CreateContextFactory().CreateDbContext();
        DbConnection connection = context.Database.GetDbConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT relative_path FROM media_assets WHERE upper(id) = upper($id)";
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "$id";
        parameter.Value = assetId.ToString("D");
        command.Parameters.Add(parameter);
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return value is string relativePath
            ? relativePath
            : throw new InvalidOperationException(
                "The formal asset relative path is missing.");
    }
}
