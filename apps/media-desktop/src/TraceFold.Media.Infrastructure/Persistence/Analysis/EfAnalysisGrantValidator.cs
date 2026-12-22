using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed record AnalysisCurrentTargetsReadResult(
    bool IsReliable,
    IReadOnlyList<AnalysisTargetIdentity> Targets);

internal static class AnalysisGrantCurrentTargetReader
{
    internal static async ValueTask<AnalysisCurrentTargetsReadResult>
        ReadAsync(
            MediaDesktopDbContext context,
            Guid spaceId,
            IEnumerable<Guid> requestedAssetIds,
            CancellationToken cancellationToken)
    {
        Guid[] assetIds = requestedAssetIds.Distinct().ToArray();
        if (assetIds.Length == 0)
        {
            return new(IsReliable: false, Targets: []);
        }

        var rows = await context.MediaAssets
            .AsNoTracking()
            .Where(row =>
                row.LifecycleState == LibraryLifecycleState.Active
                && assetIds.Contains(row.Id))
            .Select(row => new
            {
                row.Id,
                row.Size,
                row.MediaKind,
                row.Sha256,
                row.MetadataVersion,
                row.LifecycleVersion
            })
            .ToListAsync(cancellationToken);
        if (rows.Any(row =>
                !Enum.IsDefined(typeof(MediaKind), row.MediaKind)))
        {
            return new(IsReliable: false, Targets: []);
        }

        Guid[] comicAssetIds = rows
            .Where(row => row.MediaKind == MediaKind.Comic)
            .Select(row => row.Id)
            .ToArray();
        Dictionary<Guid, long> comicOrderVersions =
            await ReadComicOrderVersionsAsync(
                context,
                rows
                    .Where(row => row.MediaKind == MediaKind.Comic)
                    .ToDictionary(
                        row => row.Id,
                        row => (row.Size, row.Sha256)),
                comicAssetIds,
                cancellationToken);
        if (comicOrderVersions.Count != comicAssetIds.Length)
        {
            return new(IsReliable: false, Targets: []);
        }

        AnalysisTargetIdentity[] targets = rows
            .Select(row =>
                AnalysisTargetIdentity.Create(
                    spaceId,
                    row.Id,
                    row.Sha256,
                    row.MetadataVersion,
                    row.MediaKind == MediaKind.Comic
                        ? comicOrderVersions[row.Id]
                        : null,
                    row.LifecycleVersion))
            .ToArray();
        return new(IsReliable: true, Targets: targets);
    }

    private static async ValueTask<Dictionary<Guid, long>>
        ReadComicOrderVersionsAsync(
            MediaDesktopDbContext context,
            IReadOnlyDictionary<Guid, (long Size, string Sha256)> assets,
            Guid[] comicAssetIds,
            CancellationToken cancellationToken)
    {
        if (comicAssetIds.Length == 0)
        {
            return new Dictionary<Guid, long>();
        }

        var volumes = await context.ComicVolumes
            .AsNoTracking()
            .Where(row =>
                comicAssetIds.Contains(row.AssetId)
                && row.VolumeState == "active"
                && row.ActiveSourceVersionId != null)
            .Select(row => new
            {
                row.AssetId,
                SourceVersionId = row.ActiveSourceVersionId
            })
            .ToListAsync(cancellationToken);
        if (volumes.Count != comicAssetIds.Length
            || volumes.Any(row => row.SourceVersionId is null))
        {
            return new Dictionary<Guid, long>();
        }

        Guid[] sourceVersionIds = volumes
            .Select(row => row.SourceVersionId!.Value)
            .Distinct()
            .ToArray();
        if (sourceVersionIds.Length != volumes.Count)
        {
            return new Dictionary<Guid, long>();
        }

        var sourceVersions = await context.ComicSourceVersions
            .AsNoTracking()
            .Where(row => sourceVersionIds.Contains(row.Id))
            .Select(row => new
            {
                row.Id,
                row.ComicAssetId,
                row.SourceSha256,
                row.SourceLength,
                row.OrderVersion,
                row.CurrentOrderSnapshotId,
                row.RetiredAtUtc
            })
            .ToListAsync(cancellationToken);
        if (sourceVersions.Count != sourceVersionIds.Length
            || sourceVersions.Any(row =>
                row.RetiredAtUtc is not null
                || row.CurrentOrderSnapshotId is null))
        {
            return new Dictionary<Guid, long>();
        }

        Guid[] snapshotIds = sourceVersions
            .Select(row => row.CurrentOrderSnapshotId!.Value)
            .Distinct()
            .ToArray();
        var snapshots = await context.ComicOrderSnapshots
            .AsNoTracking()
            .Where(row => snapshotIds.Contains(row.Id))
            .Select(row => new
            {
                row.Id,
                row.SourceVersionId,
                row.SupersededAtUtc
            })
            .ToListAsync(cancellationToken);
        if (snapshots.Count != snapshotIds.Length
            || snapshots.Any(row => row.SupersededAtUtc is not null))
        {
            return new Dictionary<Guid, long>();
        }

        var sourceById = sourceVersions.ToDictionary(row => row.Id);
        var snapshotById = snapshots.ToDictionary(row => row.Id);
        var result = new Dictionary<Guid, long>(comicAssetIds.Length);
        foreach (var volume in volumes)
        {
            Guid sourceVersionId = volume.SourceVersionId!.Value;
            if (!sourceById.TryGetValue(sourceVersionId, out var source)
                || source.ComicAssetId != volume.AssetId
                || source.CurrentOrderSnapshotId is not Guid snapshotId
                || !snapshotById.TryGetValue(snapshotId, out var snapshot)
                || snapshot.SourceVersionId != sourceVersionId
                || !assets.TryGetValue(volume.AssetId, out var asset)
                || source.OrderVersion <= 0
                || source.SourceLength != asset.Size
                || !string.Equals(
                    source.SourceSha256,
                    asset.Sha256,
                    StringComparison.Ordinal)
                || !result.TryAdd(volume.AssetId, source.OrderVersion))
            {
                return new Dictionary<Guid, long>();
            }
        }
        return result;
    }
}

