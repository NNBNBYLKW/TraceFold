using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;

namespace TraceFold.Media.Infrastructure.Backup;

/// <summary>
/// The single SQLite online-backup primitive shared by D1 and D2. Callers must
/// provide their own writer-drain/maintenance fence; this engine cannot infer
/// that external source writes are stopped.
/// </summary>
internal static class SqliteDatabaseBackupEngine
{
    public static async Task CaptureAsync(
        string sourceDatabase,
        string destinationDatabase,
        CancellationToken cancellationToken,
        SqliteOpenMode sourceMode = SqliteOpenMode.ReadWrite)
    {
        await using var source = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourceDatabase,
                Mode = sourceMode,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString());
        await using var destination = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = destinationDatabase,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString());
        await source.OpenAsync(cancellationToken);
        await destination.OpenAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        source.BackupDatabase(destination);
        cancellationToken.ThrowIfCancellationRequested();
        await destination.CloseAsync();

        await using var normalization = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = destinationDatabase,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString());
        await normalization.OpenAsync(cancellationToken);
        await using var command = normalization.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = DELETE";
        object? journalMode =
            await command.ExecuteScalarAsync(cancellationToken);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Convert.ToString(
                    journalMode,
                    System.Globalization.CultureInfo.InvariantCulture),
                "delete"))
        {
            throw new UserDataBackupException(
                "backup.staged_journal_mode",
                "The staged database could not be normalized to standalone mode.");
        }
    }
}
