using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

internal sealed class ComicStoreFixture
{
    private ComicStoreFixture(string root)
    {
        Root = root;
        Library = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        Inbox = Directory.CreateDirectory(Path.Combine(root, "inbox")).FullName;
        Work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        string database = Path.Combine(root, "comic.db");
        using (var file = new FileStream(database, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()).Options;
        Factory = new FactoryImpl(options);
        Binding = new(database, Library);
    }
    public string Root { get; }
    public string Library { get; }
    public string Inbox { get; }
    public string Work { get; }
    public ComicLibraryBinding Binding { get; }
    public IDbContextFactory<MediaDesktopDbContext> Factory { get; }
    public EfComicReadingStore Store() => new(Factory, Binding);
    public static async Task<ComicStoreFixture> CreateAsync(CancellationToken token)
    {
        var fixture = new ComicStoreFixture(ComicFixtures.DirectoryPath());
        await using MediaDesktopDbContext context = await fixture.Factory.CreateDbContextAsync(token);
        await context.Database.MigrateAsync(token);
        await new EfDirectorySettingsStore(fixture.Factory).SaveAsync(new(fixture.Inbox, fixture.Library, fixture.Work), token);
        return fixture;
    }

    public async Task<(Guid AssetId, Guid OperationId)> PublishAsync(string filename,
        (string Path, string Sha, long Length) archive, CancellationToken token, Guid? replaceAssetId = null)
    {
        string target = Path.Combine(Library, filename);
        Guid operationId = Guid.NewGuid(), inboxId = Guid.NewGuid();
        MediaAssetRow? old = null;
        string? backupRelative = null;
        await using (MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token))
        {
            if (replaceAssetId is Guid id)
            {
                old = await context.MediaAssets.AsNoTracking().SingleAsync(asset => asset.Id == id, token);
                backupRelative = "backup-" + operationId.ToString("N") + ".cbz";
                File.Move(target, Path.Combine(Work, backupRelative), overwrite: false);
            }
            await using (var input = new FileStream(archive.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(output, token);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var inbox = new InboxItemRow { Id = inboxId, State = InboxItemState.ReadyToTag, MediaKind = MediaKind.Comic,
                ActualFilename = filename, GroupingRule = "fixture.cbz", CreatedAtUtc = now, UpdatedAtUtc = now };
            context.InboxItems.Add(inbox);
            var operation = new IngestOperationRow
            {
                Id = operationId, InboxItemId = inboxId, InboxItem = inbox, ActiveInboxItemId = inboxId,
                Stage = IngestOperationStage.FileCommitted, Disposition = old is null ? IngestDisposition.Create : IngestDisposition.ReplaceRegistered,
                SourcePath = Path.Combine(Inbox, "already-cleaned-" + filename), SourceSize = archive.Length,
                SourceSha256 = archive.Sha, SourceLastWriteTimeUtc = now, TargetFilename = filename,
                MetadataSnapshotJson = JsonSerializer.Serialize(new { DisplayName = filename, AuthorIds = Array.Empty<Guid>(),
                    SeriesId = (Guid?)null, TagIds = Array.Empty<Guid>(), MetadataVersion = 0L }),
                ReplacementAssetId = old?.Id, ReplacementAssetMetadataVersion = old?.MetadataVersion,
                ExpectedTargetRelativePath = old?.RelativePath, ExpectedTargetSize = old?.Size, ExpectedTargetSha256 = old?.Sha256,
                BackupState = old is null ? IngestBackupState.NotRequired : IngestBackupState.Created,
                BackupRelativePath = backupRelative, BackupSize = old?.Size, BackupSha256 = old?.Sha256,
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            context.IngestOperations.Add(operation);
            await context.SaveChangesAsync(token);
        }
        var ingest = new EfIngestStore(Factory, new CbzArchiveReader());
        Guid assetId = await ingest.CommitAssetAsync(operationId, new(target, filename, archive.Length, archive.Sha), token);
        return (assetId, operationId);
    }

    private sealed class FactoryImpl(DbContextOptions<MediaDesktopDbContext> options) : IDbContextFactory<MediaDesktopDbContext>
    { public MediaDesktopDbContext CreateDbContext() => new(options); }
}
