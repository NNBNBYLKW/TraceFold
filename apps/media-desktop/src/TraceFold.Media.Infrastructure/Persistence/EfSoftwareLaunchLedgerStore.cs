using System.Data.Common;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Durable launch-attempt state only. This store never creates, observes,
/// signals or controls a process and never grants filesystem/root authority.
/// </summary>
public sealed class EfSoftwareLaunchLedgerStore :
    ISoftwareLaunchLedgerStore,
    ISoftwareLaunchHistoryPagedReader,
    ISoftwareLaunchHistoryOrdinalPagedReader,
    ISoftwareLaunchHistoryStatusPagedReader
{
    private const int MaximumActivityObservationRows = 65536;
    private const int MaximumHistoryRows = 50;
    private const string HistoryUtcTicksFunction =
        "tracefold_software_launch_history_utc_ticks";
    private const string ProviderDateTimeOffsetFormat =
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz";
    private const string HistorySelectSql = """
        SELECT
            launch_id,
            launch_ordinal,
            state,
            revision,
            created_at_utc,
            updated_at_utc
        FROM software_launch_operations
        WHERE package_id = $package_id
          AND media_asset_id = $media_asset_id
        """;
    private const string HistoryAfterCursorSql = """
          AND (
              tracefold_software_launch_history_utc_ticks(updated_at_utc)
                  IS NULL
              OR tracefold_software_launch_history_utc_ticks(updated_at_utc)
                  < $cursor_updated_at_utc_ticks
              OR (
                  tracefold_software_launch_history_utc_ticks(updated_at_utc)
                      = $cursor_updated_at_utc_ticks
                  AND launch_id < $cursor_launch_id
              )
          )
        """;
    private const string HistoryLaunchOrdinalSql = """
          AND launch_ordinal = $launch_ordinal
        """;
    private const string HistoryStateSql = """
          AND state = $state
        """;
    private const string HistoryOrderSql = """
        ORDER BY
            tracefold_software_launch_history_utc_ticks(updated_at_utc)
                DESC,
            launch_id DESC
        LIMIT $limit;
        """;
    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;

    public EfSoftwareLaunchLedgerStore(
        IDbContextFactory<MediaDesktopDbContext> contextFactory)
    {
        _contexts = contextFactory
            ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public Task<SoftwareLaunchLedgerRecord?> FindAsync(
        Guid launchId,
        CancellationToken cancellationToken)
    {
        if (launchId == Guid.Empty) throw InvalidRequest();
        return ExecuteAsync(
            transactional: false,
            async context =>
            {
                SoftwareLaunchOperationRow? row =
                    await context.SoftwareLaunchOperations
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            item => item.LaunchId == launchId,
                            cancellationToken);
                try
                {
                    return row is null ? null : ToRecord(row);
                }
                catch (SoftwareLaunchLedgerException error)
                {
                    throw ReadUnknown(error);
                }
            },
            recover: null,
            error => throw ReadUnknown(error),
            cancellationToken);
    }

    public async Task<SoftwareLaunchLedgerActivityObservation>
        ReadNonterminalAsync(
            SoftwareLaunchLedgerActivityQuery query,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        bool filter = query.PackageId is not null
            || query.MediaAssetId is not null;
        if (filter
            && (query.PackageId is not { } packageId
                || query.MediaAssetId is not { } mediaAssetId
                || packageId == Guid.Empty
                || mediaAssetId == Guid.Empty
                || packageId != mediaAssetId))
            throw InvalidRequest();

        return await ExecuteAsync(
            transactional: false,
            async context =>
            {
                IQueryable<SoftwareLaunchOperationRow> rows =
                    context.SoftwareLaunchOperations
                        .AsNoTracking();
                if (query.PackageId is { } package)
                {
                    rows = rows.Where(item =>
                        item.PackageId == package
                        && item.MediaAssetId == package);
                }
                SoftwareLaunchOperationRow[] stored = await rows
                    .OrderBy(item => item.LaunchId)
                    .Take(MaximumActivityObservationRows + 1)
                    .ToArrayAsync(cancellationToken);
                if (!IsActivityObservationComplete(stored.Length))
                {
                    return new SoftwareLaunchLedgerActivityObservation(
                        ObservationComplete: false,
                        []);
                }
                SoftwareLaunchLedgerRecord[] records;
                try
                {
                    records = stored
                        .OrderBy(item => item.CreatedAtUtc)
                        .ThenBy(item => item.LaunchId)
                        .Select(ToRecord)
                        .Where(record =>
                            SoftwareLaunchLedgerStateMachine
                                .IsNonterminal(record.State))
                        .ToArray();
                }
                catch (SoftwareLaunchLedgerException)
                {
                    return new SoftwareLaunchLedgerActivityObservation(
                        ObservationComplete: false,
                        []);
                }
                return new SoftwareLaunchLedgerActivityObservation(
                    ObservationComplete: true,
                    Array.AsReadOnly(records));
            },
            recover: null,
            _ => new SoftwareLaunchLedgerActivityObservation(
                ObservationComplete: false,
                []),
            cancellationToken);
    }

    public async Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
        Guid packageId,
        Guid mediaAssetId,
        int maximumRecords,
        CancellationToken cancellationToken)
    {
        SoftwareLaunchHistoryPage page = await ReadPageAsync(
            packageId,
            mediaAssetId,
            maximumRecords,
            after: null,
            cancellationToken: cancellationToken);
        return new SoftwareLaunchHistoryObservation(
            page.HasMore,
            page.Entries);
    }

    public Task<SoftwareLaunchHistoryPage> ReadPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken) =>
        ReadPageCoreAsync(
            packageId,
            mediaAssetId,
            launchOrdinal: null,
            state: null,
            maximumRecords,
            after,
            cancellationToken);

    public Task<SoftwareLaunchHistoryPage> ReadOrdinalPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        int launchOrdinal,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken) =>
        ReadPageCoreAsync(
            packageId,
            mediaAssetId,
            launchOrdinal,
            state: null,
            maximumRecords,
            after,
            cancellationToken);

    public Task<SoftwareLaunchHistoryPage> ReadStatusPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        SoftwareLaunchLedgerState state,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken) =>
        ReadPageCoreAsync(
            packageId,
            mediaAssetId,
            launchOrdinal: null,
            state: state,
            maximumRecords,
            after,
            cancellationToken);

    public Task<SoftwareLaunchHistoryPage> ReadOrdinalStatusPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        int launchOrdinal,
        SoftwareLaunchLedgerState state,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken) =>
        ReadPageCoreAsync(
            packageId,
            mediaAssetId,
            launchOrdinal,
            state: state,
            maximumRecords,
            after,
            cancellationToken);

    private async Task<SoftwareLaunchHistoryPage> ReadPageCoreAsync(
        Guid packageId,
        Guid mediaAssetId,
        int? launchOrdinal,
        SoftwareLaunchLedgerState? state,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken)
    {
        if (packageId == Guid.Empty
            || mediaAssetId == Guid.Empty
            || packageId != mediaAssetId
            || launchOrdinal is < 0
            || state is { } requestedState
                && !Enum.IsDefined(
                    typeof(SoftwareLaunchLedgerState),
                    requestedState)
            || maximumRecords is < 1 or > MaximumHistoryRows)
            throw InvalidRequest();
        if (after is not null
            && (after.UpdatedAtUtc == default
                || after.UpdatedAtUtc.Offset != TimeSpan.Zero
                || after.LaunchId == Guid.Empty
                || after.StoredLaunchId is not null
                && (!Guid.TryParse(
                        after.StoredLaunchId,
                        out Guid storedLaunchId)
                    || storedLaunchId != after.LaunchId)))
        {
            throw InvalidRequest();
        }

        return await ExecuteAsync(
            transactional: false,
            async context =>
            {
                DbConnection connection =
                    context.Database.GetDbConnection();
                await context.Database.OpenConnectionAsync(
                    cancellationToken);
                if (connection is not SqliteConnection sqliteConnection)
                    throw StoreContract();
                sqliteConnection.CreateFunction<string?, long?>(
                    HistoryUtcTicksFunction,
                    ParseProviderDateTimeOffsetUtcTicks,
                    isDeterministic: true);
                await using DbCommand command =
                    connection.CreateCommand();
                command.CommandText = HistorySelectSql
                    + Environment.NewLine
                    + (launchOrdinal is null
                        ? string.Empty
                        : HistoryLaunchOrdinalSql
                            + Environment.NewLine)
                    + (state is null
                        ? string.Empty
                        : HistoryStateSql
                            + Environment.NewLine)
                    + (after is null
                        ? string.Empty
                        : HistoryAfterCursorSql
                            + Environment.NewLine)
                    + HistoryOrderSql;
                AddParameter(
                    command,
                    "$package_id",
                    packageId.ToString("D").ToUpperInvariant());
                AddParameter(
                    command,
                    "$media_asset_id",
                    mediaAssetId.ToString("D").ToUpperInvariant());
                AddParameter(
                    command,
                    "$limit",
                    maximumRecords + 1);
                if (launchOrdinal is int ordinal)
                {
                    AddParameter(
                        command,
                        "$launch_ordinal",
                        ordinal);
                }
                if (state is SoftwareLaunchLedgerState requiredState)
                {
                    AddParameter(
                        command,
                        "$state",
                        requiredState.ToString().ToLowerInvariant());
                }
                if (after is not null)
                {
                    AddParameter(
                        command,
                        "$cursor_updated_at_utc_ticks",
                        after.UpdatedAtUtc.UtcTicks);
                    AddParameter(
                        command,
                        "$cursor_launch_id",
                        after.StoredLaunchId
                            ?? after.LaunchId
                                .ToString("D")
                                .ToUpperInvariant());
                }
                var entries = new List<SoftwareLaunchHistoryEntry>(
                    maximumRecords + 1);
                await using DbDataReader reader =
                    await command.ExecuteReaderAsync(
                        cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    string storedLaunchId =
                        ReadText(reader, 0) ?? string.Empty;
                    if (!Guid.TryParse(
                            storedLaunchId,
                            out Guid launchId)
                        || launchId == Guid.Empty
                        || !int.TryParse(
                            ReadText(reader, 1),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int launchOrdinal)
                        || launchOrdinal < 0
                        || !Enum.TryParse(
                            ReadText(reader, 2),
                            ignoreCase: true,
                            out SoftwareLaunchLedgerState state)
                        || !Enum.IsDefined(
                            typeof(SoftwareLaunchLedgerState),
                            state)
                        || !long.TryParse(
                            ReadText(reader, 3),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out long revision)
                        || revision < 0
                        || TryTimestamp(ReadText(reader, 4))
                            is not { } createdAtUtc
                        || TryTimestamp(ReadText(reader, 5))
                            is not { } updatedAtUtc
                        || updatedAtUtc < createdAtUtc)
                    {
                        throw StoreContract();
                    }
                    entries.Add(new SoftwareLaunchHistoryEntry(
                        launchId,
                        launchOrdinal,
                        state,
                        revision,
                        createdAtUtc,
                        updatedAtUtc,
                        storedLaunchId));
                }
                bool hasMore = entries.Count > maximumRecords;
                SoftwareLaunchHistoryEntry[] page = entries
                    .Take(maximumRecords)
                    .ToArray();
                SoftwareLaunchHistoryCursor? nextCursor =
                    hasMore && page.Length == maximumRecords
                        ? new SoftwareLaunchHistoryCursor(
                            page[^1].UpdatedAtUtc.ToUniversalTime(),
                            page[^1].LaunchId,
                            page[^1].StoredLaunchId)
                        : null;
                return new SoftwareLaunchHistoryPage(
                    hasMore,
                    Array.AsReadOnly(page),
                    nextCursor);
            },
            recover: null,
            error => throw ReadUnknown(error),
            cancellationToken);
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

    private static string? ReadText(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : Convert.ToString(
                reader.GetValue(ordinal),
                CultureInfo.InvariantCulture);

    private static DateTimeOffset? TryTimestamp(string? value) =>
        string.IsNullOrEmpty(value)
            ? null
            : DateTimeOffset.TryParseExact(
                value,
                ProviderDateTimeOffsetFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTimeOffset parsed)
                    ? parsed
                    : null;

    private static long? ParseProviderDateTimeOffsetUtcTicks(
        string? value) =>
        TryTimestamp(value)?.UtcTicks;

    internal static bool IsActivityObservationComplete(int rowCount) =>
        rowCount <= MaximumActivityObservationRows;

    public Task<SoftwareLaunchLedgerWriteResult> RecordStartingAsync(
        SoftwareLaunchLedgerStart start,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        SoftwareLaunchLedgerStateMachine.ValidateIntent(start.Intent);
        if (start.RecordedAtUtc == default) throw InvalidRequest();

        return ExecuteAsync(
            transactional: true,
            async context =>
            {
                SoftwareLaunchOperationRow? existing =
                    await context.SoftwareLaunchOperations
                        .SingleOrDefaultAsync(
                            item => item.LaunchId
                                == start.Intent.LaunchId,
                            cancellationToken);
                if (existing is not null)
                {
                    SoftwareLaunchLedgerRecord record =
                        ToRecord(existing);
                    if (record.Intent != start.Intent)
                        throw Error(
                            SoftwareLaunchLedgerErrorCode
                                .IntentConflict);
                    return new SoftwareLaunchLedgerWriteResult(
                        record,
                        SoftwareLaunchLedgerWriteDisposition
                            .Idempotent);
                }

                await RequireLaunchableAsync(
                    context,
                    start.Intent,
                    cancellationToken);
                SoftwareLaunchOperationRow row =
                    FromIntent(start.Intent, start.RecordedAtUtc);
                context.SoftwareLaunchOperations.Add(row);
                context.SoftwareLaunchTransitions.Add(
                    StartEvent(row));
                return new SoftwareLaunchLedgerWriteResult(
                    ToRecord(row),
                    SoftwareLaunchLedgerWriteDisposition.Created);
            },
            async _ =>
            {
                SoftwareLaunchLedgerRecord? recovered =
                    await FindAsync(
                        start.Intent.LaunchId,
                        cancellationToken);
                if (recovered is null)
                    return (false, default!);
                if (recovered.Intent != start.Intent)
                    throw Error(
                        SoftwareLaunchLedgerErrorCode
                            .IntentConflict);
                return (
                    true,
                    new SoftwareLaunchLedgerWriteResult(
                        recovered,
                        SoftwareLaunchLedgerWriteDisposition
                            .Idempotent));
            },
            error => throw ReadUnknown(error),
            cancellationToken);
    }

    public Task<SoftwareLaunchLedgerWriteResult> AppendTransitionAsync(
        SoftwareLaunchLedgerTransition transition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transition);
        SoftwareLaunchLedgerState target =
            SoftwareLaunchLedgerStateMachine.TargetState(
                transition);
        if (transition.TransitionId == Guid.Empty
            || transition.LaunchId == Guid.Empty
            || transition.ExpectedRevision is < 0 or long.MaxValue
            || transition.RecordedAtUtc == default)
            throw InvalidRequest();

        return ExecuteAsync(
            transactional: true,
            async context =>
            {
                SoftwareLaunchTransitionRow? existing =
                    await context.SoftwareLaunchTransitions
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            item => item.TransitionId
                                == transition.TransitionId,
                            cancellationToken);
                if (existing is not null)
                {
                    SoftwareLaunchOperationRow current =
                        await context.SoftwareLaunchOperations
                            .AsNoTracking()
                            .SingleOrDefaultAsync(
                                item => item.LaunchId
                                    == transition.LaunchId,
                                cancellationToken)
                        ?? throw Error(
                            SoftwareLaunchLedgerErrorCode
                                .StoreContract);
                    EnsureTransitionMatches(
                        existing,
                        transition,
                        target,
                        current.ConfigFingerprint);
                    return new SoftwareLaunchLedgerWriteResult(
                        ToRecord(current),
                        SoftwareLaunchLedgerWriteDisposition
                            .Idempotent);
                }

                SoftwareLaunchOperationRow row =
                    await context.SoftwareLaunchOperations
                        .SingleOrDefaultAsync(
                            item => item.LaunchId
                                == transition.LaunchId,
                            cancellationToken)
                    ?? throw Error(
                        SoftwareLaunchLedgerErrorCode.NotFound);
                SoftwareLaunchLedgerRecord currentRecord =
                    ToRecord(row);
                SoftwareLaunchLedgerRecord next =
                    SoftwareLaunchLedgerStateMachine.ApplyNew(
                        currentRecord,
                        transition);
                ApplyRecord(row, next);
                context.SoftwareLaunchTransitions.Add(
                    TransitionEvent(
                        currentRecord.Intent.ConfigFingerprint,
                        currentRecord.State,
                        transition,
                        target,
                        next.Revision));
                return new SoftwareLaunchLedgerWriteResult(
                    next,
                    SoftwareLaunchLedgerWriteDisposition
                        .Transitioned);
            },
            async _ =>
            {
                SoftwareLaunchTransitionRow? existing =
                    await FindTransitionAsync(
                        transition.TransitionId,
                        cancellationToken);
                if (existing is null)
                    return (false, default!);
                SoftwareLaunchLedgerRecord current =
                    await FindAsync(
                        transition.LaunchId,
                        cancellationToken)
                    ?? throw Error(
                        SoftwareLaunchLedgerErrorCode
                            .StoreContract);
                EnsureTransitionMatches(
                    existing,
                    transition,
                    target,
                    current.Intent.ConfigFingerprint);
                return (
                    true,
                    new SoftwareLaunchLedgerWriteResult(
                        current,
                        SoftwareLaunchLedgerWriteDisposition
                            .Idempotent));
            },
            error => throw (
                error is DbUpdateConcurrencyException
                    ? Error(
                        SoftwareLaunchLedgerErrorCode.StaleRevision,
                        error)
                    : ReadUnknown(error)),
            cancellationToken);
    }

    private async Task<T> ExecuteAsync<T>(
        bool transactional,
        Func<MediaDesktopDbContext, Task<T>> body,
        Func<Exception, Task<(bool Found, T Value)>>? recover,
        Func<Exception, T> failure,
        CancellationToken cancellationToken)
    {
        SoftwareImportStoreResources? resources = null;
        T result = default!;
        Exception? primary = null;
        try
        {
            MediaDesktopDbContext context =
                await _contexts.CreateDbContextAsync(
                    cancellationToken);
            resources = new(context);
            if (transactional)
            {
                IDbContextTransaction transaction =
                    await resources.BeginTransactionAsync(
                        context,
                        cancellationToken);
                result = await body(context);
                await context.SaveChangesAsync(cancellationToken);
                resources.MarkTransactionCommitAttempted();
                await transaction.CommitAsync(cancellationToken);
                resources.MarkTransactionCommitted();
            }
            else
            {
                result = await body(context);
            }
        }
        catch (Exception error)
        {
            primary = error;
        }

        Exception? closeFailure = null;
        if (resources is not null)
        {
            try
            {
                await resources.DisposeAsync();
            }
            catch (Exception error)
            {
                closeFailure = error;
            }
        }
        if (closeFailure is not null)
        {
            EfSoftwareImportStore.ThrowCloseUnknown(
                transactional
                    ? SoftwareImportPhase.Commit
                    : SoftwareImportPhase.ReadOperation,
                resources!,
                primary,
                operation: null,
                closeFailure);
        }
        if (primary is null) return result;
        if (primary is SoftwareLaunchLedgerException)
            ExceptionDispatchInfo.Capture(primary).Throw();
        if (primary is OperationCanceledException)
        {
            if (!transactional
                || resources?.TransactionCommitAttempted != true
                || recover is null)
            {
                ExceptionDispatchInfo.Capture(primary).Throw();
            }
        }
        if (recover is not null)
        {
            try
            {
                (bool found, T recovered) =
                    await recover(primary);
                if (found) return recovered;
            }
            catch (Exception recoveryError)
                when (recoveryError is
                    SoftwareImportException
                    or SoftwareLaunchLedgerException)
            {
                throw;
            }
            catch (Exception recoveryError)
            {
                primary = new AggregateException(
                    primary,
                    recoveryError);
            }
        }
        return failure(primary);
    }

    private async Task RequireLaunchableAsync(
        MediaDesktopDbContext context,
        SoftwareLaunchLedgerIntent intent,
        CancellationToken cancellationToken)
    {
        MediaAssetRow asset = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == intent.MediaAssetId,
                cancellationToken)
            ?? throw StoreContract();
        if (asset.MediaKind != MediaKind.Software
            || asset.StorageRoot != LibraryStorageRoot.Software
            || asset.LifecycleState != LibraryLifecycleState.Active)
            throw InvalidRequest();
        if (asset.MetadataVersion != intent.MetadataVersion
            || asset.LifecycleVersion != intent.LifecycleVersion)
            throw InvalidRequest();

        SoftwarePackageRow package = await context.SoftwarePackages
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.AssetId == intent.PackageId,
                cancellationToken)
            ?? throw StoreContract();
        SoftwareImportOperationRow import =
            await context.SoftwareImportOperations
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.ImportOperationId
                        == intent.ImportOperationId,
                    cancellationToken)
            ?? throw StoreContract();
        if (package.AssetId != intent.MediaAssetId
            || package.ImportOperationId
                != intent.ImportOperationId
            || package.PublicationId != intent.PublicationId
            || !StringComparer.Ordinal.Equals(
                package.RelativePayloadPath,
                intent.RelativePayloadPath)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                package.PayloadSha256,
                intent.PayloadSha256)
            || package.PayloadVersion != intent.PayloadVersion
            || import.PackageId != intent.PackageId
            || import.PublicationId != intent.PublicationId
            || import.State != SoftwareImportState.Committed
            || import.CommitKnowledge
                != SoftwareImportCommitKnowledge.Confirmed
            || !StringComparer.Ordinal.Equals(
                import.IntentFingerprint,
                intent.ImportFingerprint)
            || !StringComparer.Ordinal.Equals(
                import.ObservedPayloadRelativePath,
                intent.RelativePayloadPath)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                import.PayloadSha256,
                intent.PayloadSha256)
            || import.PayloadVersion != intent.PayloadVersion
            || import.CommittedAtUtc is null
            || import.PublishedVerifiedAtUtc is null)
        {
            throw StoreContract();
        }

        string executablePrefix =
            intent.RelativePayloadPath + "/";
        if (!intent.RelativeExecutablePath.StartsWith(
                executablePrefix,
                StringComparison.Ordinal))
            throw InvalidRequest();
        string relativeExecutable =
            intent.RelativeExecutablePath[executablePrefix.Length..];
        SoftwareLaunchEntryRow? launch =
            await context.SoftwareLaunchEntries
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.AssetId == intent.PackageId
                        && item.Ordinal == intent.LaunchOrdinal,
                    cancellationToken);
        SoftwarePackageEntryRow? executable =
            await context.SoftwarePackageEntries
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.AssetId == intent.PackageId
                        && item.RelativePath
                            == relativeExecutable,
                    cancellationToken);
        if (launch is null
            || !StringComparer.Ordinal.Equals(
                launch.RelativeFile,
                relativeExecutable)
            || executable is null
            || executable.Kind != SoftwareEntryKind.File
            || executable.Length != intent.ExecutableLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                executable.Sha256,
                intent.ExecutableSha256))
        {
            throw StoreContract();
        }
    }

    private Task<SoftwareLaunchTransitionRow?>
        FindTransitionAsync(
            Guid transitionId,
            CancellationToken cancellationToken) =>
        ExecuteAsync(
            transactional: false,
            async context =>
                await context.SoftwareLaunchTransitions
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        item => item.TransitionId
                            == transitionId,
                        cancellationToken),
            recover: null,
            error => throw ReadUnknown(error),
            cancellationToken);

    private static SoftwareLaunchOperationRow FromIntent(
        SoftwareLaunchLedgerIntent intent,
        DateTimeOffset now) => new()
        {
            LaunchId = intent.LaunchId,
            PackageId = intent.PackageId,
            MediaAssetId = intent.MediaAssetId,
            ImportOperationId = intent.ImportOperationId,
            PublicationId = intent.PublicationId,
            LaunchOrdinal = intent.LaunchOrdinal,
            MetadataVersion = intent.MetadataVersion,
            LifecycleVersion = intent.LifecycleVersion,
            ConfigFingerprint = intent.ConfigFingerprint,
            ImportFingerprint = intent.ImportFingerprint,
            RelativePayloadPath = intent.RelativePayloadPath,
            PayloadSha256 = intent.PayloadSha256,
            PayloadVersion = intent.PayloadVersion,
            RelativeExecutablePath =
                intent.RelativeExecutablePath,
            ExecutableLength = intent.ExecutableLength,
            ExecutableSha256 = intent.ExecutableSha256,
            State = SoftwareLaunchLedgerState.Starting,
            Revision = 0,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };

    private static SoftwareLaunchTransitionRow StartEvent(
        SoftwareLaunchOperationRow row) => new()
        {
            TransitionId = row.LaunchId,
            LaunchId = row.LaunchId,
            ConfigFingerprint = row.ConfigFingerprint,
            PreviousState = SoftwareLaunchLedgerState.Starting,
            TargetState = SoftwareLaunchLedgerState.Starting,
            ExpectedRevision = -1,
            ResultRevision = 0,
            RecordedAtUtc = row.CreatedAtUtc,
        };

    private static SoftwareLaunchTransitionRow TransitionEvent(
        string configFingerprint,
        SoftwareLaunchLedgerState previous,
        SoftwareLaunchLedgerTransition transition,
        SoftwareLaunchLedgerState target,
        long resultRevision)
    {
        SoftwareLaunchProcessMetadata? process =
            ProcessMetadata(transition);
        SoftwareLaunchControlledTreeExitEvidence? exit =
            TreeExitEvidence(transition);
        SoftwareLaunchNoProcessCreatedEvidence? noProcess =
            NoProcessEvidence(transition);
        return new()
        {
            TransitionId = transition.TransitionId,
            LaunchId = transition.LaunchId,
            ConfigFingerprint = configFingerprint,
            PreviousState = previous,
            TargetState = target,
            ExpectedRevision = transition.ExpectedRevision,
            ResultRevision = resultRevision,
            RecordedAtUtc = transition.RecordedAtUtc,
            ReasonCode = ReasonCode(transition),
            ProcessId = process?.ProcessId,
            ProcessCreationTimeUtcFileTime =
                process?.ProcessCreationTimeUtcFileTime,
            JobReference = process?.JobReference,
            TreeExitEvidenceId = exit?.EvidenceId,
            TreeExitEvidenceLaunchId = exit?.LaunchId,
            TreeExitEvidenceConfigFingerprint =
                exit?.ConfigFingerprint,
            TreeExitCode = exit?.ExitCode,
            NoProcessEvidenceId = noProcess?.EvidenceId,
            NoProcessEvidenceLaunchId = noProcess?.LaunchId,
            NoProcessEvidenceConfigFingerprint =
                noProcess?.ConfigFingerprint,
            NoProcessReason = noProcess?.Reason,
        };
    }

    private static SoftwareLaunchLedgerRecord ToRecord(
        SoftwareLaunchOperationRow row)
    {
        if ((row.TreeExitEvidenceId is null)
                != (row.TreeExitEvidenceLaunchId is null)
            || (row.TreeExitEvidenceId is null)
                != (row.TreeExitEvidenceConfigFingerprint is null)
            || (row.NoProcessEvidenceId is null)
                != (row.NoProcessEvidenceLaunchId is null)
            || (row.NoProcessEvidenceId is null)
                != (row.NoProcessEvidenceConfigFingerprint is null)
            || (row.NoProcessEvidenceId is null)
                != (row.NoProcessReason is null))
            throw StoreContract();
        var record = new SoftwareLaunchLedgerRecord(
            new SoftwareLaunchLedgerIntent(
                row.LaunchId,
                row.PackageId,
                row.MediaAssetId,
                row.ImportOperationId,
                row.PublicationId,
                row.LaunchOrdinal,
                row.MetadataVersion,
                row.LifecycleVersion,
                row.ConfigFingerprint,
                row.ImportFingerprint,
                row.RelativePayloadPath,
                row.PayloadSha256,
                row.PayloadVersion,
                row.RelativeExecutablePath,
                row.ExecutableLength,
                row.ExecutableSha256),
            row.Revision,
            row.State,
            row.UpdatedAtUtc,
            row.ReasonCode,
            ProcessMetadata(row),
            row.TreeExitEvidenceId is { } treeExitId
                ? new SoftwareLaunchControlledTreeExitEvidence(
                    treeExitId,
                    row.TreeExitEvidenceLaunchId
                        ?? throw StoreContract(),
                    row.TreeExitEvidenceConfigFingerprint
                        ?? throw StoreContract(),
                    row.TreeExitCode)
                : null,
            row.NoProcessEvidenceId is { } noProcessId
                && row.NoProcessReason is { } reason
                ? new SoftwareLaunchNoProcessCreatedEvidence(
                    noProcessId,
                    row.NoProcessEvidenceLaunchId
                        ?? throw StoreContract(),
                    row.NoProcessEvidenceConfigFingerprint
                        ?? throw StoreContract(),
                    reason)
                : null);
        if ((record.TreeExitEvidence is { } treeExit
                && (treeExit.LaunchId != record.Intent.LaunchId
                    || !StringComparer.Ordinal.Equals(
                        treeExit.ConfigFingerprint,
                        record.Intent.ConfigFingerprint)))
            || (record.NoProcessEvidence is { } noProcess
                && (noProcess.LaunchId != record.Intent.LaunchId
                    || !StringComparer.Ordinal.Equals(
                        noProcess.ConfigFingerprint,
                        record.Intent.ConfigFingerprint))))
            throw StoreContract();
        SoftwareLaunchLedgerStateMachine.ValidateRecord(record);
        return record;
    }

    private static void ApplyRecord(
        SoftwareLaunchOperationRow row,
        SoftwareLaunchLedgerRecord record)
    {
        row.State = record.State;
        row.Revision = record.Revision;
        row.ReasonCode = record.ReasonCode;
        row.ProcessId = record.ProcessMetadata?.ProcessId;
        row.ProcessCreationTimeUtcFileTime =
            record.ProcessMetadata?.ProcessCreationTimeUtcFileTime;
        row.JobReference = record.ProcessMetadata?.JobReference;
        row.TreeExitEvidenceId =
            record.TreeExitEvidence?.EvidenceId;
        row.TreeExitEvidenceLaunchId =
            record.TreeExitEvidence?.LaunchId;
        row.TreeExitEvidenceConfigFingerprint =
            record.TreeExitEvidence?.ConfigFingerprint;
        row.TreeExitCode = record.TreeExitEvidence?.ExitCode;
        row.NoProcessEvidenceId =
            record.NoProcessEvidence?.EvidenceId;
        row.NoProcessEvidenceLaunchId =
            record.NoProcessEvidence?.LaunchId;
        row.NoProcessEvidenceConfigFingerprint =
            record.NoProcessEvidence?.ConfigFingerprint;
        row.NoProcessReason =
            record.NoProcessEvidence?.Reason;
        row.UpdatedAtUtc = record.UpdatedAtUtc;
    }

    private static void EnsureTransitionMatches(
        SoftwareLaunchTransitionRow row,
        SoftwareLaunchLedgerTransition transition,
        SoftwareLaunchLedgerState target,
        string configFingerprint)
    {
        SoftwareLaunchProcessMetadata? process =
            ProcessMetadata(transition);
        SoftwareLaunchControlledTreeExitEvidence? exit =
            TreeExitEvidence(transition);
        SoftwareLaunchNoProcessCreatedEvidence? noProcess =
            NoProcessEvidence(transition);
        if (row.LaunchId != transition.LaunchId
            || !StringComparer.Ordinal.Equals(
                row.ConfigFingerprint,
                configFingerprint)
            || row.TargetState != target
            || row.ExpectedRevision != transition.ExpectedRevision
            || row.ResultRevision != transition.ExpectedRevision + 1
            || row.RecordedAtUtc != transition.RecordedAtUtc
            || !StringComparer.Ordinal.Equals(
                row.ReasonCode,
                ReasonCode(transition))
            || row.ProcessId != process?.ProcessId
            || row.ProcessCreationTimeUtcFileTime
                != process?.ProcessCreationTimeUtcFileTime
            || !StringComparer.Ordinal.Equals(
                row.JobReference,
                process?.JobReference)
            || row.TreeExitEvidenceId != exit?.EvidenceId
            || row.TreeExitEvidenceLaunchId != exit?.LaunchId
            || !StringComparer.Ordinal.Equals(
                row.TreeExitEvidenceConfigFingerprint,
                exit?.ConfigFingerprint)
            || row.TreeExitCode != exit?.ExitCode
            || row.NoProcessEvidenceId != noProcess?.EvidenceId
            || row.NoProcessEvidenceLaunchId
                != noProcess?.LaunchId
            || !StringComparer.Ordinal.Equals(
                row.NoProcessEvidenceConfigFingerprint,
                noProcess?.ConfigFingerprint)
            || row.NoProcessReason != noProcess?.Reason)
        {
            throw Error(
                SoftwareLaunchLedgerErrorCode.TransitionConflict);
        }
    }

    private static SoftwareLaunchProcessMetadata? ProcessMetadata(
        SoftwareLaunchLedgerTransition transition) =>
        transition switch
        {
            SoftwareLaunchCreatedSuspendedTransition created =>
                created.ProcessMetadata,
            SoftwareLaunchRunningTransition running =>
                running.ProcessMetadata,
            SoftwareLaunchUnknownTransition unknown =>
                unknown.ProcessMetadata,
            _ => null,
        };

    private static string? ReasonCode(
        SoftwareLaunchLedgerTransition transition) =>
        transition is SoftwareLaunchUnknownTransition unknown
            ? unknown.ReasonCode
            : null;

    private static SoftwareLaunchControlledTreeExitEvidence?
        TreeExitEvidence(
            SoftwareLaunchLedgerTransition transition) =>
        transition is SoftwareLaunchExitedTransition exited
            ? exited.TreeExitEvidence
            : null;

    private static SoftwareLaunchNoProcessCreatedEvidence?
        NoProcessEvidence(
            SoftwareLaunchLedgerTransition transition) =>
        transition is SoftwareLaunchNotStartedTransition notStarted
            ? notStarted.NoProcessEvidence
            : null;

    private static SoftwareLaunchProcessMetadata? ProcessMetadata(
        SoftwareLaunchOperationRow row) =>
        row.ProcessId is null
            && row.ProcessCreationTimeUtcFileTime is null
            && row.JobReference is null
            ? null
            : new(
                row.ProcessId,
                row.ProcessCreationTimeUtcFileTime,
                row.JobReference);

    private static SoftwareLaunchLedgerException InvalidRequest() =>
        Error(SoftwareLaunchLedgerErrorCode.InvalidRequest);

    private static SoftwareLaunchLedgerException StoreContract() =>
        Error(SoftwareLaunchLedgerErrorCode.StoreContract);

    private static SoftwareLaunchLedgerException ReadUnknown(
        Exception error) =>
        Error(
            SoftwareLaunchLedgerErrorCode.ReadUnknown,
            error);

    private static SoftwareLaunchLedgerException Error(
        SoftwareLaunchLedgerErrorCode code,
        Exception? inner = null) =>
        new(code, inner);
}
