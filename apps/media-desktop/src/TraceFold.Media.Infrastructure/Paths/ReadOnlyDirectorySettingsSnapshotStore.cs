using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Paths;

/// <summary>
/// Business-read-only settings projection for observation surfaces. Missing
/// databases fail to open and are not created; this store exposes no save path.
/// SQLite may still perform sidecar/lock bookkeeping for WAL databases.
/// </summary>
internal sealed class ReadOnlyDirectorySettingsSnapshotStore(
    IReadOnlyDiagnosticDbContextFactory contextFactory)
    : IDirectorySettingsStore
{
    public async Task<LibraryFolders?> LoadAsync(
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        AppSettingsRow? row = await context.AppSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == 1,
                cancellationToken);
        return row is null
            ? null
            : new LibraryFolders(
                row.InboxDirectory,
                row.LibraryDirectory,
                row.WorkDirectory);
    }

    public Task SaveAsync(
        LibraryFolders folders,
        CancellationToken cancellationToken) =>
        Task.FromException(
            new InvalidOperationException(
                "storage_usage.settings_read_only"));
}
