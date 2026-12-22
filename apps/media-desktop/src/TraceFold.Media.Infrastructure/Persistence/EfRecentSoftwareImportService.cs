using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Bounded read-only projection over the current Host's software import
/// ledger. It never materializes IntentJson or source paths and does not
/// perform lifecycle transitions.
/// </summary>
public sealed class EfRecentSoftwareImportService
    : IRecentSoftwareImportService,
      IRecentSoftwareImportPageService,
      IRecentSoftwareImportLookupService
{
    private const string UtcTicksFunction =
        "tracefold_recent_software_import_utc_ticks";
    private const string ProviderDateTimeOffsetFormat =
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz";

    private const string ProjectionSelectSql = """
        WITH candidates AS (
            SELECT
                operation.import_operation_id,
                operation.package_id,
                operation.state,
                operation.commit_knowledge,
                operation.source_cleanup_state,
                operation.error_code,
                operation.created_at_utc,
                operation.committed_at_utc,
                tracefold_recent_software_import_utc_ticks(
                    CAST(operation.created_at_utc AS TEXT))
                    AS normalized_created_at_utc_ticks
            FROM software_import_operations AS operation
        )
        SELECT
            CAST(candidate.import_operation_id AS TEXT),
            CAST(candidate.package_id AS TEXT),
            CAST(candidate.state AS TEXT),
            CAST(candidate.commit_knowledge AS TEXT),
            candidate.error_code,
            CAST(candidate.created_at_utc AS TEXT),
            CAST(candidate.committed_at_utc AS TEXT),
            asset.display_name,
            asset.actual_filename,
            CAST(asset.id AS TEXT),
            CAST(asset.lifecycle_state AS TEXT),
            CAST(candidate.source_cleanup_state AS TEXT),
            CAST(package.source_kind AS TEXT)
        FROM candidates AS candidate
        LEFT JOIN software_packages AS package
            ON package.import_operation_id =
                candidate.import_operation_id
            AND package.asset_id = candidate.package_id
        LEFT JOIN media_assets AS asset
            ON asset.id = package.asset_id
            AND asset.media_kind = 'software'
            AND asset.storage_root = 'software'
        """;

    private const string OrderSql = """
        ORDER BY
            CASE
                WHEN candidate.normalized_created_at_utc_ticks IS NULL
                    THEN 1
                ELSE 0
            END ASC,
            candidate.normalized_created_at_utc_ticks DESC,
            candidate.import_operation_id COLLATE BINARY ASC
        """;

    private const string RecentQuery =
        ProjectionSelectSql + "\n" + OrderSql + "\nLIMIT $limit;";

    private const string PageAfterValidTimestampWhereSql = """
        WHERE (
            candidate.normalized_created_at_utc_ticks IS NULL
            OR candidate.normalized_created_at_utc_ticks
                < $cursorCreatedAtUtcTicks
            OR (
                candidate.normalized_created_at_utc_ticks
                    = $cursorCreatedAtUtcTicks
                AND candidate.import_operation_id COLLATE BINARY
                    > $cursorOperationId
            )
        )
        """;

    private const string PageAfterInvalidTimestampWhereSql = """
        WHERE candidate.normalized_created_at_utc_ticks IS NULL
            AND candidate.import_operation_id COLLATE BINARY
                > $cursorOperationId
        """;

    private const string PageAfterValidTimestampQuery =
        ProjectionSelectSql
        + "\n"
        + PageAfterValidTimestampWhereSql
        + "\n"
        + OrderSql
        + "\nLIMIT $limit;";

    private const string PageAfterInvalidTimestampQuery =
        ProjectionSelectSql
        + "\n"
        + PageAfterInvalidTimestampWhereSql
        + "\n"
        + OrderSql
        + "\nLIMIT $limit;";

    internal const string LookupQuery = """
        SELECT
            CAST(candidate.import_operation_id AS TEXT),
            CAST(candidate.package_id AS TEXT),
            CAST(candidate.state AS TEXT),
            CAST(candidate.commit_knowledge AS TEXT),
            candidate.error_code,
            CAST(candidate.created_at_utc AS TEXT),
            CAST(candidate.committed_at_utc AS TEXT),
            asset.display_name,
            asset.actual_filename,
            CAST(asset.id AS TEXT),
            CAST(asset.lifecycle_state AS TEXT),
            CAST(candidate.source_cleanup_state AS TEXT),
            CAST(package.source_kind AS TEXT)
        FROM software_import_operations AS candidate
        LEFT JOIN software_packages AS package
            ON package.import_operation_id =
                candidate.import_operation_id
            AND package.asset_id = candidate.package_id
        LEFT JOIN media_assets AS asset
            ON asset.id = package.asset_id
            AND asset.media_kind = 'software'
            AND asset.storage_root = 'software'
        WHERE candidate.import_operation_id = $operationId
        LIMIT $limit;
        """;

    private readonly IReadOnlyDiagnosticDbContextFactory _contextFactory;

    public EfRecentSoftwareImportService(
        IReadOnlyDiagnosticDbContextFactory contextFactory)
    {
        _contextFactory = contextFactory
            ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
        CancellationToken cancellationToken)
    {
        RecentSoftwareImportPage page = await ReadPageAsync(
                after: null,
                cancellationToken)
            .ConfigureAwait(false);
        return new RecentSoftwareImportSnapshot(
            page.Rows,
            page.HasMore);
    }

    public async Task<RecentSoftwareImportPage> ReadPageAsync(
        RecentSoftwareImportPageCursor? after,
        CancellationToken cancellationToken)
    {
        if (after is not null)
        {
            ArgumentNullException.ThrowIfNull(
                after.StoredImportOperationId);
            if (after.NormalizedCreatedAtUtcTicks is < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(after),
                    "The UTC-tick cursor cannot be negative.");
            }
        }

        string query = after switch
        {
            null => RecentQuery,
            { NormalizedCreatedAtUtcTicks: null } =>
                PageAfterInvalidTimestampQuery,
            _ => PageAfterValidTimestampQuery
        };
        IReadOnlyList<RecentSoftwareImportRow> observed =
            await ReadRowsAsync(
                query,
                RecentSoftwareImportConstants.MaximumRows + 1,
                exactOperationId: null,
                pageCursor: after,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        bool hasMore =
            observed.Count > RecentSoftwareImportConstants.MaximumRows;
        RecentSoftwareImportRow[] rows = observed
            .Take(RecentSoftwareImportConstants.MaximumRows)
            .ToArray();
        RecentSoftwareImportPageCursor? nextCursor =
            hasMore && rows.Length != 0
                ? new RecentSoftwareImportPageCursor(
                    rows[^1].CreatedAtUtc?.UtcTicks,
                    rows[^1].StoredImportOperationId)
                : null;
        return new RecentSoftwareImportPage(
            Array.AsReadOnly(rows),
            hasMore,
            nextCursor);
    }

    public async Task<RecentSoftwareImportRow?> ReadByOperationIdAsync(
        Guid importOperationId,
        CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(
                nameof(importOperationId));
        }
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<RecentSoftwareImportRow> rows =
            await ReadRowsAsync(
                LookupQuery,
                RecentSoftwareImportConstants.MaximumLookupRows,
                importOperationId,
                pageCursor: null,
                cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    private async Task<IReadOnlyList<RecentSoftwareImportRow>> ReadRowsAsync(
        string query,
        int limit,
        Guid? exactOperationId,
        RecentSoftwareImportPageCursor? pageCursor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using MediaDesktopDbContext context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        DbConnection connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        if (connection is not SqliteConnection sqliteConnection)
        {
            throw new InvalidOperationException(
                RecentSoftwareImportConstants.InvalidState);
        }
        sqliteConnection.CreateFunction<string?, long?>(
            UtcTicksFunction,
            ParseProviderDateTimeOffsetUtcTicks,
            isDeterministic: true);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = query;
        DbParameter limitParameter = command.CreateParameter();
        limitParameter.ParameterName = "$limit";
        limitParameter.Value = limit;
        command.Parameters.Add(limitParameter);
        if (exactOperationId is not null)
        {
            DbParameter operationParameter = command.CreateParameter();
            operationParameter.ParameterName = "$operationId";
            operationParameter.Value = exactOperationId.Value;
            command.Parameters.Add(operationParameter);
        }
        if (pageCursor?.NormalizedCreatedAtUtcTicks is long cursorTicks)
        {
            DbParameter ticksParameter = command.CreateParameter();
            ticksParameter.ParameterName = "$cursorCreatedAtUtcTicks";
            ticksParameter.Value = cursorTicks;
            command.Parameters.Add(ticksParameter);
        }
        if (pageCursor is not null)
        {
            DbParameter operationCursorParameter =
                command.CreateParameter();
            operationCursorParameter.ParameterName =
                "$cursorOperationId";
            operationCursorParameter.Value =
                pageCursor.StoredImportOperationId;
            command.Parameters.Add(operationCursorParameter);
        }

        var rawRows = new List<RawRow>(Math.Min(limit, 21));
        await using (DbDataReader reader = await command
                         .ExecuteReaderAsync(cancellationToken)
                         .ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                rawRows.Add(new RawRow(
                    ReadText(reader, 0) ?? string.Empty,
                    ReadText(reader, 1),
                    ReadText(reader, 2),
                    ReadText(reader, 3),
                    NullIfWhiteSpace(ReadText(reader, 4)),
                    ReadText(reader, 5),
                    ReadText(reader, 6),
                    NullIfWhiteSpace(ReadText(reader, 7)),
                    NullIfWhiteSpace(ReadText(reader, 8)),
                    ReadText(reader, 9),
                    ReadText(reader, 10),
                    ReadText(reader, 11),
                    ReadText(reader, 12)));
            }
        }

        var rows = new List<RecentSoftwareImportRow>(rawRows.Count);
        foreach (RawRow row in rawRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(ProjectRow(row));
        }

        return Array.AsReadOnly(rows.ToArray());
    }

    private static RecentSoftwareImportRow ProjectRow(RawRow row)
    {
        var issues = new List<string>();
        Guid? operationId = TryGuid(row.ImportOperationId);
        if (operationId is not Guid validOperationId
            || validOperationId == Guid.Empty)
        {
            issues.Add(
                RecentSoftwareImportConstants.InvalidOperationIdentity);
        }

        Guid? packageId = TryGuid(row.PackageId);
        DateTimeOffset? createdAtUtc = TryTimestamp(row.CreatedAtUtc);
        if (createdAtUtc is null)
        {
            issues.Add(
                RecentSoftwareImportConstants.InvalidCreatedAt);
        }

        DateTimeOffset? committedAtUtc =
            TryTimestamp(row.CommittedAtUtc);
        if (!string.IsNullOrWhiteSpace(row.CommittedAtUtc)
            && committedAtUtc is null)
        {
            issues.Add(
                RecentSoftwareImportConstants.InvalidCommittedAt);
        }

        SoftwareImportState? state = TryState(row.State);
        if (state is null)
        {
            issues.Add(
                RecentSoftwareImportConstants.InvalidState);
        }

        SoftwareImportCommitKnowledge? commitKnowledge =
            TryCommitKnowledge(row.CommitKnowledge);
        if (commitKnowledge is null)
        {
            issues.Add(
                RecentSoftwareImportConstants.InvalidCommitKnowledge);
        }

        SoftwareSourceCleanupState? sourceCleanupState =
            TrySourceCleanupState(row.SourceCleanupState);
        SoftwarePackageSourceKind? sourceKind =
            TrySourceKind(row.SourceKind);

        string? displayName = string.IsNullOrWhiteSpace(
                row.DisplayName)
            ? row.ActualFilename
            : row.DisplayName;
        RecentSoftwareImportResultState resultState =
            Classify(state, commitKnowledge);
        Guid? navigableLibraryAssetId = null;
        Guid? assetId = TryGuid(row.AssetId);
        if (resultState ==
                RecentSoftwareImportResultState.CommittedConfirmed
            && operationId is Guid confirmedOperationId
            && packageId is Guid confirmedPackageId
            && assetId is Guid confirmedAssetId
            && confirmedAssetId != Guid.Empty
            && confirmedOperationId != Guid.Empty
            && confirmedPackageId == confirmedAssetId
            && string.Equals(
                row.LifecycleState,
                "active",
                StringComparison.OrdinalIgnoreCase))
        {
            navigableLibraryAssetId = confirmedAssetId;
        }
        return new RecentSoftwareImportRow(
            row.ImportOperationId,
            operationId,
            packageId,
            createdAtUtc,
            committedAtUtc,
            state,
            commitKnowledge,
            resultState,
            row.ErrorCode,
            Array.AsReadOnly(issues.ToArray()),
            displayName,
            navigableLibraryAssetId)
        {
            SourceCleanupState = sourceCleanupState,
            SourceKind = sourceKind
        };
    }

    public async Task<bool> ValidateLibraryNavigationAsync(
        Guid importOperationId,
        Guid assetId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (importOperationId == Guid.Empty || assetId == Guid.Empty)
            return false;

        await using MediaDesktopDbContext context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        return await (
            from operation in context.SoftwareImportOperations
                .AsNoTracking()
            where operation.ImportOperationId == importOperationId
                && operation.PackageId == assetId
                && operation.State == SoftwareImportState.Committed
                && operation.CommitKnowledge
                    == SoftwareImportCommitKnowledge.Confirmed
            join package in context.SoftwarePackages.AsNoTracking()
                on new
                {
                    operation.ImportOperationId,
                    AssetId = operation.PackageId
                }
                equals new
                {
                    package.ImportOperationId,
                    package.AssetId
                }
            join asset in context.MediaAssets.AsNoTracking()
                on package.AssetId equals asset.Id
            where asset.Id == assetId
                && asset.MediaKind == MediaKind.Software
                && asset.StorageRoot == LibraryStorageRoot.Software
                && asset.LifecycleState == LibraryLifecycleState.Active
            select asset.Id)
            .AnyAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static RecentSoftwareImportResultState Classify(
        SoftwareImportState? state,
        SoftwareImportCommitKnowledge? knowledge)
    {
        if (state is null)
        {
            return RecentSoftwareImportResultState.Unconfirmed;
        }
        if (state == SoftwareImportState.Blocked)
        {
            return RecentSoftwareImportResultState.Blocked;
        }
        if (state == SoftwareImportState.Committed)
        {
            return knowledge == SoftwareImportCommitKnowledge.Confirmed
                ? RecentSoftwareImportResultState.CommittedConfirmed
                : RecentSoftwareImportResultState.Unconfirmed;
        }
        return knowledge == SoftwareImportCommitKnowledge.Unknown
            ? RecentSoftwareImportResultState.Unconfirmed
            : RecentSoftwareImportResultState.NonTerminal;
    }

    private static SoftwareImportState? TryState(string? value) =>
        value?.ToLowerInvariant() switch
        {
            "prepared" => SoftwareImportState.Prepared,
            "stagingassociated" =>
                SoftwareImportState.StagingAssociated,
            "publicationtargetbound" =>
                SoftwareImportState.PublicationTargetBound,
            "committed" => SoftwareImportState.Committed,
            "blocked" => SoftwareImportState.Blocked,
            _ => null
        };

    private static SoftwareImportCommitKnowledge? TryCommitKnowledge(
        string? value) =>
        value?.ToLowerInvariant() switch
        {
            "notattempted" =>
                SoftwareImportCommitKnowledge.NotAttempted,
            "unknown" => SoftwareImportCommitKnowledge.Unknown,
            "confirmed" =>
                SoftwareImportCommitKnowledge.Confirmed,
            _ => null
        };

    private static SoftwareSourceCleanupState? TrySourceCleanupState(
        string? value) =>
        value?.ToLowerInvariant() switch
        {
            "kept" => SoftwareSourceCleanupState.Kept,
            "declined" => SoftwareSourceCleanupState.Declined,
            "completed" => SoftwareSourceCleanupState.Completed,
            "failed" => SoftwareSourceCleanupState.Failed,
            "unknown" => SoftwareSourceCleanupState.Unknown,
            _ => null
        };

    private static SoftwarePackageSourceKind? TrySourceKind(
        string? value) =>
        value?.ToLowerInvariant() switch
        {
            "ziparchive" => SoftwarePackageSourceKind.ZipArchive,
            "directory" => SoftwarePackageSourceKind.Directory,
            _ => null
        };

    private static Guid? TryGuid(string? value) =>
        Guid.TryParse(value, out Guid parsed) ? parsed : null;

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

    private static string? ReadText(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : Convert.ToString(
                reader.GetValue(ordinal),
                CultureInfo.InvariantCulture);

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private sealed record RawRow(
        string ImportOperationId,
        string? PackageId,
        string? State,
        string? CommitKnowledge,
        string? ErrorCode,
        string? CreatedAtUtc,
        string? CommittedAtUtc,
        string? DisplayName,
        string? ActualFilename,
        string? AssetId,
        string? LifecycleState,
        string? SourceCleanupState,
        string? SourceKind);
}