internal sealed record AnalysisConsentApprovalReadResult(
    AnalysisConsentSourceHeadReadResult HeadRead,
    AnalysisConsentOperationReadResult ReceiptRead,
    Exception? PrimaryCause = null);

internal static class AnalysisConsentApprovalReader
{
    private const string HeadReadUnknown =
        "analysis.consent.persistence.head_unknown";
    private const string OperationReadUnknown =
        "analysis.consent.persistence.operation_unknown";
    private const string CrossSpace =
        "analysis.consent.persistence.cross_space";
    private const string OperationSourceMismatch =
        "analysis.consent.persistence.operation_source_mismatch";

    internal static async ValueTask<AnalysisConsentApprovalReadResult>
        ReadAsync(
            MediaDesktopDbContext context,
            AnalysisConsentSourceKey source,
            CancellationToken cancellationToken)
    {
        AnalysisConsentSourceHeadPersistenceRow? headRow =
            await context
                .Set<AnalysisConsentSourceHeadPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.SpaceId == source.SpaceId
                        && row.SourceKind == StorageSourceKind(
                            source.Kind)
                        && row.SourceId == source.SourceId,
                    cancellationToken);
        if (headRow is null)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.KnownAbsent(),
                AnalysisConsentOperationReadResult.KnownAbsent());
        }

        AnalysisConsentSourceHead head;
        try
        {
            head = AnalysisConsentSourcePersistenceRowCodec
                .DecodeHead(headRow);
        }
        catch (AnalysisPersistenceRowException exception)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Unknown(
                    HeadReadUnknown),
                AnalysisConsentOperationReadResult.Unknown(
                    OperationReadUnknown),
                exception);
        }

        if (head.State != AnalysisConsentHeadState.Active)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.KnownAbsent());
        }

        if (head.ApprovalOperationId is not Guid operationId)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Unknown(
                    OperationReadUnknown));
        }

        Guid? ownerSpaceId =
            await context
                .Set<AnalysisConsentSourceOperationPersistenceRow>()
                .AsNoTracking()
                .Where(row => row.OperationId == operationId)
                .Select(row => (Guid?)row.SpaceId)
                .SingleOrDefaultAsync(cancellationToken);
        if (ownerSpaceId is not Guid owner)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Unknown(
                    OperationReadUnknown));
        }
        if (owner != source.SpaceId)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Unknown(
                    CrossSpace));
        }

        AnalysisConsentSourceOperationPersistenceRow? operationRow =
            await context
                .Set<AnalysisConsentSourceOperationPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.OperationId == operationId
                        && row.SpaceId == source.SpaceId,
                    cancellationToken);
        if (operationRow is null)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Unknown(
                    OperationReadUnknown));
        }
        if (operationRow.SourceKind
                != StorageSourceKind(source.Kind)
            || operationRow.SourceId != source.SourceId)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Unknown(
                    OperationSourceMismatch));
        }

        try
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Found(
                    AnalysisConsentSourcePersistenceRowCodec
                        .DecodeOperation(operationRow)));
        }
        catch (AnalysisPersistenceRowException exception)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Unknown(
                    OperationReadUnknown),
                exception);
        }
    }

    private static string StorageSourceKind(
        AnalysisGrantSourceKind kind) =>
        kind.ToString().ToLowerInvariant();
}

