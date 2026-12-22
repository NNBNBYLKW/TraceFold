using System.Data.Common;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Audio;

/// <summary>Actual selected-host factory; never accepts a caller path, key or binding as authority.</summary>
public sealed class AudioQueueProgressStoreFactory(IAudioSourceAccessFactory sourceFactory) : IAudioQueueProgressStoreFactory
{
    private readonly AudioSourceAccessFactory _host = sourceFactory as AudioSourceAccessFactory
        ?? throw new ArgumentException("audio.actual_host_factory_required", nameof(sourceFactory));
    public async Task<IAudioQueueProgressStore> CreateAsync(CancellationToken cancellationToken)
    {
        AdmittedAudioUse use = await _host.RetainCurrentHostAsync(cancellationToken);
        AudioSpaceBinding binding = use.Binding;
        await _host.ReleaseUseAsync(use);
        return new Store(_host, binding);
    }

    private sealed class Store(AudioSourceAccessFactory host, AudioSpaceBinding binding) : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public Task<AudioStoredSession?> LoadAsync(CancellationToken cancellationToken) => WithUseAsync<AudioStoredSession?>(async (use, token) =>
        {
            await using MediaDesktopDbContext context = await host.Contexts.CreateDbContextAsync(token);
            AudioSourceAccessFactory.VerifyDatabase(context, use.DatabasePath);
            await context.Database.OpenConnectionAsync(token);
            await using DbCommand command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                SELECT revision,
                    CASE WHEN length(CAST(payload_json AS BLOB)) BETWEEN 1 AND $maximum THEN payload_json ELSE NULL END
                FROM audio_session_state WHERE id = 1
                """;
            Parameter(command, "$maximum", AudioStateCodec.MaximumPayloadBytes);
            await using DbDataReader reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) return null;
            long revision = reader.GetInt64(0);
            if (revision <= 0 || reader.IsDBNull(1)) throw new AudioException(AudioStateCodec.InvalidStateCode);
            AudioPersistentSnapshot state = AudioStateCodec.Decode(reader.GetString(1), Binding);
            if (await reader.ReadAsync(token)) throw new AudioException(AudioStateCodec.InvalidStateCode);
            use.RequireLive();
            return new AudioStoredSession(revision, state);
        }, cancellationToken);

        public Task<AudioStateSaveResult> SaveAsync(long expectedRevision, AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            if (expectedRevision < 0 || expectedRevision == long.MaxValue)
                throw new AudioException(AudioStateCodec.InvalidStateCode);
            string payload = AudioStateCodec.Encode(snapshot, Binding); // Bounded/validated before any write transaction.
            return WithUseAsync<AudioStateSaveResult>(async (use, token) =>
            {
                await using MediaDesktopDbContext context = await host.Contexts.CreateDbContextAsync(token);
                AudioSourceAccessFactory.VerifyDatabase(context, use.DatabasePath);
                await using var transaction = await context.Database.BeginTransactionAsync(token);
                DbConnection connection = context.Database.GetDbConnection();
                long current;
                await using (DbCommand read = connection.CreateCommand())
                {
                    read.Transaction = transaction.GetDbTransaction();
                    read.CommandText = "SELECT revision FROM audio_session_state WHERE id = 1";
                    object? value = await read.ExecuteScalarAsync(token);
                    current = value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
                    if (current < 0 || value is not null && current == 0)
                        throw new AudioException(AudioStateCodec.InvalidStateCode);
                }
                if (current != expectedRevision) return new AudioStateSaveResult(AudioStateSaveStatus.VersionConflict, current);
                if (current == long.MaxValue) throw new AudioException(AudioStateCodec.InvalidStateCode);
                long next = checked(current + 1);
                await using (DbCommand write = connection.CreateCommand())
                {
                    write.Transaction = transaction.GetDbTransaction();
                    write.CommandText = current == 0
                        ? "INSERT INTO audio_session_state(id, revision, payload_json, updated_at_utc) VALUES(1, $next, $payload, $now)"
                        : "UPDATE audio_session_state SET revision=$next, payload_json=$payload, updated_at_utc=$now WHERE id=1 AND revision=$expected";
                    Parameter(write, "$next", next);
                    Parameter(write, "$payload", payload);
                    Parameter(write, "$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    if (current != 0) Parameter(write, "$expected", expectedRevision);
                    use.RequireLive();
                    if (await write.ExecuteNonQueryAsync(token) != 1) throw new AudioException("audio.persistence_commit_unknown");
                }
                use.RequireLive();
                await transaction.CommitAsync(token); // Only a confirmed commit produces Saved(next).
                return new AudioStateSaveResult(AudioStateSaveStatus.Saved, next);
            }, cancellationToken);
        }

        private async Task<T> WithUseAsync<T>(Func<AdmittedAudioUse, CancellationToken, Task<T>> action, CancellationToken token)
        {
            AdmittedAudioUse use = await host.RetainCurrentHostAsync(token);
            T result = default!;
            Exception? primary = null;
            try
            {
                if (!Binding.Matches(use.Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
                use.RequireLive();
                result = await action(use, token);
            }
            catch (Exception error) { primary = error; }
            try { await host.ReleaseUseAsync(use); }
            catch (Exception cleanup)
            {
                throw new AudioException(AudioErrorCode.ReleaseUnknown,
                    primary is null ? cleanup : new AggregateException(primary, cleanup));
            }
            if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
            return result;
        }

        private static void Parameter(DbCommand command, string name, object value)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name; parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
