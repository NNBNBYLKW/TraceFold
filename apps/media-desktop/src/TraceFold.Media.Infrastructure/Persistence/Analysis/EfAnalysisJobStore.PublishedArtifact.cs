using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed partial class EfAnalysisJobStore
{
    private const string PublishedReadInvalidRequest =
        "analysis.artifact.published_read.invalid_request";
    private const string PublishedReadModelUnavailable =
        "analysis.artifact.published_read.model_unavailable";
    private const string PublishedReadArtifactUnavailable =
        "analysis.artifact.published_read.artifact_unavailable";
    private const string PublishedReadManualUnavailable =
        "analysis.artifact.published_read.manual_unavailable";
    private const string PublishedReadTupleConflict =
        "analysis.artifact.published_read.tuple_conflict";
    private const string PublishedReadBindingConflict =
        "analysis.artifact.published_read.binding_conflict";
    private const string PublishedReadNotFound =
        "analysis.artifact.published_read.not_found";
    private const string PublishedReadStale =
        "analysis.artifact.published_read.stale";
    private const string PublishedReadClockInvalid =
        "analysis.artifact.published_read.clock_invalid";
    private const string PublishedReadAuthorityExpired =
        "analysis.artifact.published_read.authority_expired";
    private const string PublishedReadCancelled =
        "analysis.artifact.published_read.cancelled";
    private const string PublishedReadUnknown =
        "analysis.artifact.published_read.unknown";

    /// <summary>
    /// Resolves one current publication tuple under a fresh Grant/source/
    /// restore/revocation, complete current target, Manual and creator-selection
    /// checks. The retained space/context and one deferred SQLite read
    /// transaction own every check. Historical acknowledgements and creator
    /// grants are not current authority.
    /// </summary>
    internal async Task<AnalysisArtifactReadResult> FindPublishedAsync(
        AnalysisAuthorizedArtifactLookupRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request is null)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                PublishedReadInvalidRequest);
        }
        if (request.Authorization.Target.SpaceId != _spaceId.Value
            || request.ExpectedSourceGeneration.SpaceId != _spaceId.Value)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unauthorized,
                SpaceMismatch);
        }

        var capture = new AnalysisGrantExecutionCapture();
        AnalysisArtifactReadResult result = PublishedReadFailure(
            AnalysisArtifactAccessReadStatus.Unknown,
            PublishedReadUnknown);
        var authorityState = new PublishedReadAuthorityState();
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(
                    cancellationToken,
                    capture);
            spaceUse = access.Value;
            if (access.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized)
            {
                string reason = access.ReasonCode ?? SpaceAccessUnavailable;
                capture.ObservePrimary(reason, cause: null);
                result = PublishedReadFailure(
                    AnalysisArtifactAccessReadStatus.Unauthorized,
                    reason);
            }
            else if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || spaceUse is null)
            {
                string reason = access.ReasonCode ?? SpaceAccessUnavailable;
                capture.ObservePrimary(reason, cause: null);
                result = PublishedReadFailure(
                    AnalysisArtifactAccessReadStatus.Unknown,
                    reason);
            }
            else
            {
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                SqliteConnection connection =
                    context.Database.GetDbConnection() as SqliteConnection
                    ?? throw new InvalidOperationException(
                        "Published artifact reads require a SQLite context.");
                await using var connectionScope =
                    new AnalysisGrantExecutionScope<
                        PublishedReadConnectionLease>(
                        new PublishedReadConnectionLease(connection),
                        AnalysisGrantExecutionCleanupStage.Connection,
                        capture);
                await connectionScope.Value.OpenAsync(cancellationToken);
                await using var transactionScope =
                    new AnalysisGrantExecutionScope<SqliteTransaction>(
                        connection.BeginTransaction(
                            IsolationLevel.Serializable,
                            deferred: true),
                        AnalysisGrantExecutionCleanupStage.Transaction,
                        capture);
                await using var enlistedScope =
                    new AnalysisGrantExecutionScope<
                        IDbContextTransaction>(
                        await context.Database.UseTransactionAsync(
                            transactionScope.Value,
                            cancellationToken)
                        ?? throw new InvalidOperationException(
                            "The publication read transaction could not be "
                            + "enlisted on the context."),
                        AnalysisGrantExecutionCleanupStage.Transaction,
                        capture);
                result = await FindPublishedCoreAsync(
                    context,
                    enlistedScope.Value,
                    request,
                    capture,
                    authorityState,
                    cancellationToken);
                if (authorityState.Authorization is not null
                    && result.Status is
                        AnalysisArtifactAccessReadStatus.Found
                        or AnalysisArtifactAccessReadStatus.Stale
                        or AnalysisArtifactAccessReadStatus.NotFound)
                {
                    JobAuthorizationCheck workEndAuthorization =
                        authorityState.Authorization;
                    authorityState.CancellationObserved =
                        cancellationToken.IsCancellationRequested;
                    DateTimeOffset? workEndTime = GetTrustedNow();
                    if (workEndTime is not DateTimeOffset workEndNow
                        || workEndNow
                            < workEndAuthorization.EvaluatedAtUtc)
                    {
                        const string reason = PublishedReadClockInvalid;
                        capture.ObservePrimary(reason, cause: null);
                        result = PublishedReadFailure(
                            AnalysisArtifactAccessReadStatus.Unknown,
                            reason);
                    }
                    else if (workEndAuthorization.Grant is null
                        || workEndAuthorization.ScopeExpiresAtUtc is null)
                    {
                        capture.ObservePrimary(
                            PublishedReadUnknown,
                            cause: null);
                        result = PublishedReadFailure(
                            AnalysisArtifactAccessReadStatus.Unknown,
                            PublishedReadUnknown);
                    }
                    else if (!AuthorizationWindowCurrent(
                            workEndAuthorization,
                            workEndNow))
                    {
                        capture.ObservePrimary(
                            PublishedReadAuthorityExpired,
                            cause: null);
                        result = PublishedReadFailure(
                            AnalysisArtifactAccessReadStatus.Unauthorized,
                            PublishedReadAuthorityExpired);
                    }
                    else
                    {
                        authorityState.WorkEndTimeUtc = workEndNow;
                    }
                }
            }
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            capture.ObservePrimary(PublishedReadUnknown, exception);
            result = PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                PublishedReadUnknown);
        }
        catch (Exception exception)
        {
            string reason = UnknownReason(
                exception,
                PublishedReadUnknown);
            capture.ObservePrimary(reason, exception);
            result = PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                reason);
        }
        finally
        {
            await TryDisposeAsync(
                contextUse,
                AnalysisGrantExecutionCleanupStage.ContextUse,
                capture);
            await TryDisposeAsync(
                spaceUse,
                AnalysisGrantExecutionCleanupStage.SpaceUse,
                capture);
        }

        if (capture.PrimaryCause is OperationCanceledException cancellation
            && cancellationToken.IsCancellationRequested
            && capture.CleanupFailures.Count == 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(cancellation)
                .Throw();
        }
        bool cancellationRequested =
            authorityState.CancellationObserved
            || cancellationToken.IsCancellationRequested;
        if (capture.CleanupFailures.Count == 0)
        {
            if (cancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        if (capture.CleanupFailures.Count > 0)
        {
            if (capture.PrimaryCode is null
                && result.ReasonCode is not null)
            {
                ObserveReason(result, value => value.ReasonCode, capture);
            }
            if (cancellationRequested
                && capture.PrimaryCode is null)
            {
                capture.ObservePrimary(
                    PublishedReadCancelled,
                    new OperationCanceledException(cancellationToken));
            }
            result = PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                capture.PrimaryCode
                    ?? result.ReasonCode
                    ?? PublishedReadUnknown);
            await NotifyDiagnosticAsync(
                nameof(FindPublishedAsync),
                operationId: null,
                result.ReasonCode,
                capture);
            return result;
        }
        if (authorityState.Authorization
                is JobAuthorizationCheck finalAuthorization
            && result.Status is
                AnalysisArtifactAccessReadStatus.Found
                or AnalysisArtifactAccessReadStatus.Stale
                or AnalysisArtifactAccessReadStatus.NotFound)
        {
            try
            {
                DateTimeOffset? workEndTime =
                    authorityState.WorkEndTimeUtc;
                if (workEndTime is not DateTimeOffset workEndNow)
                {
                    result = PublishedReadFailure(
                        AnalysisArtifactAccessReadStatus.Unknown,
                        PublishedReadClockInvalid);
                }
                else
                {
                    DateTimeOffset? finalTime = GetTrustedNow();
                    if (finalTime is not DateTimeOffset finalNow
                        || finalNow < workEndNow)
                    {
                        result = PublishedReadFailure(
                            AnalysisArtifactAccessReadStatus.Unknown,
                            PublishedReadClockInvalid);
                    }
                    else if (!AuthorizationWindowCurrent(
                            finalAuthorization,
                            finalNow))
                    {
                        result = PublishedReadFailure(
                            AnalysisArtifactAccessReadStatus.Unauthorized,
                            PublishedReadAuthorityExpired);
                    }
                }
            }
            catch (Exception exception)
            {
                string reason = UnknownReason(
                    exception,
                    PublishedReadUnknown);
                capture.ObservePrimary(reason, exception);
                result = PublishedReadFailure(
                    AnalysisArtifactAccessReadStatus.Unknown,
                    reason);
            }
        }
        ObserveReason(result, value => value.ReasonCode, capture);
        if (result.Status == AnalysisArtifactAccessReadStatus.Found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        await NotifyDiagnosticAsync(
            nameof(FindPublishedAsync),
            operationId: null,
            result.ReasonCode,
            capture);
        return result;
    }

    private async Task<AnalysisArtifactReadResult>
        FindPublishedCoreAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisAuthorizedArtifactLookupRequest request,
            AnalysisGrantExecutionCapture capture,
            PublishedReadAuthorityState authorityState,
            CancellationToken cancellationToken)
    {
        if (!PublishedReadModelsAvailable(context))
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                PublishedReadModelUnavailable);
        }
        AnalysisManualModelAvailability manualAvailability =
            AnalysisManualTransactionReader.CheckModel(context);
        if (!manualAvailability.IsAvailable)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                manualAvailability.ReasonCode
                    ?? PublishedReadManualUnavailable);
        }

        JobAuthorizationCheck authorization =
            await ValidateAuthorizationAsync(
                context,
                transaction,
                request.Authorization,
                request.ExpectedSourceGeneration,
                capture,
                cancellationToken);
        if (!authorization.IsValid)
        {
            return PublishedReadFailure(
                authorization.Status
                    == AnalysisGrantValidationStatus.Unknown
                    ? AnalysisArtifactAccessReadStatus.Unknown
                    : AnalysisArtifactAccessReadStatus.Unauthorized,
                authorization.ReasonCode ?? AuthorizationRejected);
        }
        authorityState.Authorization = authorization;
        if (OutputKind(request.Authorization.Capability)
            != request.Key.Kind)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unauthorized,
                PublishedReadBindingConflict);
        }

        PublicationRowsReadResult rows =
            await ReadPublicationRowsAsync(
                context,
                request.Key,
                cancellationToken);
        if (rows.FailureReason is not null)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                rows.FailureReason);
        }
        if (rows.PublicationRow is null)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.NotFound,
                PublishedReadNotFound);
        }

        AnalysisArtifactPersistenceRow[] artifactRows = await context
            .Set<AnalysisArtifactPersistenceRow>()
            .AsNoTracking()
            .Where(row =>
                row.ArtifactId == rows.PublicationRow.ArtifactId)
            .Take(2)
            .ToArrayAsync(cancellationToken);
        if (artifactRows.Length != 1)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                PublishedReadArtifactUnavailable);
        }

        AnalysisArtifact artifact =
            AnalysisArtifactPersistenceRowCodec.Decode(
                artifactRows[0]);
        AnalysisArtifactPublicationRecord publication =
            AnalysisArtifactPersistenceRowCodec.DecodePublication(
                rows.PublicationRow,
                artifact);
        if (!MatchesRequestedPublicationKey(
                request.Key,
                artifact,
                publication))
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                PublishedReadTupleConflict);
        }

        if (artifact.Intent.SpaceId != _spaceId.Value)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                PublishedReadTupleConflict);
        }
        if (artifact.Intent.AssetId
                != request.Authorization.Target.AssetId
            || artifact.Intent.Locator != request.Authorization.Locator
            || artifact.Intent.Processor.Capability
                != request.Authorization.Capability
            || OutputKind(artifact.Intent.Processor.Capability)
                != request.Key.Kind)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unauthorized,
                PublishedReadBindingConflict);
        }

        PublicationResolution lineageFailure =
            await ValidateArtifactLineageAsync(
                context,
                artifact,
                artifact.ArtifactId,
                isNewPublication: false,
                cancellationToken);
        if (lineageFailure.FailureStatus is not null)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                lineageFailure.FailureReason
                    ?? PublishedReadTupleConflict);
        }

        PublicationResolution? relationFailure =
            await ValidatePublishedReadSourceRelationsAsync(
                context,
                artifactRows[0],
                publication,
                cancellationToken);
        if (relationFailure is not null)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                relationFailure.FailureReason
                    ?? PublishedReadTupleConflict);
        }

        AnalysisManualTransactionReadResult<AnalysisManualTransactionState>
            manual = await AnalysisManualTransactionReader.ReadStateAsync(
                context,
                transaction,
                new AnalysisManualScope(
                    artifact.Intent.SpaceId,
                    artifact.Intent.AssetId,
                    artifact.Kind,
                    artifact.Intent.Locator),
                cancellationToken);
        if (manual.Status != AnalysisManualTransactionReadStatus.Found
            || manual.Value is not AnalysisManualTransactionState manualState)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Unknown,
                manual.ReasonCode ?? PublishedReadManualUnavailable);
        }

        bool requestedManualMatches = string.Equals(
            manualState.ManualStateFingerprint,
            request.ExpectedManualStateFingerprint,
            StringComparison.OrdinalIgnoreCase);
        bool storedManualMatches = string.Equals(
            manualState.ManualStateFingerprint,
            publication.ManualStateFingerprint,
            StringComparison.OrdinalIgnoreCase);
        if (artifact.State != AnalysisArtifactState.Fresh
            || !artifact.Intent.MatchesCurrentInput(
                request.Authorization.Target)
            || !requestedManualMatches
            || !storedManualMatches)
        {
            return PublishedReadFailure(
                AnalysisArtifactAccessReadStatus.Stale,
                PublishedReadStale);
        }

        return new AnalysisArtifactReadResult(
            AnalysisArtifactAccessReadStatus.Found,
            publication,
            ReasonCode: null);
    }

    private async Task<PublicationResolution?>
        ValidatePublishedReadSourceRelationsAsync(
            MediaDesktopDbContext context,
            AnalysisArtifactPersistenceRow artifactRow,
            AnalysisArtifactPublicationRecord publication,
            CancellationToken cancellationToken)
    {
        if (publication.CreatorJobId != publication.Artifact.JobId)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublishedReadTupleConflict);
        }

        StoredJobReadResult creatorRead = await ReadStoredJobAsync(
            context,
            publication.CreatorJobId,
            trackChanges: false,
            cancellationToken);
        if (creatorRead.Status == StoredJobReadStatus.Unknown)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                creatorRead.ReasonCode ?? PublishedReadUnknown);
        }
        if (creatorRead.Job is not StoredJob creator
            || creator.Snapshot.Job.JobId != publication.CreatorJobId
            || creator.Snapshot.Job.State != AnalysisJobState.Completed
            || creator.Snapshot.Job.ReasonCode is not null
            || creator.Snapshot.Job.ArtifactId
                != publication.Artifact.ArtifactId
            || creator.Snapshot.Job.Intent
                != publication.Artifact.Intent
            || !MatchesCreatorSourceTarget(
                artifactRow,
                creator.Snapshot.Authorization.Target)
            || OutputKind(creator.Snapshot.Job.Intent.Processor.Capability)
                != publication.Artifact.Kind
            || creator.Snapshot.Job.UpdatedAtUtc
                != publication.PublishedAtUtc)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublishedReadTupleConflict);
        }

        AnalysisArtifactSelectionPersistenceRow[] selectionRows =
            await context
                .Set<AnalysisArtifactSelectionPersistenceRow>()
                .AsNoTracking()
                .Where(row => row.JobId == publication.CreatorJobId)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        if (selectionRows.Length != 1
            || selectionRows[0].SelectedAtUtc
                != publication.PublishedAtUtc)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublishedReadTupleConflict);
        }
        AnalysisArtifactPersistenceRowCodec.ValidateSelection(
            selectionRows[0],
            publication.Artifact);
        return null;
    }

    private static bool MatchesCreatorSourceTarget(
        AnalysisArtifactPersistenceRow artifactRow,
        AnalysisTargetIdentity creatorTarget) =>
        artifactRow.IntentSpaceId == creatorTarget.SpaceId
        && artifactRow.IntentAssetId == creatorTarget.AssetId
        && string.Equals(
            artifactRow.IntentSourceSha256,
            creatorTarget.SourceSha256,
            StringComparison.OrdinalIgnoreCase)
        && artifactRow.IntentMetadataVersion == creatorTarget.MetadataVersion
        && artifactRow.IntentPageOrderVersion == creatorTarget.PageOrderVersion
        && artifactRow.IntentLifecycleVersion == creatorTarget.LifecycleVersion;

    private static async Task<PublicationRowsReadResult>
        ReadPublicationRowsAsync(
            MediaDesktopDbContext context,
            AnalysisArtifactPublicationKey key,
            CancellationToken cancellationToken)
    {
        string parentArtifactIds =
            AnalysisPersistenceRowCodec.EncodeGuids(
                key.ParentArtifactIds);
        AnalysisArtifactPublicationPersistenceRow[] tupleRows =
            await context
                .Set<AnalysisArtifactPublicationPersistenceRow>()
                .AsNoTracking()
                .Where(row =>
                    row.IntentFingerprint == key.IntentFingerprint
                    && row.ArtifactSchemaVersion == key.SchemaVersion
                    && row.ArtifactSchemaKey == key.SchemaKey
                    && row.ArtifactKind == key.Kind
                    && row.PayloadSha256 == key.PayloadSha256
                    && row.ParentArtifactIds == parentArtifactIds
                    && row.SupersedesArtifactId
                        == key.SupersedesArtifactId)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        AnalysisArtifactPublicationPersistenceRow[] keyRows =
            await context
                .Set<AnalysisArtifactPublicationPersistenceRow>()
                .AsNoTracking()
                .Where(row =>
                    row.PublicationKeyFingerprint
                        == key.Fingerprint)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        if (tupleRows.Length > 1 || keyRows.Length > 1)
        {
            return PublicationRowsReadResult.Failed(
                PublishedReadTupleConflict);
        }
        if (tupleRows.Length == 0 && keyRows.Length == 0)
        {
            return PublicationRowsReadResult.NotFound();
        }
        if (tupleRows.Length != 1
            || keyRows.Length != 1
            || tupleRows[0].ArtifactId != keyRows[0].ArtifactId)
        {
            return PublicationRowsReadResult.Failed(
                PublishedReadTupleConflict);
        }
        return PublicationRowsReadResult.Found(tupleRows[0]);
    }

    private static bool MatchesRequestedPublicationKey(
        AnalysisArtifactPublicationKey requested,
        AnalysisArtifact artifact,
        AnalysisArtifactPublicationRecord publication) =>
        requested.IntentFingerprint
            == AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                artifact.Intent)
        && requested.SchemaVersion == artifact.SchemaVersion
        && string.Equals(
            requested.SchemaKey,
            artifact.SchemaKey,
            StringComparison.Ordinal)
        && requested.Kind == artifact.Kind
        && string.Equals(
            requested.PayloadSha256,
            artifact.PayloadSha256,
            StringComparison.Ordinal)
        && requested.ParentArtifactIds.SequenceEqual(
            artifact.ParentArtifactIds)
        && requested.SupersedesArtifactId
            == artifact.SupersedesArtifactId
        && requested.Fingerprint == publication.Key.Fingerprint
        && publication.Key.Fingerprint
            == AnalysisArtifactPublicationKey
                .From(artifact)
                .Fingerprint;

    private static bool PublishedReadModelsAvailable(
        MediaDesktopDbContext context) =>
        context.Model.FindEntityType(
            typeof(AnalysisJobPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisArtifactPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisArtifactPublicationPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisArtifactSelectionPersistenceRow)) is not null;

    private static AnalysisArtifactReadResult PublishedReadFailure(
        AnalysisArtifactAccessReadStatus status,
        string reasonCode)
    {
        if (status == AnalysisArtifactAccessReadStatus.Found)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        return new(
            status,
            Publication: null,
            string.IsNullOrWhiteSpace(reasonCode)
                ? PublishedReadUnknown
                : reasonCode);
    }

    private sealed class PublishedReadConnectionLease(
        SqliteConnection connection) : IAsyncDisposable
    {
        private readonly SqliteConnection _connection =
            connection ?? throw new ArgumentNullException(nameof(connection));
        private bool _openedByLease;
        private int _disposed;

        internal async ValueTask OpenAsync(
            CancellationToken cancellationToken)
        {
            if (_connection.State == ConnectionState.Open)
            {
                return;
            }
            if (_connection.State != ConnectionState.Closed)
            {
                throw new InvalidOperationException(
                    "The publication read connection is not open or closed.");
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

    private sealed record PublicationRowsReadResult(
        AnalysisArtifactPublicationPersistenceRow? PublicationRow,
        string? FailureReason)
    {
        internal static PublicationRowsReadResult Found(
            AnalysisArtifactPublicationPersistenceRow publicationRow) =>
            new(publicationRow, FailureReason: null);

        internal static PublicationRowsReadResult NotFound() =>
            new(PublicationRow: null, FailureReason: null);

        internal static PublicationRowsReadResult Failed(string reason) =>
            new(PublicationRow: null, reason);
    }

    private sealed class PublishedReadAuthorityState
    {
        internal JobAuthorizationCheck? Authorization { get; set; }

        internal bool CancellationObserved { get; set; }

        internal DateTimeOffset? WorkEndTimeUtc { get; set; }
    }
}
