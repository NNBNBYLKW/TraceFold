using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class DataProtectionBackupCancellationPersistenceTests
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Canceled_isolated_backup_preserves_existing_data_and_same_name_retry_succeeds()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TemporaryDirectory fixture =
            TemporaryDirectory.Create("tracefold-d1-cancel-");
        string sourceRoot = Path.Combine(fixture.Path, "source");
        string destinationParent =
            Path.Combine(fixture.Path, "backups");
        string databasePath =
            Path.Combine(sourceRoot, "media-desktop.db");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(destinationParent);

        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(
                $"Data Source={databasePath};Pooling=False")
            .Options;
        await using (var database = new MediaDesktopDbContext(options))
        {
            await database.Database.MigrateAsync(token);
        }

        string existingBackup =
            Path.Combine(destinationParent, "existing-user-backup");
        string existingManifest =
            Path.Combine(existingBackup, "manifest.json");
        Directory.CreateDirectory(existingBackup);
        byte[] existingBytes = [4, 8, 15, 16, 23, 42];
        await File.WriteAllBytesAsync(
            existingManifest,
            existingBytes,
            token);
        var service = new SqliteUserDataBackupService();
        var request = new UserDataBackupCreateRequest(
            databasePath,
            sourceRoot,
            destinationParent,
            "small-backup",
            UserDataBackupSourceSpaceState.LegacyUnassigned,
            SourceSpaceId: null,
            "desktop-tests",
            Array.Empty<UserDataBackupRootReference>());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        OperationCanceledException canceled =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.CreateAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.True(
            UserDataBackupWriteFailureData.TryGet(
                canceled,
                out UserDataBackupWriteFailure? writeFailure));
        Assert.False(writeFailure!.FinalPublished);
        Assert.False(Directory.Exists(
            Path.Combine(destinationParent, "small-backup")));
        Assert.Equal(
            existingBytes,
            await File.ReadAllBytesAsync(existingManifest, token));

        UserDataBackupCreationResult created =
            await service.CreateAsync(request, token);
        UserDataBackupInspection inspection =
            await service.InspectAsync(created.ManifestPath, token);

        Assert.True(Directory.Exists(created.BackupDirectory));
        Assert.Equal(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            inspection.Manifest.Completeness);
        Assert.Equal(
            existingBytes,
            await File.ReadAllBytesAsync(existingManifest, token));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private TemporaryDirectory(string path) => Path = path;

        public string Path { get; }

        public static TemporaryDirectory Create(string prefix) =>
            new(Directory.CreateTempSubdirectory(prefix).FullName);

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