internal static class AnalysisConsentGrantWindow
{
    internal static bool Matches(
        AnalysisGrant grant,
        AnalysisConsentSourceHead head,
        AnalysisConsentOperationReceipt approvalReceipt,
        DateTimeOffset evaluatedAtUtc)
    {
        if (head.State != AnalysisConsentHeadState.Active
            || head.ApprovedScope is not AnalysisConsentScope scope
            || approvalReceipt.Kind
                != AnalysisConsentOperationKind.Confirm)
        {
            return false;
        }
        return approvalReceipt.RecordedAtUtc <= grant.IssuedAtUtc
            && scope.TimePolicy.StartsAtUtc <= grant.IssuedAtUtc
            && grant.IssuedAtUtc <= evaluatedAtUtc
            && evaluatedAtUtc < grant.ExpiresAtUtc
            && grant.ExpiresAtUtc <= scope.TimePolicy.ExpiresAtUtc;
    }

    internal static bool MatchesBinding(
        AnalysisGrant grant,
        AnalysisConsentGrantBinding binding) =>
        grant.Source == binding.GrantSource
        && grant.AuthorizationRevision
            == binding.AuthorizationRevision
        && grant.Target == binding.CurrentTarget
        && grant.Locator == binding.Locator
        && grant.Capabilities.Contains(binding.Capability)
        && grant.RevocationGeneration
            == binding.CurrentGeneration.RevocationGeneration;
}

