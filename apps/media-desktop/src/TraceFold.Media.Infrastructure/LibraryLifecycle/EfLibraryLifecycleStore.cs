using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.LibraryLifecycle;

/// <summary>
/// One store call acquires one genuine current-Host grant and verifies that its
/// immutable database path is the exact DbContext connection. Reads may probe
/// the live same-asset/path use gate but never mint a durable authority. Commit
/// holds the gate's live mutation use through final reinspection, the two-column
/// lifecycle CAS, receipt insertion, transaction commit and DB cleanup.
/// </summary>
public sealed class EfLibraryLifecycleStore :
    ILibraryLifecycleStore,
    ILibraryLifecycleHistoryStore
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    internal const string HistoryUtcTicksFunction =
        "tracefold_library_lifecycle_utc_ticks";
    private const string ProviderDateTimeOffsetFormat =
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz";
    private const string HistoryQuerySql = """
        WITH normalized AS (
            SELECT
                operation_id,
                asset_id,
                payload_version,
                CAST(recorded_at_utc AS TEXT) AS recorded_at_utc_text,
                tracefold_library_lifecycle_utc_ticks(
                    CAST(recorded_at_utc AS TEXT))
                    AS normalized_recorded_at_utc_ticks,
                length(CAST(intent_json AS BLOB)) AS intent_length,
                length(CAST(result_json AS BLOB)) AS result_length
            FROM library_lifecycle_operations
            WHERE asset_id = $asset_id
        ),
        candidates AS (
            SELECT *
            FROM normalized
            WHERE
                $after_present = 0
                OR (
                    (
                        CASE
                            WHEN normalized_recorded_at_utc_ticks IS NULL
                                THEN 1
                            ELSE 0
                        END
                    ) > (
                        CASE
                            WHEN $after_is_unknown = 1 THEN 1
                            ELSE 0
                        END
                    )
                    OR (
                        (
                            CASE
                                WHEN normalized_recorded_at_utc_ticks IS NULL
                                    THEN 1
                                ELSE 0
                            END
                        ) = (
                            CASE
                                WHEN $after_is_unknown = 1 THEN 1
                                ELSE 0
                            END
                        )
                        AND (
                            (
                                $after_is_unknown = 0
                                AND (
                                    normalized_recorded_at_utc_ticks
                                        < $after_ticks
                                    OR (
                                        normalized_recorded_at_utc_ticks
                                            = $after_ticks
                                        AND CAST(operation_id AS TEXT)
                                            COLLATE BINARY
                                            < $after_operation_id
                                    )
                                )
                            )
                            OR (
                                $after_is_unknown = 1
                                AND CAST(operation_id AS TEXT)
                                    COLLATE BINARY
                                    < $after_operation_id
                            )
                        )
                    )
                )
            ORDER BY
                CASE
                    WHEN normalized_recorded_at_utc_ticks IS NULL THEN 1
                    ELSE 0
                END ASC,
                normalized_recorded_at_utc_ticks DESC,
                CAST(operation_id AS TEXT) COLLATE BINARY DESC
            LIMIT $limit
        )
        SELECT
            CAST(candidate.operation_id AS TEXT),
            CAST(candidate.asset_id AS TEXT),
            candidate.payload_version,
            candidate.recorded_at_utc_text,
            candidate.intent_length,
            candidate.result_length,
            substr(
                CAST(operation.intent_json AS BLOB),
                1,
                $maximum_payload_bytes + 1),
            substr(
                CAST(operation.result_json AS BLOB),
                1,
                $maximum_payload_bytes + 1)
        FROM candidates AS candidate
        JOIN library_lifecycle_operations AS operation
            ON operation.operation_id = candidate.operation_id
        ORDER BY
            CASE
                WHEN candidate.normalized_recorded_at_utc_ticks IS NULL THEN 1
                ELSE 0
            END ASC,
            candidate.normalized_recorded_at_utc_ticks DESC,
            CAST(candidate.operation_id AS TEXT) COLLATE BINARY DESC
        """;

    private readonly ILibraryLifecycleHostGrantFactory _grants;
    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;
    private readonly DirectoryComicSourceReader _directories;
    private readonly Func<string, FileStream> _sourceStreams;
    private readonly ISoftwareLaunchAdmissionGate _launchAdmission;
    private readonly LibraryLifecycleCloseFailureState _closeFailures = new();
    private readonly SemaphoreSlim _retryClose = new(1, 1);

    public EfLibraryLifecycleStore(
        ILibraryLifecycleHostGrantFactory grants,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        DirectoryComicSourceReader directories,
        ISoftwareLaunchAdmissionGate launchAdmission)
        : this(
            grants,
            contexts,
            directories,
            OpenSourceStream,
            launchAdmission)
    {
    }

    internal EfLibraryLifecycleStore(
        ILibraryLifecycleHostGrantFactory grants,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        DirectoryComicSourceReader directories,
        Func<string, FileStream> sourceStreams,
        ISoftwareLaunchAdmissionGate launchAdmission)
    {
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        _directories = directories
            ?? throw new ArgumentNullException(nameof(directories));
        _sourceStreams = sourceStreams
            ?? throw new ArgumentNullException(nameof(sourceStreams));
        _launchAdmission = launchAdmission
            ?? throw new ArgumentNullException(nameof(launchAdmission));
    }

    public async Task<LibraryLifecycleHostScope> GetScopeAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfCloseUncertain(
            LibraryLifecyclePhase.Scope,
            Guid.Empty,
            cancellationToken);
        (ILibraryLifecycleHostGrant grant, MediaDesktopDbContext context) =
            await OpenGrantedContextAsync(cancellationToken);
        Exception? primary = null;
        LibraryLifecycleHostScope? result = null;
        try
        {
            grant.EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            result = grant.Scope;
        }
        catch (Exception error)
        {
            primary = error;
        }

        var cleanup = new List<Exception>();
        await CloseResourcesAsync(
            null,
            context,
            null,
            grant,
            null,
            null,
            LibraryLifecyclePhase.Scope,
            LibraryLifecycleCommitKnowledge.NotAttempted,
            null,
            cleanup);
        ThrowOwnedFailure(
            primary,
            cleanup,
            "library.lifecycle.scope_cleanup_failed");
        return result ?? throw ContractFailure();
    }

    public async Task<LibraryLifecycleSnapshot?> InspectAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentException(
                LibraryLifecycleCode.InvalidRequest,
                nameof(assetId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfCloseUncertain(
            LibraryLifecyclePhase.Inspect,
            Guid.Empty,
            cancellationToken);
        (ILibraryLifecycleHostGrant grant, MediaDesktopDbContext context) =
            await OpenGrantedContextAsync(cancellationToken);
        ILibraryLifecycleMutationUse? probeUse = null;
        IDbContextTransaction? transaction = null;
        Exception? primary = null;
        LibraryLifecycleSnapshot? result = null;
        try
        {
            transaction = await context.Database.BeginTransactionAsync(
                cancellationToken);
            AssetProjection? asset = await LoadAssetAsync(
                context,
                assetId,
                cancellationToken);
            if (asset is not null)
            {
                MutationProbe probe =
                    asset.Row.StorageRoot ==
                        LibraryStorageRoot.Library
                        ? await ProbeMutationAsync(
                            grant,
                            asset,
                            cancellationToken)
                        : new MutationProbe(
                            LibraryLifecycleStatus.Blocked,
                            null,
                            []);
                probeUse = probe.Use;
                result = await BuildSnapshotAsync(
                    context,
                    grant,
                    asset,
                    probe,
                    cancellationToken);
            }

            grant.EnsureActive();
            probeUse?.EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            primary = error;
        }

        var cleanup = new List<Exception>();
        await CloseResourcesAsync(
            transaction,
            context,
            probeUse,
            grant,
            null,
            primary as SourceCloseException,
            LibraryLifecyclePhase.Inspect,
            LibraryLifecycleCommitKnowledge.NotAttempted,
            null,
            cleanup);
        ThrowOwnedFailure(
            primary,
            cleanup,
            "library.lifecycle.inspect_cleanup_failed");
        return result;
    }

    public async Task<LibraryLifecycleRecordedOperation?> FindOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException(
                LibraryLifecycleCode.InvalidRequest,
                nameof(operationId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfCloseUncertain(
            LibraryLifecyclePhase.ReadOperation,
            operationId,
            cancellationToken);
        (ILibraryLifecycleHostGrant grant, MediaDesktopDbContext context) =
            await OpenGrantedContextAsync(cancellationToken);
        Exception? primary = null;
        LibraryLifecycleRecordedOperation? result = null;
        try
        {
            LibraryLifecycleOperationRow? row =
                await LoadOperationRowAsync(
                    context,
                    operationId,
                    cancellationToken);
            if (row is null)
            {
                grant.EnsureActive();
            }
            else
            {
                LibraryLifecycleRecordedOperation operation =
                    LibraryLifecycleOperationCodec.Decode(row);
                grant.EnsureActive();
                cancellationToken.ThrowIfCancellationRequested();
                result = operation;
            }
        }
        catch (Exception error)
        {
            primary = error;
        }

        var cleanup = new List<Exception>();
        await CloseResourcesAsync(
            null,
            context,
            null,
            grant,
            null,
            null,
            LibraryLifecyclePhase.ReadOperation,
            LibraryLifecycleCommitKnowledge.NotAttempted,
            null,
            cleanup);
        ThrowOwnedFailure(
            primary,
            cleanup,
            "library.lifecycle.operation_cleanup_failed");
        return result;
    }

    public async Task<LibraryLifecycleStoreResult> TryCommitAsync(
        LibraryLifecyclePreview expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        Guid operationId = expected.Request.OperationId;
        if (!Enum.IsDefined(expected.Binding.StorageRoot))
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.InvalidRequest);
        }
        if (expected.Binding.StorageRoot
            != LibraryStorageRoot.Library)
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.UnsupportedStorage);
        }
        ThrowIfCloseUncertain(
            LibraryLifecyclePhase.Commit,
            operationId,
            cancellationToken);
        ISoftwareLaunchMaintenanceLease? maintenance = null;
        if (_launchAdmission is not null)
        {
            try
            {
                maintenance = await _launchAdmission
                    .SealForMaintenanceAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SoftwareLaunchAdmissionException error)
            {
                return AdmissionResult(error);
            }
        }
        ILibraryLifecycleHostGrant? grant = null;
        MediaDesktopDbContext? context = null;
        ILibraryLifecycleMutationUse? use = null;
        IDbContextTransaction? transaction = null;
        LibraryLifecycleRecordedOperation? committedOperation = null;
        LibraryLifecycleStoreResult? result = null;
        Exception? primary = null;
        bool durableCommitted = false;
        try
        {
            (grant, context) =
                await OpenGrantedContextAsync(cancellationToken);
            if (!ReferenceEquals(
                    grant.Scope,
                    expected.Request.ExpectedScope)
                || !ReferenceEquals(
                    grant.Scope,
                    expected.Binding.Scope))
            {
                throw new InvalidOperationException(
                    LibraryLifecycleCode.WrongScope);
            }

            LibraryLifecycleOperationRow? existingRow =
                await LoadOperationRowAsync(
                    context,
                    operationId,
                    cancellationToken);
            if (existingRow is not null)
            {
                result = ReplayOrConflict(
                    existingRow,
                    expected,
                    grant.Scope);
                if (result.Status
                    == LibraryLifecycleStatus.Committed)
                {
                    durableCommitted = true;
                    committedOperation = result.Operation;
                }
                grant.EnsureActive();
            }
            else
            {
                AssetProjection? initial = await LoadAssetAsync(
                    context,
                    expected.Request.AssetId,
                    cancellationToken);
                if (initial is null)
                {
                    result = Result(
                        LibraryLifecycleStatus.NotFound,
                        LibraryLifecycleCode.NotFound);
                }
                else
                {
                    MutationProbe probe = await ProbeMutationAsync(
                        grant,
                        initial,
                        cancellationToken);
                    use = probe.Use;
                    if (probe.Status != LibraryLifecycleStatus.Ready)
                    {
                        result = new(
                            probe.Status,
                            null,
                            probe.Issues);
                    }
                    else if (use is null
                        || !ReferenceEquals(use.Scope, grant.Scope)
                        || use.AssetId != initial.Row.Id
                        || !StringComparer.Ordinal.Equals(
                            use.NormalizedRelativePath,
                            initial.Row.NormalizedRelativePath))
                    {
                        throw ContractFailure();
                    }
                    else
                    {
                        transaction =
                            await context.Database.BeginTransactionAsync(
                                cancellationToken);
                        existingRow = await LoadOperationRowAsync(
                            context,
                            operationId,
                            cancellationToken);
                        if (existingRow is not null)
                        {
                            result = ReplayOrConflict(
                                existingRow,
                                expected,
                                grant.Scope);
                            if (result.Status
                                == LibraryLifecycleStatus.Committed)
                            {
                                durableCommitted = true;
                                committedOperation =
                                    result.Operation;
                            }
                        }
                        else
                        {
                            LibraryLifecycleStoreResult? launchBlocked =
                                await CheckSoftwareLaunchBlockerAsync(
                                    context,
                                    expected.Request.AssetId,
                                    cancellationToken);
                            if (launchBlocked is not null)
                            {
                                result = launchBlocked;
                            }
                            else
                            {
                            AssetProjection? current = await LoadAssetAsync(
                                context,
                                expected.Request.AssetId,
                                cancellationToken);
                            if (current is null)
                            {
                                result = Result(
                                    LibraryLifecycleStatus.NotFound,
                                    LibraryLifecycleCode.NotFound);
                            }
                            else
                            {
                                LibraryLifecycleSnapshot snapshot =
                                    await BuildSnapshotAsync(
                                        context,
                                        grant,
                                        current,
                                        probe with
                                        {
                                            Status =
                                                LibraryLifecycleStatus.Ready,
                                            Use = null,
                                            Issues = []
                                        },
                                        cancellationToken);
                                result = EvaluateFinal(expected, snapshot);
                                if (result is null)
                                {
                                    use.EnsureActive();
                                    grant.EnsureActive();
                                    LibraryLifecycleBinding resultBinding =
                                        snapshot.Binding with
                                        {
                                            LifecycleVersion =
                                                snapshot.Binding
                                                    .LifecycleVersion + 1
                                        };
                                    LibraryLifecycleContentIdentity
                                        finalContent =
                                            snapshot.Binding.Content!;
                                    IQueryable<MediaAssetRow> update =
                                        context.MediaAssets.Where(row =>
                                            row.Id == expected.Request.AssetId
                                            && row.MetadataVersion
                                                == expected.Binding
                                                    .MetadataVersion
                                            && row.LifecycleVersion
                                                == expected.Binding
                                                    .LifecycleVersion
                                            && row.LifecycleState
                                                == expected.FromState
                                            && row.NormalizedRelativePath
                                                == expected.Binding
                                                    .NormalizedRelativePath
                                            && row.StorageRoot
                                                == expected.Binding
                                                    .StorageRoot
                                            && row.Size
                                                == finalContent.Length
                                            && row.Sha256
                                                == finalContent.Sha256);
                                    if (finalContent.SourceVersionId
                                        is Guid sourceVersionId)
                                    {
                                        update = update.Where(row =>
                                            context.ComicVolumes.Any(
                                                volume =>
                                                    volume.AssetId == row.Id
                                                    && volume
                                                            .ActiveSourceVersionId
                                                        == sourceVersionId
                                                    && volume
                                                            .ActiveSourceVersion
                                                        != null
                                                    && volume
                                                            .ActiveSourceVersion
                                                            .SourceSha256
                                                        == finalContent.Sha256
                                                    && volume
                                                            .ActiveSourceVersion
                                                            .SourceLength
                                                        == finalContent.Length));
                                    }

                                    int changed = await update
                                        .ExecuteUpdateAsync(
                                            setters => setters
                                                .SetProperty(
                                                    row =>
                                                        row.LifecycleState,
                                                    expected.TargetState)
                                                .SetProperty(
                                                    row =>
                                                        row.LifecycleVersion,
                                                    row =>
                                                        row.LifecycleVersion
                                                            + 1),
                                            cancellationToken);
                                    if (changed != 1)
                                    {
                                        result = Result(
                                            LibraryLifecycleStatus
                                                .VersionConflict,
                                            LibraryLifecycleCode
                                                .StaleVersion);
                                    }
                                    else
                                    {
                                        EncodedLibraryLifecycleOperation
                                            encoded =
                                                LibraryLifecycleOperationCodec
                                                    .Encode(
                                                        expected,
                                                        resultBinding);
                                        context.LibraryLifecycleOperations.Add(
                                            new LibraryLifecycleOperationRow
                                            {
                                                OperationId = operationId,
                                                AssetId =
                                                    expected.Request.AssetId,
                                                PayloadVersion =
                                                    LibraryLifecycleOperationCodec
                                                        .CurrentPayloadVersion,
                                                IntentJson =
                                                    encoded.IntentJson,
                                                ResultJson =
                                                    encoded.ResultJson,
                                                RecordedAtUtc =
                                                    DateTimeOffset.UtcNow
                                            });
                                        await context.SaveChangesAsync(
                                            cancellationToken);
                                        use.EnsureActive();
                                        grant.EnsureActive();
                                        cancellationToken
                                            .ThrowIfCancellationRequested();
                                        await transaction.CommitAsync(
                                            CancellationToken.None);
                                        durableCommitted = true;
                                        committedOperation = new(
                                            expected,
                                            resultBinding);
                                        grant.EnsureActive();
                                        result = new(
                                            LibraryLifecycleStatus.Committed,
                                            committedOperation,
                                            []);
                                    }
                                }
                            }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception error)
        {
            primary = error;
        }

        var cleanup = new List<Exception>();
        await CloseResourcesAsync(
            transaction,
            context,
            use,
            grant,
            maintenance,
            primary as SourceCloseException,
            LibraryLifecyclePhase.Commit,
            durableCommitted
                ? LibraryLifecycleCommitKnowledge.Committed
                : LibraryLifecycleCommitKnowledge.Unknown,
            committedOperation,
            cleanup);
        if (!durableCommitted
            && result is null
            && primary is DbUpdateException
            && cleanup.Count == 0)
        {
            try
            {
                LibraryLifecycleRecordedOperation? existing =
                    await FindOperationAsync(
                        operationId,
                        CancellationToken.None);
                if (existing is not null)
                {
                    return MatchesCurrentGrant(
                            existing.Intent,
                            expected,
                            expected.Request.ExpectedScope)
                        ? new(
                            LibraryLifecycleStatus.Committed,
                            existing,
                            [])
                        : Result(
                            LibraryLifecycleStatus.OperationConflict,
                            LibraryLifecycleCode.OperationConflict);
                }
            }
            catch (Exception error)
            {
                cleanup.Add(error);
            }
        }
        if (durableCommitted
            && (primary is not null || cleanup.Count > 0))
        {
            Exception primaryFailure = primary
                ?? new IOException(
                    "library.lifecycle.commit_cleanup_failed",
                    new AggregateException(cleanup));
            throw new LibraryLifecycleServiceException(
                LibraryLifecycleCode.StoreFailed,
                LibraryLifecyclePhase.Commit,
                operationId,
                LibraryLifecycleCommitKnowledge.Committed,
                primaryFailure,
                committedOperation,
                cleanup);
        }
        if (primary is not null)
        {
            ThrowOwnedFailure(
                primary,
                cleanup,
                "library.lifecycle.commit_cleanup_failed");
        }
        if (cleanup.Count > 0)
        {
            throw new IOException(
                "library.lifecycle.commit_cleanup_failed",
                new AggregateException(cleanup));
        }
        return result ?? throw ContractFailure();
    }

    public async Task<LibraryLifecycleHistoryPage> ReadHistoryAsync(
        Guid assetId,
        int limit,
        CancellationToken cancellationToken) =>
        await ReadHistoryAsync(
            assetId,
            limit,
            after: null,
            cancellationToken);

    public async Task<LibraryLifecycleHistoryPage> ReadHistoryAsync(
        Guid assetId,
        int limit,
        LibraryLifecycleHistoryCursor? after,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty
            || limit is < 1 or > LibraryLifecycleService.MaximumHistoryEntries
            || after is
            {
                OperationIdText: null
            })
        {
            throw new ArgumentException(
                LibraryLifecycleCode.InvalidRequest,
                nameof(assetId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfCloseUncertain(
            LibraryLifecyclePhase.ReadOperation,
            Guid.Empty,
            cancellationToken);
        (ILibraryLifecycleHostGrant grant, MediaDesktopDbContext context) =
            await OpenGrantedContextAsync(cancellationToken);
        Exception? primary = null;
        LibraryLifecycleHistoryPage? result = null;
        try
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
            var connection = context.Database.GetDbConnection();
            if (connection is not SqliteConnection sqlite)
            {
                throw ContractFailure();
            }
            sqlite.CreateFunction<string?, long?>(
                HistoryUtcTicksFunction,
                ParseProviderDateTimeOffsetUtcTicks,
                isDeterministic: true);

            await using DbCommand command = connection.CreateCommand();
            command.CommandText = HistoryQuerySql;
            AddParameter(
                command,
                "$asset_id",
                assetId.ToString("D").ToUpperInvariant());
            AddParameter(command, "$limit", limit + 1);
            AddParameter(
                command,
                "$maximum_payload_bytes",
                LibraryLifecycleOperationCodec.MaximumPayloadBytes);
            AddParameter(
                command,
                "$after_present",
                after is null ? 0 : 1);
            AddParameter(
                command,
                "$after_is_unknown",
                after?.NormalizedRecordedAtUtcTicks is null ? 1 : 0);
            AddParameter(
                command,
                "$after_ticks",
                after?.NormalizedRecordedAtUtcTicks is long ticks
                    ? ticks
                    : DBNull.Value);
            AddParameter(
                command,
                "$after_operation_id",
                after?.OperationIdText ?? string.Empty);

            var entries = new List<LibraryLifecycleHistoryEntry>(limit);
            int invalidReceiptCount = 0;
            int candidateCount = 0;
            LibraryLifecycleHistoryCursor? nextCursor = null;
            await using DbDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                candidateCount++;
                if (candidateCount > limit)
                {
                    continue;
                }

                string operationIdText =
                    reader.IsDBNull(0)
                        ? string.Empty
                        : reader.GetString(0);
                long? normalizedTicks =
                    reader.IsDBNull(3)
                        ? null
                        : TryParseProviderDateTimeOffset(
                            reader.GetString(3))?.UtcTicks;
                if (!reader.IsDBNull(0))
                {
                    nextCursor = new(
                        operationIdText,
                        normalizedTicks);
                }
                if (!TryReadHistoryEntry(
                        reader,
                        assetId,
                        out LibraryLifecycleHistoryEntry? entry))
                {
                    invalidReceiptCount++;
                    continue;
                }
                entries.Add(entry!);
            }

            grant.EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            result = new LibraryLifecycleHistoryPage(
                grant.Scope,
                Array.AsReadOnly(entries.ToArray()),
                candidateCount > limit,
                invalidReceiptCount,
                candidateCount > limit ? nextCursor : null);
        }
        catch (Exception error)
        {
            primary = error;
        }

        var cleanup = new List<Exception>();
        await CloseResourcesAsync(
            null,
            context,
            null,
            grant,
            null,
            null,
            LibraryLifecyclePhase.ReadOperation,
            LibraryLifecycleCommitKnowledge.NotAttempted,
            null,
            cleanup);
        ThrowOwnedFailure(
            primary,
            cleanup,
            "library.lifecycle.history_cleanup_failed");
        return result ?? throw ContractFailure();
    }

    private async Task<(ILibraryLifecycleHostGrant Grant,
        MediaDesktopDbContext Context)> OpenGrantedContextAsync(
        CancellationToken cancellationToken)
    {
        ILibraryLifecycleHostGrant? grant = null;
        MediaDesktopDbContext? context = null;
        Exception? primary = null;
        try
        {
            grant = await _grants.AcquireAsync(cancellationToken);
            if (grant is null)
            {
                throw ContractFailure();
            }

            grant.EnsureActive();
            context = await _contexts.CreateDbContextAsync(
                cancellationToken);
            RequireSameDatabase(grant, context);
            grant.EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            return (grant, context);
        }
        catch (Exception error)
        {
            primary = error;
        }

        var cleanup = new List<Exception>();
        await CloseResourcesAsync(
            null,
            context,
            null,
            grant,
            null,
            null,
            LibraryLifecyclePhase.Scope,
            LibraryLifecycleCommitKnowledge.NotAttempted,
            null,
            cleanup);
        ThrowOwnedFailure(
            primary,
            cleanup,
            "library.lifecycle.grant_cleanup_failed");
        throw ContractFailure();
    }

    private static void RequireSameDatabase(
        ILibraryLifecycleHostGrant grant,
        MediaDesktopDbContext context)
    {
        if (!grant.DataRoot.AncestryVerified
            || !Path.IsPathFullyQualified(grant.DataRoot.CanonicalPath)
            || !Path.IsPathFullyQualified(grant.DatabasePath)
            || grant.LibraryRoot is { AncestryVerified: false })
        {
            throw ContractFailure();
        }

        string dataRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(grant.DataRoot.CanonicalPath));
        string database = ControlledPathGuard.RequireDescendant(
            dataRoot,
            grant.DatabasePath);
        ControlledReparseGuard.RejectPath(
            dataRoot,
            database,
            includeCandidate: true);
        if (!File.Exists(database)
            || File.GetAttributes(database)
                .HasFlag(FileAttributes.Directory))
        {
            throw ContractFailure();
        }

        if (grant.LibraryRoot is { } library)
        {
            if (!library.AncestryVerified
                || !Path.IsPathFullyQualified(library.CanonicalPath))
            {
                throw ContractFailure();
            }

            string libraryPath = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(library.CanonicalPath));
            ControlledReparseGuard.RejectPath(
                libraryPath,
                libraryPath,
                includeCandidate: true);
            if (!Directory.Exists(libraryPath)
                || File.GetAttributes(libraryPath)
                    .HasFlag(FileAttributes.ReparsePoint))
            {
                throw ContractFailure();
            }
        }

        var connection = context.Database.GetDbConnection();
        if (connection is not SqliteConnection sqlite
            || !Path.IsPathFullyQualified(sqlite.DataSource)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(sqlite.DataSource),
                database))
        {
            throw ContractFailure();
        }
    }

    private static async Task<AssetProjection?> LoadAssetAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        CancellationToken cancellationToken)
    {
        MediaAssetRow? row = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == assetId,
                cancellationToken);
        if (row is null)
        {
            return null;
        }

        ComicSourceVersionRow? source = null;
        string[] pageOrder = [];
        if (row.MediaKind == MediaKind.Comic)
        {
            ComicVolumeRow? volume = await context.ComicVolumes
                .AsNoTracking()
                .Include(item => item.ActiveSourceVersion)
                .SingleOrDefaultAsync(
                    item => item.AssetId == assetId,
                    cancellationToken);
            source = volume?.ActiveSourceVersion;
            if (source is not null
                && source.RetiredAtUtc is null
                && volume?.ActiveSourceVersionId == source.Id)
            {
                pageOrder = await context.ComicPages
                    .AsNoTracking()
                    .Where(item => item.SourceVersionId == source.Id)
                    .OrderBy(item => item.SourceOrder)
                    .Select(item => item.EntryName)
                    .ToArrayAsync(cancellationToken);
            }
            else
            {
                source = null;
            }
        }

        return new(row, source, pageOrder);
    }

    private static async Task<LibraryLifecycleOperationRow?>
        LoadOperationRowAsync(
            MediaDesktopDbContext context,
            Guid operationId,
            CancellationToken cancellationToken)
    {
        var connection = (SqliteConnection)
            context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync(
                cancellationToken);
        }

        DbTransaction? transaction =
            context.Database.CurrentTransaction?.GetDbTransaction();
        long intentLength;
        long resultLength;
        Guid assetId;
        int payloadVersion;
        await using (DbCommand metadata = connection.CreateCommand())
        {
            metadata.Transaction = transaction;
            metadata.CommandText =
                """
                SELECT asset_id, payload_version,
                       length(CAST(intent_json AS BLOB)),
                       length(CAST(result_json AS BLOB))
                FROM library_lifecycle_operations
                WHERE operation_id = $operation_id
                """;
            AddParameter(
                metadata,
                "$operation_id",
                operationId.ToString("D").ToUpperInvariant());
            await using DbDataReader reader =
                await metadata.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            assetId = Guid.Parse(reader.GetString(0));
            payloadVersion = reader.GetInt32(1);
            intentLength = reader.GetInt64(2);
            resultLength = reader.GetInt64(3);
            if (intentLength < 0
                || resultLength < 0
                || intentLength
                    > LibraryLifecycleOperationCodec.MaximumPayloadBytes
                || resultLength
                    > LibraryLifecycleOperationCodec.MaximumPayloadBytes)
            {
                throw InvalidReceipt();
            }
        }

        byte[] intentBytes;
        byte[] resultBytes;
        await using (DbCommand payload = connection.CreateCommand())
        {
            payload.Transaction = transaction;
            payload.CommandText =
                """
                SELECT substr(CAST(intent_json AS BLOB), 1, $maximum),
                       substr(CAST(result_json AS BLOB), 1, $maximum)
                FROM library_lifecycle_operations
                WHERE operation_id = $operation_id
                """;
            AddParameter(
                payload,
                "$operation_id",
                operationId.ToString("D").ToUpperInvariant());
            AddParameter(
                payload,
                "$maximum",
                LibraryLifecycleOperationCodec.MaximumPayloadBytes + 1);
            await using DbDataReader reader =
                await payload.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw InvalidReceipt();
            }

            intentBytes = reader.GetFieldValue<byte[]>(0);
            resultBytes = reader.GetFieldValue<byte[]>(1);
            if (intentBytes.Length
                    != checked((int)intentLength)
                || resultBytes.Length
                    != checked((int)resultLength))
            {
                throw InvalidReceipt();
            }
        }

        string intentJson;
        string resultJson;
        try
        {
            intentJson = StrictUtf8.GetString(intentBytes);
            resultJson = StrictUtf8.GetString(resultBytes);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException(
                "library.lifecycle.receipt_invalid",
                error);
        }

        return new()
        {
            OperationId = operationId,
            AssetId = assetId,
            PayloadVersion = payloadVersion,
            IntentJson = intentJson,
            ResultJson = resultJson,
            RecordedAtUtc = DateTimeOffset.MinValue
        };
    }

    private static bool TryReadHistoryEntry(
        DbDataReader reader,
        Guid expectedAssetId,
        out LibraryLifecycleHistoryEntry? entry)
    {
        entry = null;
        try
        {
            Guid operationId = Guid.Parse(reader.GetString(0));
            Guid assetId = Guid.Parse(reader.GetString(1));
            int payloadVersion = reader.GetInt32(2);
            DateTimeOffset? recordedAtUtc =
                TryParseProviderDateTimeOffset(
                    reader.IsDBNull(3)
                        ? null
                        : reader.GetString(3));
            long intentLength = reader.GetInt64(4);
            long resultLength = reader.GetInt64(5);
            byte[] intentBytes = reader.GetFieldValue<byte[]>(6);
            byte[] resultBytes = reader.GetFieldValue<byte[]>(7);
            if (operationId == Guid.Empty
                || assetId != expectedAssetId
                || payloadVersion < 1
                || recordedAtUtc is null
                || recordedAtUtc.Value.Offset != TimeSpan.Zero
                || intentLength is < 1
                    or > LibraryLifecycleOperationCodec.MaximumPayloadBytes
                || resultLength is < 1
                    or > LibraryLifecycleOperationCodec.MaximumPayloadBytes
                || intentBytes.Length != checked((int)intentLength)
                || resultBytes.Length != checked((int)resultLength))
            {
                return false;
            }

            var row = new LibraryLifecycleOperationRow
            {
                OperationId = operationId,
                AssetId = assetId,
                PayloadVersion = payloadVersion,
                IntentJson = StrictUtf8.GetString(intentBytes),
                ResultJson = StrictUtf8.GetString(resultBytes),
                RecordedAtUtc = recordedAtUtc.Value
            };
            LibraryLifecycleRecordedOperation operation =
                LibraryLifecycleOperationCodec.Decode(row);
            if (operation.Intent.Request.OperationId != operationId
                || operation.Intent.Request.AssetId != expectedAssetId
                || operation.Intent.Binding.AssetId != expectedAssetId
                || operation.ResultBinding.AssetId != expectedAssetId
                || operation.Intent.FromState
                    == operation.Intent.TargetState)
            {
                return false;
            }

            entry = new LibraryLifecycleHistoryEntry(
                operationId,
                operation.Intent.Request.Action,
                operation.Intent.FromState,
                operation.Intent.TargetState,
                operation.ResultBinding.LifecycleVersion,
                recordedAtUtc.Value);
            return true;
        }
        catch (Exception error)
            when (error is FormatException
                or InvalidDataException
                or DecoderFallbackException
                or OverflowException
                or InvalidCastException)
        {
            return false;
        }
    }

    private static long? ParseProviderDateTimeOffsetUtcTicks(
        string? value) =>
        TryParseProviderDateTimeOffset(value)?.UtcTicks;

    private static DateTimeOffset? TryParseProviderDateTimeOffset(
        string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(
            value,
            ProviderDateTimeOffsetFormat,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out DateTimeOffset parsed)
                ? parsed.ToUniversalTime()
                : null;
    }

    private static void AddParameter(
        DbCommand command,
        string name,
        object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static InvalidDataException InvalidReceipt() =>
        new("library.lifecycle.receipt_invalid");

    private async Task<MutationProbe> ProbeMutationAsync(
        ILibraryLifecycleHostGrant grant,
        AssetProjection asset,
        CancellationToken cancellationToken)
    {
        LibraryLifecycleMutationUseResult outcome =
            await grant.TryAcquireMutationAsync(
                asset.Row.Id,
                asset.Row.NormalizedRelativePath,
                cancellationToken);
        if (outcome is null
            || outcome.Issues is null
            || !Enum.IsDefined(outcome.Status)
            || outcome.Status == LibraryLifecycleStatus.Ready
                && outcome.Use is null
            || outcome.Status != LibraryLifecycleStatus.Ready
                && outcome.Use is not null)
        {
            throw ContractFailure();
        }

        if (outcome.Use is { } use
            && (!ReferenceEquals(use.Scope, grant.Scope)
                || use.AssetId != asset.Row.Id
                || !StringComparer.Ordinal.Equals(
                    use.NormalizedRelativePath,
                    asset.Row.NormalizedRelativePath)))
        {
            await use.DisposeAsync();
            throw ContractFailure();
        }

        return new(
            outcome.Status,
            outcome.Use,
            Array.AsReadOnly(outcome.Issues.ToArray()));
    }

    private static async Task<LibraryLifecycleStoreResult?>
        CheckSoftwareLaunchBlockerAsync(
            MediaDesktopDbContext context,
            Guid assetId,
            CancellationToken cancellationToken)
    {
        var launchRows = await context.SoftwareLaunchOperations
            .AsNoTracking()
            .Where(row =>
                row.PackageId == assetId
                && row.MediaAssetId == assetId
                && (row.State == SoftwareLaunchLedgerState.Starting
                    || row.State == SoftwareLaunchLedgerState.CreatedSuspended
                    || row.State == SoftwareLaunchLedgerState.Running
                    || row.State == SoftwareLaunchLedgerState.Unknown))
            .Select(row => new
            {
                row.LaunchId,
                row.CreatedAtUtc
            })
            .ToArrayAsync(cancellationToken);
        if (launchRows.Length == 0)
            return null;
        Guid[] launchIds = launchRows
            .OrderBy(row => row.CreatedAtUtc)
            .ThenBy(row => row.LaunchId)
            .Select(row => row.LaunchId)
            .ToArray();
        return new(
            LibraryLifecycleStatus.Blocked,
            null,
            Array.AsReadOnly(launchIds
                .Select(launchId => new LibraryLifecycleIssue(
                    LibraryLifecycleCode.SoftwareLaunchActive,
                    SoftwareLaunchId: launchId))
                .ToArray()));
    }

    private static LibraryLifecycleStoreResult AdmissionResult(
        SoftwareLaunchAdmissionException error)
    {
        SoftwareLaunchAdmissionSealObservation? observation =
            error.Observation;
        if (error.Code
                == SoftwareLaunchAdmissionErrorCode.LedgerBlocked
            && observation?.Ledger is { } ledger)
        {
            return new(
                LibraryLifecycleStatus.Blocked,
                null,
                Array.AsReadOnly(ledger.Blockers
                    .Select(blocker => new LibraryLifecycleIssue(
                        LibraryLifecycleCode.SoftwareLaunchActive,
                        SoftwareLaunchId: blocker.LaunchId))
                    .ToArray()));
        }
        return Result(
            LibraryLifecycleStatus.Pending,
            LibraryLifecycleCode.SoftwareLaunchUnknown);
    }

    private async Task<LibraryLifecycleSnapshot> BuildSnapshotAsync(
        MediaDesktopDbContext context,
        ILibraryLifecycleHostGrant grant,
        AssetProjection asset,
        MutationProbe probe,
        CancellationToken cancellationToken)
    {
        Guid? owner = await context.MediaAssets
            .AsNoTracking()
            .Where(item =>
                item.NormalizedRelativePath
                    == asset.Row.NormalizedRelativePath
                && item.StorageRoot == asset.Row.StorageRoot)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(cancellationToken);
        LibraryLifecyclePathState pathState = owner switch
        {
            null => LibraryLifecyclePathState.MissingReservation,
            Guid id when id == asset.Row.Id =>
                LibraryLifecyclePathState.ReservedForAsset,
            _ => LibraryLifecyclePathState.OccupiedByAnother
        };

        LibraryLifecycleAccess access =
            asset.Row.StorageRoot != LibraryStorageRoot.Library
            || grant.LibraryRoot is null
            ? LibraryLifecycleAccess.Unknown
            : LibraryLifecycleAccess.Permitted;
        if (probe.Issues.Any(issue =>
                issue.Code == LibraryLifecycleCode.AccessDenied))
        {
            access = LibraryLifecycleAccess.Denied;
        }
        else if (probe.Issues.Any(issue =>
                     issue.Code == LibraryLifecycleCode.AccessUnknown))
        {
            access = LibraryLifecycleAccess.Unknown;
        }
        ContentProbe content =
            asset.Row.StorageRoot == LibraryStorageRoot.Library
            && access == LibraryLifecycleAccess.Permitted
            ? await InspectContentAsync(
                grant,
                asset,
                cancellationToken)
            : new(null, LibraryLifecycleContentState.Unknown);
        LibraryLifecycleBinding binding = new(
            grant.Scope,
            asset.Row.Id,
            asset.Row.MetadataVersion,
            asset.Row.LifecycleVersion,
            content.Identity,
            asset.Row.NormalizedRelativePath,
            asset.Row.StorageRoot);
        LibraryLifecycleBlocker[] blockers = probe.Issues
            .Where(issue => issue.Blocker is not null)
            .Select(issue => issue.Blocker!)
            .ToArray();
        bool blockersKnown = probe.Status switch
        {
            LibraryLifecycleStatus.Ready => true,
            LibraryLifecycleStatus.Blocked =>
                blockers.Length == probe.Issues.Count,
            _ => false
        };
        return new(
            binding,
            asset.Row.LifecycleState,
            access,
            content.State,
            pathState,
            owner,
            blockersKnown,
            Array.AsReadOnly(blockers));
    }

    private async Task<ContentProbe> InspectContentAsync(
        ILibraryLifecycleHostGrant grant,
        AssetProjection asset,
        CancellationToken cancellationToken)
    {
        if (grant.LibraryRoot is not { } library)
        {
            return new(null, LibraryLifecycleContentState.Unknown);
        }

        string path;
        try
        {
            path = ResolveAssetPath(
                library.CanonicalPath,
                asset.Row.RelativePath);
        }
        catch (Exception error) when (error is ControlledPathException
            or ArgumentException
            or NotSupportedException)
        {
            return new(null, LibraryLifecycleContentState.Unknown);
        }

        if (asset.Row.MediaKind != MediaKind.Comic)
        {
            return await InspectFileAsync(
                asset.Row,
                path,
                LibraryAssetEntryKind.File,
                expectedSourceSha256: asset.Row.Sha256,
                expectedSourceLength: asset.Row.Size,
                sourceVersionId: null,
                cancellationToken);
        }

        if (asset.Source is not { } source
            || !Enum.TryParse<ComicSourceKind>(
                source.SourceKind,
                ignoreCase: true,
                out ComicSourceKind sourceKind))
        {
            return new(null, LibraryLifecycleContentState.Unknown);
        }

        LibraryAssetEntryKind entryKind = sourceKind switch
        {
            ComicSourceKind.ImageDirectory =>
                LibraryAssetEntryKind.ImageDirectory,
            ComicSourceKind.CbzArchive => LibraryAssetEntryKind.File,
            _ => (LibraryAssetEntryKind)(-1)
        };
        if (!Enum.IsDefined(entryKind))
        {
            return new(null, LibraryLifecycleContentState.Unknown);
        }

        if (entryKind == LibraryAssetEntryKind.File)
        {
            return await InspectFileAsync(
                asset.Row,
                path,
                entryKind,
                source.SourceSha256,
                source.SourceLength,
                source.Id,
                cancellationToken);
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                return new(null, LibraryLifecycleContentState.Changed);
            }

            ControlledReparseGuard.RejectPath(
                library.CanonicalPath,
                path,
                includeCandidate: true);
            ComicSourceManifest actual = await _directories
                .IndexOriginalAsync(
                    path,
                    asset.PageOrder,
                    cancellationToken);
            var identity = new LibraryLifecycleContentIdentity(
                MediaKind.Comic,
                entryKind,
                actual.SourceSha256,
                actual.SourceLength,
                source.Id);
            bool matches = StringComparer.OrdinalIgnoreCase.Equals(
                    actual.SourceSha256,
                    source.SourceSha256)
                && actual.SourceLength == source.SourceLength
                && asset.Row.Size == source.SourceLength
                && StringComparer.OrdinalIgnoreCase.Equals(
                    asset.Row.Sha256,
                    source.SourceSha256);
            return new(
                identity,
                matches
                    ? LibraryLifecycleContentState.Matches
                    : LibraryLifecycleContentState.Changed);
        }
        catch (ComicException error)
            when (error.Code == ComicErrorCode.SourceMissing)
        {
            return new(null, LibraryLifecycleContentState.Missing);
        }
        catch (ComicException error)
            when (error.Code == ComicErrorCode.SourceUnavailable
                || error.Code == ComicErrorCode.ContextMismatch)
        {
            return new(null, LibraryLifecycleContentState.Unknown);
        }
        catch (ComicException)
        {
            return new(null, LibraryLifecycleContentState.Changed);
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException
            or ControlledPathException)
        {
            return new(null, LibraryLifecycleContentState.Unknown);
        }
    }

    private async Task<ContentProbe> InspectFileAsync(
        MediaAssetRow row,
        string path,
        LibraryAssetEntryKind entryKind,
        string expectedSourceSha256,
        long expectedSourceLength,
        Guid? sourceVersionId,
        CancellationToken cancellationToken)
    {
        FileStream? stream = null;
        ContentProbe? result = null;
        Exception? primary = null;
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                return new(null, LibraryLifecycleContentState.Changed);
            }

            stream = _sourceStreams(path);
            long length = stream.Length;
            string actualSha256 = Convert.ToHexString(
                await SHA256.HashDataAsync(
                    stream,
                    cancellationToken));
            if (stream.Position != length
                || stream.Length != length)
            {
                return new(
                    null,
                    LibraryLifecycleContentState.Changed);
            }

            var identity = new LibraryLifecycleContentIdentity(
                row.MediaKind,
                entryKind,
                actualSha256,
                length,
                sourceVersionId);
            bool matches = StringComparer.OrdinalIgnoreCase.Equals(
                    actualSha256,
                    expectedSourceSha256)
                && length == expectedSourceLength
                && StringComparer.OrdinalIgnoreCase.Equals(
                    actualSha256,
                    row.Sha256)
                && length == row.Size;
            result = new(
                identity,
                matches
                    ? LibraryLifecycleContentState.Matches
                    : LibraryLifecycleContentState.Changed);
        }
        catch (Exception error) when (error is FileNotFoundException
            or DirectoryNotFoundException)
        {
            result = new(null, LibraryLifecycleContentState.Missing);
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException
            or ControlledPathException)
        {
            result = new(null, LibraryLifecycleContentState.Unknown);
        }
        catch (Exception error)
        {
            primary = error;
        }
        finally
        {
            if (stream is not null)
            {
                try
                {
                    await stream.DisposeAsync();
                }
                catch (Exception error)
                {
                    throw new SourceCloseException(
                        stream,
                        primary,
                        error);
                }
            }
        }

        if (primary is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(primary)
                .Throw();
            throw new InvalidOperationException();
        }
        return result ?? throw ContractFailure();
    }

    private static string ResolveAssetPath(
        string libraryRoot,
        string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathFullyQualified(relativePath)
            || relativePath.Contains(':')
            || relativePath.Split(['/', '\\'])
                .Any(part => part is "" or "." or ".."))
        {
            throw new ControlledPathException(
                "library.lifecycle.invalid_relative_path");
        }

        string root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(libraryRoot));
        string candidate = ControlledPathGuard.RequireDescendant(
            root,
            Path.Combine(
                root,
                relativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)));
        ControlledReparseGuard.RejectPath(
            root,
            candidate,
            includeCandidate: true);
        return candidate;
    }

    private static LibraryLifecycleStoreResult? EvaluateFinal(
        LibraryLifecyclePreview expected,
        LibraryLifecycleSnapshot current)
    {
        if (!ReferenceEquals(
                current.Binding.Scope,
                expected.Request.ExpectedScope)
            || current.Binding.AssetId != expected.Request.AssetId)
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.WrongScope);
        }
        if (current.Binding.MetadataVersion
                != expected.Request.ExpectedMetadataVersion
            || current.Binding.LifecycleVersion
                != expected.Request.ExpectedLifecycleVersion
            || current.State != expected.FromState)
        {
            return Result(
                LibraryLifecycleStatus.VersionConflict,
                LibraryLifecycleCode.StaleVersion);
        }
        if (!StringComparer.Ordinal.Equals(
                current.Binding.NormalizedRelativePath,
                expected.Binding.NormalizedRelativePath))
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.PathChanged);
        }
        if (current.Access == LibraryLifecycleAccess.Unknown)
        {
            return Result(
                LibraryLifecycleStatus.Pending,
                LibraryLifecycleCode.AccessUnknown);
        }
        if (current.Access == LibraryLifecycleAccess.Denied)
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.AccessDenied);
        }
        if (!current.BlockersKnown)
        {
            return Result(
                LibraryLifecycleStatus.Pending,
                LibraryLifecycleCode.BlockersUnknown);
        }
        if (current.Blockers.Count > 0)
        {
            return new(
                LibraryLifecycleStatus.Blocked,
                null,
                Array.AsReadOnly(current.Blockers
                    .Select(blocker => new LibraryLifecycleIssue(
                        LibraryLifecycleCode.ActiveWork,
                        blocker))
                    .ToArray()));
        }
        if (current.PathState
                != LibraryLifecyclePathState.ReservedForAsset
            || current.PathOwnerAssetId
                != expected.Request.AssetId)
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                current.PathState
                    == LibraryLifecyclePathState.OccupiedByAnother
                    ? LibraryLifecycleCode.PathOccupied
                    : LibraryLifecycleCode.PathChanged);
        }
        if (current.Binding.Content is null
            || current.ContentState
                == LibraryLifecycleContentState.Unknown)
        {
            return Result(
                LibraryLifecycleStatus.Pending,
                LibraryLifecycleCode.ContentUnknown);
        }
        if (current.ContentState
            == LibraryLifecycleContentState.Changed)
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.ContentChanged);
        }
        if (current.ContentState
            == LibraryLifecycleContentState.Missing)
        {
            return expected.Request.Action
                == LibraryLifecycleAction.Restore
                ? Result(
                    LibraryLifecycleStatus.Pending,
                    LibraryLifecycleCode.ContentMissing)
                : Result(
                    LibraryLifecycleStatus.Blocked,
                    LibraryLifecycleCode.ContentMissing);
        }
        if (current.Binding.Content != expected.Binding.Content)
        {
            return Result(
                LibraryLifecycleStatus.Blocked,
                LibraryLifecycleCode.ContentChanged);
        }
        return null;
    }

    private static LibraryLifecycleStoreResult ReplayOrConflict(
        LibraryLifecycleOperationRow row,
        LibraryLifecyclePreview expected,
        LibraryLifecycleHostScope scope)
    {
        LibraryLifecycleRecordedOperation operation =
            LibraryLifecycleOperationCodec.Decode(row);
        return MatchesCurrentGrant(
                operation.Intent,
                expected,
                scope)
            ? new(
                LibraryLifecycleStatus.Committed,
                operation,
                [])
            : Result(
                LibraryLifecycleStatus.OperationConflict,
                LibraryLifecycleCode.OperationConflict);
    }

    private static bool MatchesCurrentGrant(
        LibraryLifecyclePreview recorded,
        LibraryLifecyclePreview expected,
        LibraryLifecycleHostScope currentScope)
    {
        LibraryLifecycleRequest recordedRequest = recorded.Request;
        LibraryLifecycleRequest expectedRequest = expected.Request;
        return SameScope(recordedRequest.ExpectedScope, currentScope)
            && SameScope(expectedRequest.ExpectedScope, currentScope)
            && SameScope(recorded.Binding.Scope, currentScope)
            && SameScope(expected.Binding.Scope, currentScope)
            && recordedRequest.OperationId == expectedRequest.OperationId
            && recordedRequest.AssetId == expectedRequest.AssetId
            && recordedRequest.Action == expectedRequest.Action
            && recordedRequest.ExpectedMetadataVersion
                == expectedRequest.ExpectedMetadataVersion
            && recordedRequest.ExpectedLifecycleVersion
                == expectedRequest.ExpectedLifecycleVersion
            && recorded.Binding.AssetId == expected.Binding.AssetId
            && recorded.Binding.MetadataVersion
                == expected.Binding.MetadataVersion
            && recorded.Binding.LifecycleVersion
                == expected.Binding.LifecycleVersion
            && recorded.Binding.Content == expected.Binding.Content
            && StringComparer.Ordinal.Equals(
                recorded.Binding.NormalizedRelativePath,
                expected.Binding.NormalizedRelativePath)
            && recorded.FromState == expected.FromState
            && recorded.TargetState == expected.TargetState;
    }

    private static bool SameScope(
        LibraryLifecycleHostScope first,
        LibraryLifecycleHostScope second) =>
        first.IdentityState == second.IdentityState
        && first.SessionEpoch == second.SessionEpoch
        && first.SpaceId == second.SpaceId;

    private static LibraryLifecycleStoreResult Result(
        LibraryLifecycleStatus status,
        string code) =>
        new(
            status,
            null,
            [new LibraryLifecycleIssue(code)]);

    private static InvalidOperationException ContractFailure() =>
        new(LibraryLifecycleCode.StoreContract);

    private static FileStream OpenSourceStream(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal LibraryLifecycleCloseFailureSnapshot
        SnapshotCloseFailures() =>
        _closeFailures.Snapshot();

    internal async ValueTask RetryUncertainCloseAsync(
        CancellationToken cancellationToken)
    {
        await _retryClose.WaitAsync(cancellationToken);
        try
        {
            LibraryLifecycleCloseFailureSnapshot snapshot =
                _closeFailures.Snapshot();
            var failures = new List<Exception>();
            foreach (LibraryLifecycleCloseFailure failed in snapshot.Failures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (failed.Resource is not RetainedResourceCloseChain chain)
                {
                    throw ContractFailure();
                }

                try
                {
                    Exception? retryFailure =
                        await chain.RetryCloseAsync(cancellationToken);
                    if (retryFailure is null)
                    {
                        _closeFailures.Resolved(chain);
                    }
                    else
                    {
                        _closeFailures.Record(chain, retryFailure);
                        failures.Add(retryFailure);
                    }
                }
                catch (OperationCanceledException error)
                {
                    chain.RecordCleanupFailure(error);
                    _closeFailures.Record(chain, error);
                    throw;
                }
                catch (Exception error)
                {
                    chain.RecordCleanupFailure(error);
                    _closeFailures.Record(chain, error);
                    failures.Add(error);
                }
            }

            if (failures.Count != 0)
            {
                throw new IOException(
                    "library.lifecycle.retained_close_failed",
                    new AggregateException(failures));
            }
        }
        finally
        {
            _retryClose.Release();
        }
    }

    private void ThrowIfCloseUncertain(
        LibraryLifecyclePhase phase,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LibraryLifecycleCloseFailureSnapshot snapshot =
            _closeFailures.Snapshot();
        if (snapshot.Failures.Count == 0)
        {
            return;
        }

        LibraryLifecycleCloseFailure first = snapshot.Failures[0];
        throw new LibraryLifecycleServiceException(
            LibraryLifecycleCode.AccessUnknown,
            phase,
            operationId,
            LibraryLifecycleCommitKnowledge.Unknown,
            first.Failure,
            cleanupFailures: Array.AsReadOnly(
                snapshot.Failures
                    .Skip(1)
                    .Select(item => item.Failure)
                    .ToArray()));
    }

    private async ValueTask
        CloseResourcesAsync(
            IDbContextTransaction? transaction,
            MediaDesktopDbContext? context,
            ILibraryLifecycleMutationUse? use,
            ILibraryLifecycleHostGrant? grant,
            ISoftwareLaunchMaintenanceLease? maintenance,
            SourceCloseException? sourceFailure,
            LibraryLifecyclePhase phase,
            LibraryLifecycleCommitKnowledge commitKnowledge,
            LibraryLifecycleRecordedOperation? committedOperation,
            List<Exception> failures)
    {
        var chain = new RetainedResourceCloseChain(
            transaction,
            context,
            sourceFailure?.Stream,
            use,
            grant,
            maintenance,
            phase,
            commitKnowledge,
            committedOperation,
            sourceFailure);
        if (sourceFailure is not null)
        {
            RetainCloseFailure(chain, failures);
            return;
        }

        if (transaction is not null)
        {
            try
            {
                await transaction.DisposeAsync();
                chain.TransactionClosed();
            }
            catch (Exception error)
            {
                failures.Add(error);
                chain.RecordCleanupFailure(error);
                RetainCloseFailure(chain, failures);
                return;
            }
        }
        if (context is not null)
        {
            try
            {
                await context.DisposeAsync();
                chain.ContextClosed();
            }
            catch (Exception error)
            {
                failures.Add(error);
                chain.RecordCleanupFailure(error);
                RetainCloseFailure(chain, failures);
                return;
            }
        }
        if (use is not null)
        {
            try
            {
                await use.DisposeAsync();
                chain.UseClosed();
            }
            catch (Exception error)
            {
                failures.Add(error);
                chain.RecordCleanupFailure(error);
                RetainCloseFailure(chain, failures);
                return;
            }
        }
        if (grant is not null)
        {
            try
            {
                await grant.DisposeAsync();
                chain.GrantClosed();
            }
            catch (Exception error)
            {
                failures.Add(error);
                chain.RecordCleanupFailure(error);
                RetainCloseFailure(chain, failures);
                return;
            }
        }
        if (maintenance is not null)
        {
            try
            {
                await maintenance.DisposeAsync();
                chain.MaintenanceClosed();
            }
            catch (Exception error)
            {
                failures.Add(error);
                chain.RecordCleanupFailure(error);
                RetainCloseFailure(chain, failures);
            }
        }
    }

    private void RetainCloseFailure(
        RetainedResourceCloseChain chain,
        IReadOnlyList<Exception> failures)
    {
        Exception failure = chain.PrimaryFailure
            ?? failures.FirstOrDefault()
            ?? new IOException("library.lifecycle.cleanup_unknown");
        _closeFailures.Record(chain, failure);
    }

    private static void ThrowOwnedFailure(
        Exception? primary,
        IReadOnlyList<Exception> cleanup,
        string cleanupCode)
    {
        if (primary is not null)
        {
            if (cleanup.Count == 0)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo
                    .Capture(primary)
                    .Throw();
            }

            throw new AggregateException(
                cleanupCode,
                new[] { primary }.Concat(cleanup));
        }
        if (cleanup.Count > 0)
        {
            throw new AggregateException(
                cleanupCode,
                cleanup);
        }
    }

    private sealed record AssetProjection(
        MediaAssetRow Row,
        ComicSourceVersionRow? Source,
        IReadOnlyList<string> PageOrder);

    private sealed record ContentProbe(
        LibraryLifecycleContentIdentity? Identity,
        LibraryLifecycleContentState State);

    private sealed record MutationProbe(
        LibraryLifecycleStatus Status,
        ILibraryLifecycleMutationUse? Use,
        IReadOnlyList<LibraryLifecycleIssue> Issues);

    internal sealed class RetainedResourceCloseChain(
        IDbContextTransaction? transaction,
        MediaDesktopDbContext? context,
        FileStream? source,
        ILibraryLifecycleMutationUse? use,
        ILibraryLifecycleHostGrant? grant,
        ISoftwareLaunchMaintenanceLease? maintenance,
        LibraryLifecyclePhase phase,
        LibraryLifecycleCommitKnowledge commitKnowledge,
        LibraryLifecycleRecordedOperation? committedOperation,
        Exception? primaryFailure,
        IRootIdentityHandle? rootGuard = null,
        IRootIdentityHandle? candidateParentGuard = null,
        IRootIdentityHandle? settingsRootGuard = null)
    {
        private readonly List<Exception> _cleanupFailures = [];

        internal IDbContextTransaction? Transaction { get; private set; } =
            transaction;
        internal MediaDesktopDbContext? Context { get; private set; } = context;
        internal FileStream? Source { get; private set; } = source;
        internal IRootIdentityHandle? RootGuard { get; private set; } =
            rootGuard;
        internal IRootIdentityHandle? CandidateParentGuard
        {
            get;
            private set;
        } = candidateParentGuard;
        internal IRootIdentityHandle? SettingsRootGuard
        {
            get;
            private set;
        } = settingsRootGuard;
        internal ILibraryLifecycleMutationUse? Use { get; private set; } = use;
        internal ILibraryLifecycleHostGrant? Grant { get; private set; } = grant;
        internal ISoftwareLaunchMaintenanceLease? Maintenance
        { get; private set; } = maintenance;
        internal LibraryLifecyclePhase Phase { get; } = phase;
        internal LibraryLifecycleCommitKnowledge CommitKnowledge
        { get; } = commitKnowledge;
        internal LibraryLifecycleRecordedOperation? CommittedOperation
        { get; } = committedOperation;
        internal Exception? PrimaryFailure { get; } = primaryFailure;
        internal IReadOnlyList<Exception> CleanupFailures =>
            Array.AsReadOnly(_cleanupFailures.ToArray());

        internal void TransactionClosed() => Transaction = null;
        internal void RootGuardClosed() => RootGuard = null;
        internal void CandidateParentGuardClosed() =>
            CandidateParentGuard = null;
        internal void SettingsRootGuardClosed() =>
            SettingsRootGuard = null;
        internal void ContextClosed() => Context = null;
        internal void UseClosed() => Use = null;
        internal void GrantClosed() => Grant = null;
        internal void MaintenanceClosed() => Maintenance = null;

        internal void RecordCleanupFailure(Exception failure)
        {
            if (!_cleanupFailures.Any(existing =>
                    ReferenceEquals(existing, failure)))
            {
                _cleanupFailures.Add(failure);
            }
        }

        internal async ValueTask<Exception?> RetryCloseAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Source is not null)
            {
                try
                {
                    await Source.DisposeAsync();
                    Source = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (RootGuard is not null)
            {
                try
                {
                    RootGuard.Dispose();
                    RootGuard = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (CandidateParentGuard is not null)
            {
                try
                {
                    CandidateParentGuard.Dispose();
                    CandidateParentGuard = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (SettingsRootGuard is not null)
            {
                try
                {
                    SettingsRootGuard.Dispose();
                    SettingsRootGuard = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Transaction is not null)
            {
                try
                {
                    await Transaction.DisposeAsync();
                    Transaction = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Context is not null)
            {
                try
                {
                    await Context.DisposeAsync();
                    Context = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Use is not null)
            {
                try
                {
                    await Use.DisposeAsync();
                    Use = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Grant is not null)
            {
                try
                {
                    await Grant.DisposeAsync();
                    Grant = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Maintenance is not null)
            {
                try
                {
                    await Maintenance.DisposeAsync();
                    Maintenance = null;
                }
                catch (Exception error)
                {
                    RecordCleanupFailure(error);
                    return error;
                }
            }

            return null;
        }
    }

    internal sealed class SourceCloseException(
        FileStream stream,
        Exception? operationFailure,
        Exception closeFailure)
        : IOException(
            "library.lifecycle.source_cleanup_unknown",
            operationFailure is null
                ? closeFailure
                : new AggregateException(
                    operationFailure,
                    closeFailure))
    {
        internal FileStream Stream { get; } = stream;
        internal Exception? OperationFailure { get; } = operationFailure;
        internal Exception CloseFailure { get; } = closeFailure;
    }
}
