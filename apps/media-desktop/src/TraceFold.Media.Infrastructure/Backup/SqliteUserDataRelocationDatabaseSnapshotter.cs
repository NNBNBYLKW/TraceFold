using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class SqliteUserDataRelocationDatabaseSnapshotter(
    SqliteStagedBackupValidator validator)
    : IUserDataRelocationDatabaseSnapshotter
{
    private readonly SqliteStagedBackupValidator _validator =
        validator ?? throw new ArgumentNullException(nameof(validator));

    public async Task<ManagedSpaceRelocationDatabaseFacts> CaptureAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        CancellationToken cancellationToken)
    {
        RequireMaintenanceTarget(maintenanceUse, target);
        maintenanceUse.EnsureActive();

        string sourceDatabase = Path.GetFullPath(
            target.SourceDatabasePath);
        string destinationDatabase = Path.GetFullPath(
            target.OwnedStagedDatabasePath);
        RequireSourceAndDestination(target, sourceDatabase, destinationDatabase);
        if (!File.Exists(sourceDatabase))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.source_missing",
                "The admitted source database does not exist.");
        }

        (long sourceLengthBefore, string sourceSha256Before) =
            await DatabaseIdentityAsync(
                sourceDatabase,
                cancellationToken);
        RequireNoDestination(destinationDatabase);
        string? parent = Path.GetDirectoryName(destinationDatabase);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.target_parent_missing",
                "The maintenance target database parent does not exist.");
        }

        await SqliteDatabaseBackupEngine.CaptureAsync(
            sourceDatabase,
            destinationDatabase,
            cancellationToken);
        RequireNoSidecars(destinationDatabase);
        maintenanceUse.EnsureActive();

        StagedBackupValidation validation =
            await _validator.ValidateAsync(
                destinationDatabase,
                cancellationToken);
        RequireNoSidecars(destinationDatabase);
        maintenanceUse.EnsureActive();

        (long sourceLengthAfter, string sourceSha256After) =
            await DatabaseIdentityAsync(
                sourceDatabase,
                cancellationToken);
        if (sourceLengthBefore != sourceLengthAfter
            || !StringComparer.OrdinalIgnoreCase.Equals(
                sourceSha256Before,
                sourceSha256After))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.source_changed",
                "The source database changed during the quiet snapshot.");
        }

        (long snapshotLength, string snapshotSha256) =
            await DatabaseIdentityAsync(
            destinationDatabase,
            cancellationToken);
        return new ManagedSpaceRelocationDatabaseFacts(
            snapshotLength,
            snapshotSha256,
            snapshotLength,
            snapshotSha256,
            validation.AppliedMigrations);
    }

    public async Task<ManagedSpaceRelocationDatabaseFacts> ObserveFinalAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        ManagedSpaceRelocationDatabaseFacts sourceSnapshot,
        CancellationToken cancellationToken)
    {
        RequireMaintenanceTarget(maintenanceUse, target);
        ArgumentNullException.ThrowIfNull(sourceSnapshot);
        sourceSnapshot.Validate();
        maintenanceUse.EnsureActive();

        string databasePath = Path.GetFullPath(
            target.OwnedStagedDatabasePath);
        if (!File.Exists(databasePath))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.target_missing",
                "The staged relocation database does not exist.");
        }

        RequireNoSidecars(databasePath);
        StagedBackupValidation validation =
            await _validator.ValidateAsync(
                databasePath,
                cancellationToken);
        RequireNoSidecars(databasePath);
        await RequireKnownCurrentMigrationsAsync(
            databasePath,
            cancellationToken);
        (long targetLength, string targetSha256) =
            await DatabaseIdentityAsync(
                databasePath,
                cancellationToken);
        maintenanceUse.EnsureActive();
        return new ManagedSpaceRelocationDatabaseFacts(
            sourceSnapshot.SourceDatabaseLength,
            sourceSnapshot.SourceDatabaseSha256,
            targetLength,
            targetSha256,
            validation.AppliedMigrations);
    }

    private static void RequireMaintenanceTarget(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target)
    {
        ArgumentNullException.ThrowIfNull(maintenanceUse);
        ArgumentNullException.ThrowIfNull(target);
        maintenanceUse.EnsureActive();
        if (maintenanceUse.MigrationId == Guid.Empty
            || maintenanceUse.MigrationId != target.MigrationId
            || !target.SpaceId.IsAssigned
            || target.SourceContext.SpaceId != target.SpaceId
            || target.TargetContext.SpaceId != target.SpaceId
            || target.SourceContext.DataRoot.Identity
                == target.TargetContext.DataRoot.Identity
            || !Path.IsPathFullyQualified(target.SourceDatabasePath)
            || !Path.IsPathFullyQualified(target.OwnedStagedDatabasePath))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.capability_invalid");
        }
    }

    private static void RequireSourceAndDestination(
        IManagedSpaceRelocationTarget target,
        string sourceDatabase,
        string destinationDatabase)
    {
        string expectedSource = Path.GetFullPath(
            Path.Combine(
                target.SourceContext.DataRoot.CanonicalPath,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)));
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                sourceDatabase,
                expectedSource)
            || !UserDataBackupOwnedPathPolicy.IsWithin(
                target.TargetContext.DataRoot.CanonicalPath,
                destinationDatabase))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.path_invalid");
        }
    }

    private static void RequireNoDestination(string databasePath)
    {
        if (File.Exists(databasePath)
            || Directory.Exists(databasePath))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.destination_exists",
                "The maintenance target database already exists.");
        }

        RequireNoSidecars(databasePath);
    }

    private static void RequireNoSidecars(string databasePath)
    {
        if (File.Exists(databasePath + "-wal")
            || File.Exists(databasePath + "-shm")
            || File.Exists(databasePath + "-journal"))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.destination_exists",
                "A maintenance target database sidecar already exists.");
        }
    }

    private static async Task<(long Length, string Sha256)>
        DatabaseIdentityAsync(
            string databasePath,
            CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous
                | FileOptions.SequentialScan
        };
        await using FileStream stream = new(databasePath, options);
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return (stream.Length, Convert.ToHexString(hash));
    }

    private static async Task RequireKnownCurrentMigrationsAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);
        string[] available = [.. context.Database.GetMigrations()];
        string[] applied =
            [.. await context.Database.GetAppliedMigrationsAsync(
                cancellationToken)];
        if (available.Length == 0
            || !available.ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(applied))
        {
            throw new UserDataBackupException(
                "relocation.snapshot.migrations_unknown",
                "The final staged database is not at the exact known migration set.");
        }
    }
}