/// <summary>
/// Space-bound grant validator. One explicit read transaction captures the
/// grant record, current source generation, source-local consent head,
/// immutable confirmation receipt and current target state. A Valid result is
/// finalized after resource release with a non-regressing clock and both grant
/// and approved-scope expiry checks. It is historical authorization only;
/// later job/artifact writes must repeat their own scope and state checks in
/// the protected transaction.
/// </summary>
internal sealed class EfAnalysisGrantValidator :
    IAnalysisGrantValidator
{
    private const string SpaceAccessUnavailable =
        "analysis.grant.validation_space_access_unavailable";
    private const string SpaceAccessInvalid =
        "analysis.grant.validation_space_access_invalid";
    private const string ValidationUnknown =
        "analysis.grant.validation_unknown";
    private const string ValidationCleanupUnknown =
        "analysis.grant.validation_cleanup_unknown";

    private readonly SpaceId _spaceId;
    private readonly IAnalysisGrantPersistenceSpaceGate _spaceGate;
    private readonly TimeProvider _timeProvider;

    internal EfAnalysisGrantValidator(
        SpaceId spaceId,
        IAnalysisGrantPersistenceSpaceGate spaceGate,
        TimeProvider? timeProvider = null)
    {
        if (!spaceId.IsAssigned)
        {
            throw new ArgumentException(
                "An assigned analysis space binding is required.",
                nameof(spaceId));
        }
        _spaceId = spaceId;
        _spaceGate = spaceGate
            ?? throw new ArgumentNullException(nameof(spaceGate));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async ValueTask<AnalysisGrantValidationResult> ValidateAsync(
        AnalysisGrantValidationRequest request,
        CancellationToken cancellationToken) =>
        (await ValidateExecutionAsync(request, cancellationToken)).Result;

    internal async ValueTask<
        AnalysisGrantExecutionResult<AnalysisGrantValidationResult>>
        ValidateExecutionAsync(
            AnalysisGrantValidationRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capture = new AnalysisGrantExecutionCapture();
        AnalysisGrantValidationResult result;
        try
        {
            result = await ValidateCoreAsync(
                request,
                capture,
                cancellationToken);
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            capture.ObservePrimary(ValidationUnknown, exception);
            if (capture.CleanupFailures.Count == 0)
            {
                throw;
            }
            result = Unknown(
                ValidationUnknown,
                null,
                null,
                default);
        }
        catch (Exception exception)
        {
            capture.ObservePrimary(ValidationUnknown, exception);
            result = Unknown(
                ValidationUnknown,
                null,
                null,
                default);
        }
        if (capture.CleanupFailures.Count > 0)
        {
            string reasonCode =
                result.ReasonCode
                ?? capture.PrimaryCode
                ?? ValidationUnknown;
            result = Unknown(
                reasonCode,
                result.CurrentSourceRevision,
                result.CurrentRevocationGeneration,
                result.EvaluatedAtUtc);
        }
        return new(
            result,
            capture.BuildDiagnostic(
                result.ReasonCode ?? ValidationUnknown));
    }

    private async ValueTask<AnalysisGrantValidationResult>
        ValidateCoreAsync(
            AnalysisGrantValidationRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        DateTimeOffset evaluatedAtUtc = default;
        try
        {
            evaluatedAtUtc = _timeProvider.GetUtcNow();
            AnalysisGrantValidationResult? requestFailure =
                AnalysisGrantTransactionValidator.ValidateRequest(
                    request,
                    _spaceId,
                    evaluatedAtUtc);
            if (requestFailure is not null)
                return requestFailure;

            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(
                    cancellationToken,
                    capture);
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return Unknown(
                    access.ReasonCode ?? SpaceAccessUnavailable,
                    null,
                    null,
                    evaluatedAtUtc);
            }

            AnalysisGrantTransactionValidation validation;
            {
                await using var spaceScope =
                    new AnalysisGrantExecutionScope<
                        IAnalysisGrantPersistenceSpaceUse>(
                        spaceUse,
                        AnalysisGrantExecutionCleanupStage.SpaceUse,
                        capture);
                await using var contextScope =
                    new AnalysisGrantExecutionScope<
                        IAnalysisGrantPersistenceContextUse>(
                        await spaceUse.OpenContextAsync(cancellationToken),
                        AnalysisGrantExecutionCleanupStage.ContextUse,
                        capture);
                IAnalysisGrantPersistenceContextUse contextUse =
                    contextScope.Value;
                MediaDesktopDbContext context = contextUse.Context;
                SqliteConnection connection =
                    context.Database.GetDbConnection() as SqliteConnection
                    ?? throw new InvalidOperationException(
                        "Analysis grant validation requires its SQLite "
                        + "context connection.");
                await using var connectionScope =
                    new AnalysisGrantExecutionScope<SqliteConnectionLease>(
                        new SqliteConnectionLease(connection),
                        AnalysisGrantExecutionCleanupStage.Connection,
                        capture);
                SqliteConnectionLease connectionLease = connectionScope.Value;
                await connectionLease.OpenAsync(cancellationToken);
                // SQLite otherwise opens Serializable with BEGIN IMMEDIATE.
                // Validation is read-only and must not reserve a write lock.
                await using var transactionScope =
                    new AnalysisGrantExecutionScope<SqliteTransaction>(
                        connection.BeginTransaction(
                            IsolationLevel.Serializable,
                            deferred: true),
                        AnalysisGrantExecutionCleanupStage.Transaction,
                        capture);
                SqliteTransaction transaction = transactionScope.Value;
                // Keep every EF query on the same connection and snapshot.
                await using var enlistedScope =
                    new AnalysisGrantExecutionScope<IDbContextTransaction>(
                        await context.Database.UseTransactionAsync(
                            transaction,
                            cancellationToken)
                        ?? throw new InvalidOperationException(
                            "The analysis validation transaction could not be "
                            + "enlisted on the context."),
                        AnalysisGrantExecutionCleanupStage.Transaction,
                        capture);
                validation = await AnalysisGrantTransactionValidator
                    .ValidateAsync(
                        context,
                        enlistedScope.Value,
                        _spaceId,
                        request,
                        evaluatedAtUtc,
                        capture,
                        cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            AnalysisGrantValidationResult result = validation.Result;
            DateTimeOffset? scopeExpiresAtUtc =
                validation.ScopeExpiresAtUtc;
            if (capture.CleanupFailures.Count > 0)
            {
                if (result is
                    {
                        Status: not AnalysisGrantValidationStatus.Valid,
                        ReasonCode: string businessReason
                    })
                {
                    capture.ObservePrimary(businessReason, cause: null);
                }
                string reasonCode =
                    result?.ReasonCode
                    ?? capture.PrimaryCode
                    ?? ValidationCleanupUnknown;
                return Unknown(
                    reasonCode,
                    result?.CurrentSourceRevision,
                    result?.CurrentRevocationGeneration,
                    result?.EvaluatedAtUtc ?? evaluatedAtUtc);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (result.Status == AnalysisGrantValidationStatus.Valid)
            {
                DateTimeOffset finalEvaluatedAtUtc =
                    _timeProvider.GetUtcNow();
                result = AnalysisGrantTransactionValidator.FinalizePostTime(
                    result,
                    scopeExpiresAtUtc,
                    evaluatedAtUtc,
                    finalEvaluatedAtUtc);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return result;
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            capture.ObservePrimary(
                ValidationUnknown,
                exception);
            throw;
        }
        catch (Exception exception)
        {
            capture.ObservePrimary(
                ValidationUnknown,
                exception);
            return Unknown(
                ValidationUnknown,
                null,
                null,
                evaluatedAtUtc);
        }
    }

    private async ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>>
        AcquireSpaceUseAsync(
            CancellationToken cancellationToken,
            AnalysisGrantExecutionCapture capture)
    {
        IAnalysisGrantPersistenceSpaceUse? owned = null;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> result =
                await _spaceGate.AcquireAsync(
                    _spaceId,
                    cancellationToken);
            if (result.Status
                == AnalysisGrantPersistenceGateStatus.Verified)
            {
                owned = result.Value;
                if (owned is null || !ValidSpaceUse(owned))
                {
                    capture.ObservePrimary(
                        SpaceAccessInvalid,
                        cause: null);
                    return AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceSpaceUse>.Unknown(
                            SpaceAccessInvalid);
                }
                IAnalysisGrantPersistenceSpaceUse accepted = owned;
                owned = null;
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Verified(
                        accepted);
            }
            if (result.Value is
                IAnalysisGrantPersistenceSpaceUse rejected)
            {
                owned = rejected;
                capture.ObservePrimary(
                    result.ReasonCode ?? SpaceAccessUnavailable,
                    cause: null);
            }
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    result.ReasonCode ?? SpaceAccessUnavailable);
        }
        finally
        {
            if (owned is not null)
            {
                try
                {
                    await owned.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    capture.AddCleanup(
                        AnalysisGrantExecutionCleanupStage.SpaceUse,
                        exception);
                }
            }
        }
    }

    private bool ValidSpaceUse(
        IAnalysisGrantPersistenceSpaceUse use)
    {
        SpaceContext context = use.Context;
        IRootClaimLease lease = use.ManagedLease;
        return context is not null
            && use.DatabaseIdentity is not null
            && lease is not null
            && context.SpaceId == _spaceId
            && lease.Context.SpaceId == _spaceId
            && lease.Reference.SpaceId == _spaceId
            && lease.Context.DescriptorSha256
                == context.DescriptorSha256
            && lease.Reference.RootIdentity
                == context.DataRoot.Identity;
    }

    private sealed class SqliteConnectionLease : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private bool _openedByLease;
        private int _disposed;

        public SqliteConnectionLease(SqliteConnection connection)
        {
            _connection = connection
                ?? throw new ArgumentNullException(nameof(connection));
        }

        public async ValueTask OpenAsync(
            CancellationToken cancellationToken)
        {
            if (_connection.State == ConnectionState.Open)
            {
                return;
            }
            if (_connection.State != ConnectionState.Closed)
            {
                throw new InvalidOperationException(
                    "The analysis SQLite connection is not open or closed.");
            }
            try
            {
                await _connection.OpenAsync(cancellationToken);
                _openedByLease = true;
            }
            catch
            {
                _openedByLease =
                    _connection.State != ConnectionState.Closed;
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_openedByLease
                || Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }
            if (_connection.State != ConnectionState.Closed)
            {
                await _connection.CloseAsync();
            }
        }
    }

    private static AnalysisGrantValidationResult Unknown(
        string reasonCode,
        long? currentSourceRevision,
        long? currentRevocationGeneration,
        DateTimeOffset evaluatedAtUtc) =>
        new(
            AnalysisGrantValidationStatus.Unknown,
            ValidatedGrant: null,
            currentSourceRevision,
            currentRevocationGeneration,
            evaluatedAtUtc,
            reasonCode);
}
