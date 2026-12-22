using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;

namespace TraceFold.Media.Infrastructure.Backup;

/// <summary>
/// Trusted pre-ready restore step. The caller must pass the exact live
/// creator-returned initializer lease and the target database path it produced;
/// Context/Reference alone or a restore DTO is not an independent grant. No
/// persisted source key is treated as a grant.
/// </summary>
internal static class AudioRestoreTargetRebinder
{
    public static async Task RebindIfPresentAsync(
        IRootClaimLease lease,
        string databasePath,
        string? expectedSourceSpaceId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (string.IsNullOrWhiteSpace(databasePath)
            || !Path.IsPathFullyQualified(databasePath)
            || !File.Exists(databasePath))
        {
            throw new InvalidOperationException(
                "restore.audio_target_database_missing");
        }

        string targetRoot = lease.Context.DataRoot.CanonicalPath;
        string libraryRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.Combine(
                targetRoot,
                SpaceDescriptorContract.LibraryDirectory)));
        var target = new AudioSpaceBinding(
            WriterSessionReference.ForManaged(
                lease.Context.SpaceId,
                lease.Reference.ProcessEpoch,
                lease.Reference.ClaimId),
            lease.Context.DataRoot.Identity,
            databasePath,
            libraryRoot);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using SqliteTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken)
                as SqliteTransaction
            ?? throw new InvalidOperationException(
                "restore.audio_rebind_transaction_unavailable");

        if (!await TableExistsAsync(connection, transaction, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return;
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
                return;
            }

            revision = reader.GetInt64(0);
            if (revision <= 0 || revision == long.MaxValue
                || reader.IsDBNull(3))
            {
                await reader.DisposeAsync();
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            string storageType = reader.GetString(1);
            long payloadBytes = reader.GetInt64(2);
            if (!StringComparer.Ordinal.Equals(storageType, "text")
                || payloadBytes < 0
                || payloadBytes > AudioStateCodec.MaximumPayloadBytes)
            {
                await reader.DisposeAsync();
                await transaction.CommitAsync(cancellationToken);
                return;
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
            // Preserve raw unknown metadata. Normal load remains fail-closed
            // and will report that target-key mapping is required.
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        if (!SourceProvenanceMatches(original, expectedSourceSpaceId))
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        IReadOnlyDictionary<Guid, AudioSourceVersion> restoredAssets =
            await ReadTargetAssetsAsync(
                connection,
                transaction,
                original,
                cancellationToken);
        AudioRestoreRebindResult rebound = AudioRestoreMetadata.Rebind(
            original,
            target,
            restoredAssets);
        string reboundPayload = AudioStateCodec.Encode(
            rebound.Snapshot,
            target);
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
        update.Parameters.AddWithValue("$next", checked(revision + 1));
        update.Parameters.AddWithValue("$payload", reboundPayload);
        update.Parameters.AddWithValue(
            "$now",
            DateTimeOffset.UtcNow.ToString("O"));
        update.Parameters.AddWithValue("$expected", revision);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new AudioException(
                "audio.restore_rebind_conflict");
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static bool SourceProvenanceMatches(
        AudioPersistentSnapshot snapshot,
        string? expectedSourceSpaceId)
    {
        if (string.IsNullOrWhiteSpace(expectedSourceSpaceId))
        {
            return snapshot.Space.Kind == WriterOwnerKind.Legacy;
        }

        return snapshot.Space.Kind == WriterOwnerKind.Managed
            && snapshot.Space.ManagedSpaceId is Guid id
            && Guid.TryParse(expectedSourceSpaceId, out Guid expectedId)
            && id == expectedId;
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
            string kind = reader.GetString(1);
            if (!kind.Equals(
                    nameof(MediaKind.Audio),
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                Guid id = Guid.Parse(reader.GetString(0));
                long metadataVersion = reader.GetInt64(2);
                string sha256 = reader.GetString(3);
                long length = reader.GetInt64(4);
                result[id] = new AudioSourceVersion(
                    id,
                    metadataVersion,
                    sha256,
                    length);
            }
            catch (Exception error) when (
                error is FormatException
                    or AudioException
                    or InvalidOperationException)
            {
                // A malformed target row cannot authorize resume. Its queue
                // entry remains historical metadata and becomes Blocked.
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
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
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
