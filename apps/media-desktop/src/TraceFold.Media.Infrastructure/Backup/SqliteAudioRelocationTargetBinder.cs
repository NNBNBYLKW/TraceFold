using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;

namespace TraceFold.Media.Infrastructure.Backup;

/// <summary>
/// Re-encodes only verified Audio queue/progress metadata under a maintenance
/// target. The exact old root identity, DB and library paths must match the
/// verified source context before the pure metadata remap is allowed.
/// </summary>
public sealed class SqliteAudioRelocationTargetBinder
    : IAudioRelocationTargetBinder
{
    public async Task<AudioRelocationTargetBindingResult>
        RebindIfPresentAsync(
            IManagedSpaceMaintenanceUse maintenanceUse,
            IManagedSpaceRelocationTarget target,
            CancellationToken cancellationToken)
    {
        RequireMaintenanceTarget(maintenanceUse, target);
        maintenanceUse.EnsureActive();

        string databasePath = Path.GetFullPath(
            target.OwnedStagedDatabasePath);
        if (!File.Exists(databasePath))
        {
            throw new AudioException(AudioErrorCode.ContextMismatch);
        }

        AudioSpaceBinding sourceBinding = SourceBinding(target);
        AudioSpaceBinding targetBinding = TargetBinding(target);
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        maintenanceUse.EnsureActive();
        await using SqliteTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken)
                as SqliteTransaction
            ?? throw new AudioException(AudioErrorCode.ContextMismatch);

        if (!await TableExistsAsync(
                connection,
                transaction,
                cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            maintenanceUse.EnsureActive();
            return new AudioRelocationTargetBindingResult(
                AudioRelocationTargetBindingState.NoState,
                PreviousRevision: null,
                CommittedRevision: null,
                BlockedEntryCount: 0);
        }

        long revision;
        string payload;
        await using (SqliteCommand read = Command(
            connection,
            transaction,
            """
            SELECT revision,
                   typeof(payload_json),
                   length(CAST(payload_json AS BLOB)),
                   payload_json
            FROM audio_session_state
            WHERE id = 1
            """))
        await using (SqliteDataReader reader =
            await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.DisposeAsync();
                await transaction.CommitAsync(cancellationToken);
                maintenanceUse.EnsureActive();
                return new AudioRelocationTargetBindingResult(
                    AudioRelocationTargetBindingState.NoState,
                    PreviousRevision: null,
                    CommittedRevision: null,
                    BlockedEntryCount: 0);
            }

            revision = reader.GetInt64(0);
            if (revision <= 0
                || revision == long.MaxValue
                || reader.IsDBNull(3)
                || !StringComparer.Ordinal.Equals(
                    reader.GetString(1),
                    "text")
                || reader.GetInt64(2) < 0
                || reader.GetInt64(2)
                    > AudioStateCodec.MaximumPayloadBytes)
            {
                await reader.DisposeAsync();
                await transaction.CommitAsync(cancellationToken);
                maintenanceUse.EnsureActive();
                return new AudioRelocationTargetBindingResult(
                    AudioRelocationTargetBindingState.PreservedUnknown,
                    PreviousRevision: revision > 0 ? revision : null,
                    CommittedRevision: null,
                    BlockedEntryCount: 0);
            }

            payload = reader.GetString(3);
        }

        AudioPersistentSnapshot original;
        try
        {
            original = AudioStateCodec.DecodeMetadata(payload);
        }
        catch (AudioException)
        {
            await transaction.CommitAsync(cancellationToken);
            maintenanceUse.EnsureActive();
            return new AudioRelocationTargetBindingResult(
                AudioRelocationTargetBindingState.PreservedUnknown,
                PreviousRevision: revision,
                CommittedRevision: null,
                BlockedEntryCount: 0);
        }

        AudioPersistentSpaceKey targetKey =
            AudioPersistentSpaceKey.FromBinding(targetBinding);
        if (original.Space == targetKey
            && target.SourceContext.DataRoot.Identity
                != target.TargetContext.DataRoot.Identity)
        {
            await transaction.CommitAsync(cancellationToken);
            maintenanceUse.EnsureActive();
            return new AudioRelocationTargetBindingResult(
                AudioRelocationTargetBindingState.AlreadyBound,
                PreviousRevision: revision,
                CommittedRevision: revision,
                BlockedEntryCount: original.BlockedEntries?.Count ?? 0);
        }

        AudioPersistentSpaceKey sourceKey =
            AudioPersistentSpaceKey.FromBinding(sourceBinding);
        if (original.Space != sourceKey)
        {
            throw new AudioException(AudioErrorCode.ContextMismatch);
        }

        IReadOnlyDictionary<Guid, AudioSourceVersion> restoredAssets =
            await ReadTargetAssetsAsync(
                connection,
                transaction,
                original,
                cancellationToken);
        AudioRestoreRebindResult rebound = AudioRestoreMetadata.Rebind(
            original,
            targetBinding,
            restoredAssets);
        string reboundPayload = AudioStateCodec.Encode(
            rebound.Snapshot,
            targetBinding);
        maintenanceUse.EnsureActive();

        await using SqliteCommand update = Command(
            connection,
            transaction,
            """
            UPDATE audio_session_state
            SET revision = $next,
                payload_json = $payload,
                updated_at_utc = $now
            WHERE id = 1 AND revision = $expected
            """);
        long nextRevision = checked(revision + 1);
        update.Parameters.AddWithValue("$next", nextRevision);
        update.Parameters.AddWithValue("$payload", reboundPayload);
        update.Parameters.AddWithValue(
            "$now",
            DateTimeOffset.UtcNow.ToString("O"));
        update.Parameters.AddWithValue("$expected", revision);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new AudioException(
                AudioErrorCode.PersistenceConflict);
        }

        await transaction.CommitAsync(cancellationToken);
        maintenanceUse.EnsureActive();
        return new AudioRelocationTargetBindingResult(
            AudioRelocationTargetBindingState.Rebound,
            PreviousRevision: revision,
            CommittedRevision: nextRevision,
            BlockedEntryCount: rebound.BlockedEntryIds.Count);
    }

    private static AudioSpaceBinding SourceBinding(
        IManagedSpaceRelocationTarget target)
    {
        string sourceRoot = target.SourceContext.DataRoot.CanonicalPath;
        return new AudioSpaceBinding(
            MaintenanceSession(target.MigrationId, target.SpaceId),
            target.SourceContext.DataRoot.Identity,
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)),
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.LibraryDirectory));
    }

    private static AudioSpaceBinding TargetBinding(
        IManagedSpaceRelocationTarget target)
    {
        string targetRoot = target.TargetContext.DataRoot.CanonicalPath;
        return new AudioSpaceBinding(
            MaintenanceSession(target.MigrationId, target.SpaceId),
            target.TargetContext.DataRoot.Identity,
            target.OwnedStagedDatabasePath,
            Path.Combine(
                targetRoot,
                SpaceDescriptorContract.LibraryDirectory));
    }

    private static WriterSessionReference MaintenanceSession(
        Guid migrationId,
        SpaceId spaceId) =>
        WriterSessionReference.ForManaged(
            spaceId,
            processEpoch: migrationId,
            leaseId: migrationId);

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
            || !Path.IsPathFullyQualified(
                target.SourceDatabasePath)
            || target.SourceContext.DataRoot.Identity
                == target.TargetContext.DataRoot.Identity
            || !Path.IsPathFullyQualified(
                target.OwnedStagedDatabasePath))
        {
            throw new AudioException(AudioErrorCode.ContextMismatch);
        }
    }

    private static async Task<IReadOnlyDictionary<Guid, AudioSourceVersion>>
        ReadTargetAssetsAsync(
            SqliteConnection connection,
            SqliteTransaction transaction,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
    {
        Guid[] assetIds = snapshot.Entries
            .Select(entry => entry.Asset.AssetId)
            .Distinct()
            .ToArray();
        if (assetIds.Length == 0)
        {
            return new Dictionary<Guid, AudioSourceVersion>();
        }

        string[] parameterNames = Enumerable.Range(0, assetIds.Length)
            .Select(index => "$asset" + index)
            .ToArray();
        await using SqliteCommand command = Command(
            connection,
            transaction,
            $"""
            SELECT id, media_kind, metadata_version, sha256, size
            FROM media_assets
            WHERE id IN ({string.Join(", ", parameterNames)})
            """);
        for (int index = 0; index < assetIds.Length; index++)
        {
            command.Parameters.AddWithValue(
                parameterNames[index],
                assetIds[index]);
        }

        var result = new Dictionary<Guid, AudioSourceVersion>();
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.GetString(1).Equals(
                    nameof(MediaKind.Audio),
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                Guid id = Guid.Parse(reader.GetString(0));
                result[id] = new AudioSourceVersion(
                    id,
                    reader.GetInt64(2),
                    reader.GetString(3),
                    reader.GetInt64(4));
            }
            catch (Exception error) when (
                error is FormatException
                    or AudioException
                    or InvalidOperationException)
            {
                // A malformed row cannot authorize resume. The queue entry is
                // retained and marked Blocked by the pure metadata remap.
            }
        }

        return result;
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            """
            SELECT 1
            FROM sqlite_master
            WHERE type = 'table' AND name = 'audio_session_state'
            """);
        return await command.ExecuteScalarAsync(cancellationToken)
            is not null;
    }

    private static SqliteCommand Command(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string text)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        return command;
    }
}
