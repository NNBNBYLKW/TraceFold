using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class SqliteUserDataRelocationRecoveryDatabaseVerifier(
    SqliteStagedBackupValidator validator,
    IUserDataRestorePathRebaser pathRebaser)
    : IUserDataRelocationRecoveryDatabaseVerifier
{
    private readonly SqliteStagedBackupValidator _validator =
        validator ?? throw new ArgumentNullException(nameof(validator));
    private readonly IUserDataRestorePathRebaser _pathRebaser =
        pathRebaser ?? throw new ArgumentNullException(nameof(pathRebaser));

    public async Task<UserDataRelocationRecoverySourceSnapshotEvidence>
        VerifySourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data,
            long expectedLength,
            string expectedSha256,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recoveryUse);
        ArgumentNullException.ThrowIfNull(data);
        if (expectedLength < 0)
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }
        if (!IsSha256(expectedSha256))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }
        recoveryUse.EnsureActive();
        if (recoveryUse.MigrationId != data.MigrationId
            || recoveryUse.RecoveryEpoch != data.RecoveryEpoch
            || data.Ownership != ManagedSpaceMaintenanceOwnership.Old
            || data.Checkpoint
                != ManagedSpaceRelocationCheckpoint.SnapshotFixed
            || !data.SourceHostClosed
            || data.OwnedTargetDatabasePath is not null)
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        string sourceDatabase = RequireFullyQualifiedPath(
            data.SourceMainDatabasePath);
        string sourceRoot = RequireFullyQualifiedPath(
            data.SourceContext.DataRoot.CanonicalPath);
        string expectedSource = Path.GetFullPath(
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)));
        string snapshotDatabase = RequireFullyQualifiedPath(
            data.OwnedSourceSnapshotPath);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                sourceDatabase,
                expectedSource)
            || StringComparer.OrdinalIgnoreCase.Equals(
                sourceDatabase,
                snapshotDatabase)
            || UserDataBackupOwnedPathPolicy.IsWithin(
                sourceRoot,
                snapshotDatabase))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }
        if (!File.Exists(snapshotDatabase))
        {
            throw Invalid(ManagedSpaceRecoveryErrorCode.IoUnknown);
        }

        RequireRegularFile(snapshotDatabase);
        RequireNoSidecars(snapshotDatabase);
        StagedBackupValidation validation =
            await _validator.ValidateAsync(
                snapshotDatabase,
                cancellationToken);
        RequireNoSidecars(snapshotDatabase);
        recoveryUse.EnsureActive();
        await _pathRebaser.ValidateAsync(
            snapshotDatabase,
            cancellationToken);
        await RequireKnownCurrentMigrationsAsync(
            snapshotDatabase,
            cancellationToken);
        RequireNoSidecars(snapshotDatabase);
        recoveryUse.EnsureActive();
        (long length, string sha256) =
            await IdentityAsync(snapshotDatabase, cancellationToken);
        if (length != expectedLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                sha256,
                expectedSha256))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        recoveryUse.EnsureActive();
        return new(
            length,
            sha256,
            validation.AppliedMigrations);
    }

    public async Task<UserDataRelocationRecoveryTargetResetEvidence>
        ResetTargetFromOwnedSourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data,
            ManagedSpaceRelocationRecoveryFacts expected,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recoveryUse);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(expected);
        expected.Validate();
        recoveryUse.EnsureActive();
        if (recoveryUse.MigrationId != expected.MigrationId
            || recoveryUse.RecoveryEpoch != expected.RecoveryEpoch
            || data.MigrationId != expected.MigrationId
            || data.RecoveryEpoch != expected.RecoveryEpoch
            || expected.Ownership != ManagedSpaceMaintenanceOwnership.Old
            || expected.Checkpoint
                != ManagedSpaceRelocationCheckpoint.SnapshotFixed
            || data.Ownership != ManagedSpaceMaintenanceOwnership.Old
            || data.Checkpoint
                != ManagedSpaceRelocationCheckpoint.SnapshotFixed
            || expected.SourceHostClosed != true
            || !data.SourceHostClosed
            || expected.SourceContext is null
            || expected.TargetContext is null
            || expected.TargetContext.SpaceId
                != expected.SourceContext.SpaceId
            || expected.SourceContext.DataRoot.Identity
                == expected.TargetContext.DataRoot.Identity
            || !EqualContext(data.SourceContext, expected.SourceContext)
            || !EqualContext(data.TargetContext, expected.TargetContext)
            || expected.SourceDatabaseLength is null
            || expected.SourceDatabaseSha256 is null)
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        _ = await VerifySourceSnapshotAsync(
            recoveryUse,
            data,
            expected.SourceDatabaseLength.Value,
            expected.SourceDatabaseSha256,
            cancellationToken);
        string snapshotDatabase = RequireFullyQualifiedPath(
            data.OwnedSourceSnapshotPath);
        string targetRoot = RequireFullyQualifiedPath(
            expected.TargetContext.DataRoot.CanonicalPath);
        string targetDatabase = Path.GetFullPath(Path.Combine(
            targetRoot,
            SpaceDescriptorContract.DatabaseRelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar)));
        if (!UserDataBackupOwnedPathPolicy.IsWithin(
                targetRoot,
                targetDatabase)
            || StringComparer.OrdinalIgnoreCase.Equals(
                targetDatabase,
                snapshotDatabase)
            || data.OwnedTargetDatabasePath is { } exposedTarget
                && !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFullPath(exposedTarget),
                    targetDatabase))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        string? targetParent = Path.GetDirectoryName(targetDatabase);
        if (string.IsNullOrWhiteSpace(targetParent)
            || !Directory.Exists(targetParent)) {
            throw Invalid(ManagedSpaceRecoveryErrorCode.IoUnknown);
        }
        RequireNoSidecars(targetDatabase);

        string recoveryTag =
            expected.MigrationId.ToString("N") + "." +
            expected.RecoveryEpoch.ToString("N");
        string temporaryDatabase = Path.Combine(
            targetParent,
            ".relocation-" + recoveryTag + ".restore.tmp");
        string backupDatabase = Path.Combine(
            targetParent,
            ".relocation-" + recoveryTag + ".partial.backup");
        RequireNoDestination(temporaryDatabase);
        RequireNoDestination(backupDatabase);

        long? previousLength = null;
        string? previousSha256 = null;
        string? previousBackupPath = null;
        try {
            await SqliteDatabaseBackupEngine.CaptureAsync(
                snapshotDatabase,
                temporaryDatabase,
                cancellationToken,
                SqliteOpenMode.ReadOnly);
            RequireNoSidecars(temporaryDatabase);
            StagedBackupValidation validation =
                await _validator.ValidateAsync(
                    temporaryDatabase,
                    cancellationToken);
            RequireNoSidecars(temporaryDatabase);
            recoveryUse.EnsureActive();
            await _pathRebaser.ValidateAsync(
                temporaryDatabase,
                cancellationToken);
            await RequireKnownCurrentMigrationsAsync(
                temporaryDatabase,
                cancellationToken);
            RequireNoSidecars(temporaryDatabase);

            if (File.Exists(targetDatabase)) {
                RequireRegularFile(targetDatabase);
                (previousLength, previousSha256) =
                    await IdentityAsync(
                        targetDatabase,
                        cancellationToken);
                File.Replace(
                    temporaryDatabase,
                    targetDatabase,
                    backupDatabase,
                    ignoreMetadataErrors: true);
                RequireRegularFile(backupDatabase);
                (long retainedLength, string retainedSha256) =
                    await IdentityAsync(
                        backupDatabase,
                        cancellationToken);
                if (retainedLength != previousLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        retainedSha256,
                        previousSha256))
                {
                    throw Invalid(
                        ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
                }
                previousLength = retainedLength;
                previousSha256 = retainedSha256;
                previousBackupPath = backupDatabase;
            } else {
                if (Directory.Exists(targetDatabase)) {
                    throw Invalid(
                        ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
                }
                File.Move(temporaryDatabase, targetDatabase);
            }

            RequireNoSidecars(targetDatabase);
            await _validator.ValidateAsync(
                targetDatabase,
                cancellationToken);
            RequireNoSidecars(targetDatabase);
            await RequireKnownCurrentMigrationsAsync(
                targetDatabase,
                cancellationToken);
            recoveryUse.EnsureActive();
            (long length, string sha256) =
                await IdentityAsync(targetDatabase, cancellationToken);
            return new(
                length,
                sha256,
                validation.AppliedMigrations,
                previousBackupPath,
                previousLength,
                previousSha256);
        } catch (UserDataRelocationDatabaseException) {
            throw;
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or SqliteException) {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.IoUnknown,
                exception);
        }
    }

    public async Task<UserDataRelocationRecoverySourceSnapshotEvidence>
        CaptureSourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recoveryUse);
        ArgumentNullException.ThrowIfNull(data);
        recoveryUse.EnsureActive();
        if (recoveryUse.MigrationId != data.MigrationId
            || recoveryUse.RecoveryEpoch != data.RecoveryEpoch
            || data.Ownership != ManagedSpaceMaintenanceOwnership.Old
            || !data.SourceHostClosed
            || data.Checkpoint is not (
                ManagedSpaceRelocationCheckpoint.SourceDrained
                or ManagedSpaceRelocationCheckpoint.TargetCreated))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        string sourceDatabase = RequireFullyQualifiedPath(
            data.SourceMainDatabasePath);
        string sourceRoot = RequireFullyQualifiedPath(
            data.SourceContext.DataRoot.CanonicalPath);
        string expectedSource = Path.GetFullPath(
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)));
        string snapshotDatabase = RequireFullyQualifiedPath(
            data.OwnedSourceSnapshotPath);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                sourceDatabase,
                expectedSource)
            || StringComparer.OrdinalIgnoreCase.Equals(
                sourceDatabase,
                snapshotDatabase)
            || UserDataBackupOwnedPathPolicy.IsWithin(
                sourceRoot,
                snapshotDatabase))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }
        if (!File.Exists(sourceDatabase))
        {
            throw Invalid(ManagedSpaceRecoveryErrorCode.IoUnknown);
        }
        RequireNoSidecars(sourceDatabase);
        RequireNoDestination(snapshotDatabase);
        string? destinationParent =
            Path.GetDirectoryName(snapshotDatabase);
        if (string.IsNullOrWhiteSpace(destinationParent)
            || !Directory.Exists(destinationParent))
        {
            throw Invalid(ManagedSpaceRecoveryErrorCode.IoUnknown);
        }

        (long sourceLengthBefore, string sourceSha256Before) =
            await IdentityAsync(sourceDatabase, cancellationToken);
        await SqliteDatabaseBackupEngine.CaptureAsync(
            sourceDatabase,
            snapshotDatabase,
            cancellationToken,
            SqliteOpenMode.ReadOnly);
        RequireNoSidecars(snapshotDatabase);
        recoveryUse.EnsureActive();
        StagedBackupValidation validation =
            await _validator.ValidateAsync(
                snapshotDatabase,
                cancellationToken);
        RequireNoSidecars(snapshotDatabase);
        recoveryUse.EnsureActive();
        await _pathRebaser.ValidateAsync(
            snapshotDatabase,
            cancellationToken);
        await RequireKnownCurrentMigrationsAsync(
            snapshotDatabase,
            cancellationToken);
        RequireNoSidecars(snapshotDatabase);
        recoveryUse.EnsureActive();
        (long sourceLengthAfter, string sourceSha256After) =
            await IdentityAsync(sourceDatabase, cancellationToken);
        if (sourceLengthBefore != sourceLengthAfter
            || !StringComparer.OrdinalIgnoreCase.Equals(
                sourceSha256Before,
                sourceSha256After))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }
        recoveryUse.EnsureActive();
        (long snapshotLength, string snapshotSha256) =
            await IdentityAsync(snapshotDatabase, cancellationToken);
        return new(
            snapshotLength,
            snapshotSha256,
            validation.AppliedMigrations);
    }

    public async Task<UserDataRelocationRecoveryDatabaseEvidence> VerifyAsync(
        IManagedSpaceRecoveryUse recoveryUse,
        IManagedSpaceRelocationRecoveryData data,
        ManagedSpaceRelocationRecoveryFacts expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recoveryUse);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(expected);
        expected.Validate();
        recoveryUse.EnsureActive();
        if (recoveryUse.MigrationId != expected.MigrationId
            || recoveryUse.RecoveryEpoch != expected.RecoveryEpoch
            || data.MigrationId != expected.MigrationId
            || data.RecoveryEpoch != expected.RecoveryEpoch
            || data.Ownership != expected.Ownership
            || data.Checkpoint != expected.Checkpoint
            || data.SourceHostClosed != (expected.SourceHostClosed == true)
            || data.SourceContext.DataRoot.Identity
                != expected.SourceContext?.DataRoot.Identity
            || !EqualContext(data.TargetContext, expected.TargetContext))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.IdentityMismatch);
        }

        bool sourceRequired = expected.RequiresOwnedSourceSnapshot;
        bool targetRequired = expected.RequiresOwnedTargetDatabase;
        if (sourceRequired
                && (data.OwnedSourceSnapshotPath is null
                    || expected.SourceDatabaseLength is null
                    || expected.SourceDatabaseSha256 is null)
            || targetRequired
                && (data.OwnedTargetDatabasePath is null
                    || expected.TargetDatabaseLength is null
                    || expected.TargetDatabaseSha256 is null)
            || !sourceRequired
                && (data.OwnedSourceSnapshotPath is not null
                    || expected.SourceDatabaseLength is not null
                    || expected.SourceDatabaseSha256 is not null)
            || !targetRequired
                && (data.OwnedTargetDatabasePath is not null
                    || expected.TargetDatabaseLength is not null
                    || expected.TargetDatabaseSha256 is not null)
            || !sourceRequired
                && !targetRequired
                && expected.AppliedMigrations.Count != 0)
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        (long? sourceLength, string? sourceSha256, string[]? sourceMigrations) =
            await VerifyOptionalDatabaseAsync(
                sourceRequired ? data.OwnedSourceSnapshotPath : null,
                sourceRequired ? expected.SourceDatabaseLength : null,
                sourceRequired ? expected.SourceDatabaseSha256 : null,
                recoveryUse,
                cancellationToken);
        (long? targetLength, string? targetSha256, string[]? targetMigrations) =
            await VerifyOptionalDatabaseAsync(
                targetRequired ? data.OwnedTargetDatabasePath : null,
                targetRequired ? expected.TargetDatabaseLength : null,
                targetRequired ? expected.TargetDatabaseSha256 : null,
                recoveryUse,
                cancellationToken);

        string[] applied = targetMigrations
            ?? sourceMigrations
            ?? [];
        if (applied.Length > 0
            && !applied.SequenceEqual(
                expected.AppliedMigrations,
                StringComparer.Ordinal))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }
        if (sourceMigrations is not null
            && targetMigrations is not null
            && !sourceMigrations.SequenceEqual(
                targetMigrations,
                StringComparer.Ordinal))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        if (expected.TransferFacts is { } transfer)
        {
            if (sourceRequired
                    && (sourceLength != transfer.SourceDatabaseLength
                        || !StringComparer.OrdinalIgnoreCase.Equals(
                            sourceSha256,
                            transfer.SourceDatabaseSha256))
                || targetRequired
                    && (targetLength != transfer.TargetDatabaseLength
                        || !StringComparer.OrdinalIgnoreCase.Equals(
                            targetSha256,
                            transfer.TargetDatabaseSha256))
                || applied.Length > 0
                    && !applied.SequenceEqual(
                        transfer.AppliedMigrations,
                        StringComparer.Ordinal))
            {
                throw Invalid(
                    ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
            }
        }

        recoveryUse.EnsureActive();
        return new UserDataRelocationRecoveryDatabaseEvidence(
            sourceLength,
            sourceSha256,
            targetLength,
            targetSha256,
            applied);
    }

    private async Task<(long? Length, string? Sha256, string[]? Migrations)>
        VerifyOptionalDatabaseAsync(
            string? path,
            long? expectedLength,
            string? expectedSha256,
            IManagedSpaceRecoveryUse recoveryUse,
            CancellationToken cancellationToken)
    {
        if (expectedSha256 is null)
        {
            if (expectedLength is not null || path is not null)
            {
                throw Invalid(
                    ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
            }

            return (null, null, null);
        }

        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path)
            || !File.Exists(path))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.IoUnknown);
        }

        RequireNoSidecars(path);
        await _validator.ValidateAsync(path, cancellationToken);
        await _pathRebaser.ValidateAsync(path, cancellationToken);
        await RequireKnownCurrentMigrationsAsync(
            path,
            cancellationToken);
        RequireNoSidecars(path);
        recoveryUse.EnsureActive();
        (long length, string sha256) = await IdentityAsync(
            path,
            cancellationToken);
        if (expectedLength != length
            || !StringComparer.OrdinalIgnoreCase.Equals(
                expectedSha256,
                sha256))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        return (
            length,
            sha256,
            await ReadAppliedMigrationsAsync(path, cancellationToken));
    }

    private static bool EqualContext(
        SpaceContext? first,
        SpaceContext? second) =>
        first is null
            ? second is null
            : second is not null
                && first.SpaceId == second.SpaceId
                && first.DataRoot.Identity == second.DataRoot.Identity
                && StringComparer.OrdinalIgnoreCase.Equals(
                    first.DataRoot.CanonicalPath,
                    second.DataRoot.CanonicalPath)
                && StringComparer.OrdinalIgnoreCase.Equals(
                    first.DescriptorSha256,
                    second.DescriptorSha256);

    private static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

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
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.MigrationsUnknown,
                "Recovery database migrations are not the exact known set.");
        }
    }

    private static async Task<string[]> ReadAppliedMigrationsAsync(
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
        return
        [
            .. await context.Database.GetAppliedMigrationsAsync(
                cancellationToken)
        ];
    }

    private static async Task<(long Length, string Sha256)> IdentityAsync(
        string path,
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
        await using FileStream stream = new(path, options);
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return (stream.Length, Convert.ToHexString(hash));
    }

    private static void RequireNoSidecars(string path)
    {
        if (File.Exists(path + "-wal")
            || File.Exists(path + "-shm")
            || File.Exists(path + "-journal"))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.IoUnknown);
        }
    }

    private static void RequireNoDestination(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        RequireNoSidecars(path);
    }

    private static void RequireRegularFile(string path)
    {
        FileAttributes attributes;
        try {
            attributes = File.GetAttributes(path);
        } catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException) {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.IoUnknown,
                exception);
        }
        if ((attributes & (FileAttributes.Directory
                | FileAttributes.ReparsePoint)) != 0) {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.IoUnknown);
        }
    }

    private static string RequireFullyQualifiedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw Invalid(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        return Path.GetFullPath(path);
    }

    private static UserDataRelocationDatabaseException Invalid(
        string code,
        Exception? innerException = null) =>
        new(
            code,
            "Recovery database evidence could not be verified.",
            innerException: innerException);
}
