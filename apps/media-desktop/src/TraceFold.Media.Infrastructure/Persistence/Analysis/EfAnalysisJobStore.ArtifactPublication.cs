using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed partial class EfAnalysisJobStore
{
    private const string PublicationModelUnavailable =
        "analysis.artifact.publication.model_unavailable";
    private const string PublicationInvalidRequest =
        "analysis.artifact.publication.invalid_request";
    private const string PublicationTupleConflict =
        "analysis.artifact.publication.tuple_conflict";
    private const string PublicationManualUnavailable =
        "analysis.artifact.publication.manual_unavailable";
    private const string PublicationManualConflict =
        "analysis.artifact.publication.manual_conflict";
    private const string PublicationJobConflict =
        "analysis.artifact.publication.job_conflict";
    private const string PublicationInconsistentRows =
        "analysis.artifact.publication.inconsistent_rows";

    /// <summary>
    /// Publishes or reuses one complete artifact tuple and applies the exact
    /// Complete transition in the Job store's retained space use, context and
    /// SQLite transaction. Required current facts are the publication request's
    /// candidate artifact, complete target and generation, grant validation,
    /// claimed job/revision, trusted transition time, and the Manual state read
    /// through the same physical transaction. This method does not expose or
    /// implement the full IAnalysisArtifactStore or ChangeStateAsync.
    /// </summary>
    internal async Task<AnalysisArtifactPublishResult>
        PublishAndCompleteAsync(
            AnalysisArtifactPublicationRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Artifact.Intent.SpaceId != _spaceId.Value
            || request.Authorization.Target.SpaceId != _spaceId.Value
            || request.ExpectedSourceGeneration.SpaceId
                != _spaceId.Value)
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Unauthorized,
                SpaceMismatch);
        }
        if (request.Artifact.State != AnalysisArtifactState.Fresh)
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Conflict,
                PublicationInvalidRequest);
        }

        return await ExecuteWriteAsync(
            nameof(PublishAndCompleteAsync),
            request.OperationId,
            AnalysisJobOperationFamily.Publication,
            requiresIndependentControlAuthority: false,
            request.PayloadFingerprint,
            acknowledgement => ReplayPublication(
                acknowledgement,
                request),
            reason => PublicationFailure(
                AnalysisArtifactPublishStatus.Unknown,
                reason),
            reason => PublicationFailure(
                AnalysisArtifactPublishStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                PublishCoreAsync(
                    spaceUse,
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    private async Task<JobMutation<AnalysisArtifactPublishResult>>
        PublishCoreAsync(
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisArtifactPublicationRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        if (!PublicationModelsAvailable(context))
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationModelUnavailable);
        }
        AnalysisManualModelAvailability manualAvailability =
            AnalysisManualTransactionReader.CheckModel(context);
        if (!manualAvailability.IsAvailable)
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Unknown,
                manualAvailability.ReasonCode
                    ?? PublicationManualUnavailable);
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
            bool rejected = authorization.Status
                != AnalysisGrantValidationStatus.Unknown;
            return PublicationMutation(
                rejected
                    ? AnalysisArtifactPublishStatus.Unauthorized
                    : AnalysisArtifactPublishStatus.Unknown,
                authorization.ReasonCode ?? AuthorizationRejected);
        }

        StoredJobReadResult stored = await ReadStoredJobAsync(
            context,
            request.CompleteTransition.JobId,
            trackChanges: false,
            cancellationToken);
        if (stored.Status == StoredJobReadStatus.Unknown)
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Unknown,
                stored.ReasonCode ?? ReadUnknown);
        }
        if (stored.Job is not StoredJob current
            || current.Snapshot.Job.State != AnalysisJobState.Running
            || current.Snapshot.Job.Revision
                != request.CompleteTransition.ExpectedRevision
            || current.Snapshot.Job.Intent != request.Artifact.Intent)
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Conflict,
                PublicationJobConflict);
        }

        AnalysisManualTransactionReadResult<AnalysisManualTransactionState>
            manual = await AnalysisManualTransactionReader.ReadStateAsync(
                context,
                transaction,
                new AnalysisManualScope(
                    request.Artifact.Intent.SpaceId,
                    request.Artifact.Intent.AssetId,
                    request.Artifact.Kind,
                    request.Artifact.Intent.Locator),
                cancellationToken);
        if (manual.Status != AnalysisManualTransactionReadStatus.Found
            || manual.Value is not AnalysisManualTransactionState manualState)
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Unknown,
                manual.ReasonCode ?? PublicationManualUnavailable);
        }
        if (!string.Equals(
                manualState.ManualStateFingerprint,
                request.ExpectedManualStateFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Conflict,
                PublicationManualConflict);
        }

        PublicationResolution resolution =
            await ResolvePublicationAsync(
                context,
                request,
                manualState.ManualStateFingerprint,
                cancellationToken);
        if (resolution.FailureStatus is
            AnalysisArtifactPublishStatus failureStatus)
        {
            return PublicationMutation(
                failureStatus,
                resolution.FailureReason
                    ?? PublicationInconsistentRows);
        }
        PublicationResolution lineageFailure =
            await ValidateArtifactLineageAsync(
                context,
                request.Artifact,
                resolution.ArtifactId,
                resolution.Publication is null,
                cancellationToken);
        if (lineageFailure.FailureStatus is
            AnalysisArtifactPublishStatus lineageStatus)
        {
            return PublicationMutation(
                lineageStatus,
                lineageFailure.FailureReason
                    ?? PublicationInconsistentRows);
        }

        DateTimeOffset selectionAtUtc =
            request.CompleteTransition.RecordedAtUtc;
        AnalysisArtifactPublicationRecord publication =
            resolution.Publication
            ?? new AnalysisArtifactPublicationRecord(
                request.Artifact,
                manualState.ManualStateFingerprint,
                selectionAtUtc);
        if (publication.Artifact.State != AnalysisArtifactState.Fresh)
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Conflict,
                PublicationTupleConflict);
        }
        if (!string.Equals(
                publication.ManualStateFingerprint,
                manualState.ManualStateFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            return PublicationMutation(
                AnalysisArtifactPublishStatus.Conflict,
                PublicationManualConflict);
        }
        AnalysisArtifactPersistenceRow? artifactRow =
            resolution.Publication is null
                ? AnalysisArtifactPersistenceRowCodec.Encode(
                    publication.Artifact,
                    request.Authorization.Target)
                : null;
        AnalysisArtifactPublicationPersistenceRow? publicationRow =
            resolution.Publication is null
                ? AnalysisArtifactPersistenceRowCodec.Encode(publication)
                : null;
        AnalysisArtifactSelectionPersistenceRow selectionRow =
            AnalysisArtifactPersistenceRowCodec.EncodeSelection(
                request.CompleteTransition.JobId,
                publication.Artifact,
                selectionAtUtc);

        AnalysisJobTransition resolvedTransition =
            request.CompleteTransition with
            {
                ArtifactId = resolution.ArtifactId
            };
        JobMutation<AnalysisJobTransitionResult> transition =
            await ApplyGrantedTransitionAsync(
                context,
                resolvedTransition,
                request.PayloadFingerprint,
                request.Authorization,
                request.ExpectedSourceGeneration,
                authorization,
                capture,
                cancellationToken);
        if (transition.Result.Status
                != AnalysisJobTransitionStatus.Applied
            || transition.Result.Snapshot
                is not AnalysisJobSnapshot completedJob
            || transition.Acknowledgement is not
                JobAcknowledgementWrite transitionAcknowledgement)
        {
            return PublicationMutation(
                transition.Result.Status
                    == AnalysisJobTransitionStatus.Unauthorized
                    ? AnalysisArtifactPublishStatus.Unauthorized
                    : transition.Result.Status
                        == AnalysisJobTransitionStatus.Unknown
                        ? AnalysisArtifactPublishStatus.Unknown
                        : AnalysisArtifactPublishStatus.Conflict,
                transition.Result.ReasonCode ?? PublicationJobConflict);
        }

        if (artifactRow is not null
            && publicationRow is not null)
        {
            context.Set<AnalysisArtifactPersistenceRow>().Add(artifactRow);
            context.Set<AnalysisArtifactPublicationPersistenceRow>().Add(
                publicationRow);
        }
        context.Set<AnalysisArtifactSelectionPersistenceRow>().Add(
            selectionRow);

        AnalysisArtifactPublishStatus resultStatus =
            resolution.Publication is null
                ? AnalysisArtifactPublishStatus.PublishedAndCompleted
                : AnalysisArtifactPublishStatus.ExistingSameTuple;
        string resultStatusName =
            resolution.Publication is null
                ? nameof(
                    AnalysisArtifactPublishStatus
                        .PublishedAndCompleted)
                : nameof(
                    AnalysisArtifactPublishStatus
                        .ExistingSameTuple);
        AnalysisArtifactPublishResult result =
            AnalysisArtifactPublishResult.Completed(
                resultStatus,
                publication,
                completedJob);
        return new(
            result,
            new JobAcknowledgementWrite(
                resultStatusName,
                completedJob,
                ReasonCode: null,
                transitionAcknowledgement.CreatedAtUtc,
                publication));
    }

    private async Task<PublicationResolution> ResolvePublicationAsync(
        MediaDesktopDbContext context,
        AnalysisArtifactPublicationRequest request,
        string currentManualStateFingerprint,
        CancellationToken cancellationToken)
    {
        Guid selectedJobId = request.CompleteTransition.JobId;
        bool selectionExists = await context
            .Set<AnalysisArtifactSelectionPersistenceRow>()
            .AsNoTracking()
            .AnyAsync(
                row => row.JobId == selectedJobId,
                cancellationToken);
        if (selectionExists)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }

        string expectedKeyFingerprint =
            AnalysisArtifactPublicationKey
                .From(request.Artifact)
                .Fingerprint;
        string intentFingerprint =
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                request.Artifact.Intent);
        string parentArtifactIds =
            AnalysisPersistenceRowCodec.EncodeGuids(
                request.Artifact.ParentArtifactIds);
        AnalysisArtifactPublicationPersistenceRow[] tupleRows =
            await context
                .Set<AnalysisArtifactPublicationPersistenceRow>()
                .AsNoTracking()
                .Where(row =>
                    row.IntentFingerprint == intentFingerprint
                    && row.ArtifactSchemaVersion
                        == request.Artifact.SchemaVersion
                    && row.ArtifactSchemaKey
                        == request.Artifact.SchemaKey
                    && row.ArtifactKind == request.Artifact.Kind
                    && row.PayloadSha256
                        == request.Artifact.PayloadSha256
                    && row.ParentArtifactIds == parentArtifactIds
                    && row.SupersedesArtifactId
                        == request.Artifact.SupersedesArtifactId)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        AnalysisArtifactPublicationPersistenceRow[] keyRows =
            await context
                .Set<AnalysisArtifactPublicationPersistenceRow>()
                .AsNoTracking()
                .Where(row =>
                    row.PublicationKeyFingerprint
                        == expectedKeyFingerprint)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        if (tupleRows.Length > 1 || keyRows.Length > 1)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        AnalysisArtifactPublicationPersistenceRow? publicationRow = null;
        if (tupleRows.Length == 1 || keyRows.Length == 1)
        {
            if (tupleRows.Length != 1
                || keyRows.Length != 1
                || tupleRows[0].ArtifactId != keyRows[0].ArtifactId)
            {
                return PublicationResolution.Failed(
                    AnalysisArtifactPublishStatus.Unknown,
                    PublicationInconsistentRows);
            }
            publicationRow = tupleRows[0];
        }

        AnalysisArtifactPersistenceRow? candidateRow = await context
            .Set<AnalysisArtifactPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.ArtifactId == request.Artifact.ArtifactId,
                cancellationToken);

        if (publicationRow is null)
        {
            if (candidateRow is not null)
            {
                return CandidateCollision(
                    candidateRow);
            }
            return PublicationResolution.CreateNew(
                request.Artifact.ArtifactId);
        }

        AnalysisArtifactPersistenceRow? artifactRow = await context
            .Set<AnalysisArtifactPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.ArtifactId == publicationRow.ArtifactId,
                cancellationToken);
        if (artifactRow is null)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        if (candidateRow is not null
            && candidateRow.ArtifactId != artifactRow.ArtifactId)
        {
            return CandidateCollision(
                candidateRow);
        }

        AnalysisArtifact storedArtifact;
        AnalysisArtifactPublicationRecord publication;
        storedArtifact =
            AnalysisArtifactPersistenceRowCodec.Decode(artifactRow);
        publication =
            AnalysisArtifactPersistenceRowCodec.DecodePublication(
                publicationRow,
                storedArtifact);
        if (storedArtifact.State != AnalysisArtifactState.Fresh
            || !SameArtifactTuple(
                storedArtifact,
                request.Artifact)
            || publication.Key.Fingerprint != expectedKeyFingerprint)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        if (!string.Equals(
                publication.ManualStateFingerprint,
                currentManualStateFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Conflict,
                PublicationManualConflict);
        }
        PublicationResolution? creatorRelationFailure =
            await ValidateExistingPublicationRelationsAsync(
                context,
                publication,
                cancellationToken);
        if (creatorRelationFailure is not null)
        {
            return creatorRelationFailure;
        }
        return PublicationResolution.Reuse(
            storedArtifact.ArtifactId,
            publication);
    }

    private static async
        Task<PublicationResolution> ValidateArtifactLineageAsync(
            MediaDesktopDbContext context,
            AnalysisArtifact artifact,
            Guid resolvedArtifactId,
            bool isNewPublication,
            CancellationToken cancellationToken)
    {
        var pending = new Stack<(Guid Id, bool Exiting)>();
        foreach (Guid parentId in artifact.ParentArtifactIds.Reverse())
        {
            pending.Push((parentId, Exiting: false));
        }
        if (artifact.SupersedesArtifactId is Guid supersedesId)
        {
            pending.Push((supersedesId, Exiting: false));
        }
        var states = new Dictionary<Guid, byte>();
        while (pending.Count != 0)
        {
            (Guid relatedId, bool exiting) = pending.Pop();
            if (exiting)
            {
                states[relatedId] = 2;
                continue;
            }
            if (relatedId == resolvedArtifactId)
            {
                return PublicationResolution.Failed(
                    isNewPublication
                        ? AnalysisArtifactPublishStatus.Conflict
                        : AnalysisArtifactPublishStatus.Unknown,
                    isNewPublication
                        ? PublicationTupleConflict
                        : PublicationInconsistentRows);
            }
            if (states.TryGetValue(relatedId, out byte state))
            {
                if (state == 1)
                {
                    return PublicationResolution.Failed(
                        AnalysisArtifactPublishStatus.Unknown,
                        PublicationInconsistentRows);
                }
                continue;
            }
            states[relatedId] = 1;
            AnalysisArtifactPersistenceRow? relatedRow = await context
                .Set<AnalysisArtifactPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.ArtifactId == relatedId,
                    cancellationToken);
            if (relatedRow is null)
            {
                return PublicationResolution.Failed(
                    AnalysisArtifactPublishStatus.Unknown,
                    PublicationInconsistentRows);
            }
            AnalysisArtifact related =
                AnalysisArtifactPersistenceRowCodec.Decode(relatedRow);
            if (related.Intent.SpaceId != artifact.Intent.SpaceId
                || related.Intent.AssetId != artifact.Intent.AssetId)
            {
                return PublicationResolution.Failed(
                    isNewPublication
                        ? AnalysisArtifactPublishStatus.Conflict
                        : AnalysisArtifactPublishStatus.Unknown,
                    isNewPublication
                        ? PublicationTupleConflict
                        : PublicationInconsistentRows);
            }
            pending.Push((relatedId, Exiting: true));
            foreach (Guid parentId in related.ParentArtifactIds.Reverse())
            {
                pending.Push((parentId, Exiting: false));
            }
            if (related.SupersedesArtifactId is Guid supersedes)
            {
                pending.Push((supersedes, Exiting: false));
            }
        }
        return PublicationResolution.Success();
    }

    private async Task<PublicationResolution?>
        ValidateExistingPublicationRelationsAsync(
            MediaDesktopDbContext context,
            AnalysisArtifactPublicationRecord publication,
            CancellationToken cancellationToken)
    {
        if (publication.CreatorJobId
                != publication.Artifact.JobId)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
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
                creatorRead.ReasonCode ?? ReadUnknown);
        }
        if (creatorRead.Job is not StoredJob creator
            || creator.Snapshot.Job.JobId
                != publication.CreatorJobId
            || creator.Snapshot.Job.State != AnalysisJobState.Completed
            || creator.Snapshot.Job.ArtifactId
                != publication.Artifact.ArtifactId
            || creator.Snapshot.Job.Intent
                != publication.Artifact.Intent
            || OutputKind(creator.Snapshot.Job.Intent.Processor.Capability)
                != publication.Artifact.Kind)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }

        AnalysisArtifactSelectionPersistenceRow[] selectionRows =
            await context
                .Set<AnalysisArtifactSelectionPersistenceRow>()
                .AsNoTracking()
                .Where(row => row.JobId == publication.CreatorJobId)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        if (selectionRows.Length != 1)
        {
            return PublicationResolution.Failed(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        AnalysisArtifactPersistenceRowCodec.ValidateSelection(
            selectionRows[0],
            publication.Artifact);
        return null;
    }

    private static AnalysisArtifactKind OutputKind(
        AnalysisCapability capability) =>
        capability switch
        {
            AnalysisCapability.MetadataRuleCandidates =>
                AnalysisArtifactKind.MetadataTagCandidates,
            AnalysisCapability.Ocr =>
                AnalysisArtifactKind.OcrText,
            AnalysisCapability.Transcription =>
                AnalysisArtifactKind.AudioTranscript,
            AnalysisCapability.FaceClustering =>
                AnalysisArtifactKind.FaceClusters,
            _ => throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact)
        };

    private static bool SameArtifactTuple(
        AnalysisArtifact left,
        AnalysisArtifact right) =>
        left.Intent == right.Intent
        && left.SchemaVersion == right.SchemaVersion
        && string.Equals(
            left.SchemaKey,
            right.SchemaKey,
            StringComparison.Ordinal)
        && left.Kind == right.Kind
        && string.Equals(
            left.CanonicalPayloadJson,
            right.CanonicalPayloadJson,
            StringComparison.Ordinal)
        && string.Equals(
            left.PayloadSha256,
            right.PayloadSha256,
            StringComparison.Ordinal)
        && left.ParentArtifactIds.SequenceEqual(
            right.ParentArtifactIds)
        && left.SupersedesArtifactId == right.SupersedesArtifactId;

    private static PublicationResolution CandidateCollision(
        AnalysisArtifactPersistenceRow candidateRow)
    {
        _ = AnalysisArtifactPersistenceRowCodec.Decode(candidateRow);
        return PublicationResolution.Failed(
            AnalysisArtifactPublishStatus.Unknown,
            PublicationInconsistentRows);
    }

    private static bool PublicationModelsAvailable(
        MediaDesktopDbContext context) =>
        context.Model.FindEntityType(
            typeof(AnalysisJobPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisJobTransitionPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisJobAcknowledgementPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisArtifactPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisArtifactPublicationPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisArtifactSelectionPersistenceRow)) is not null;

    private static AnalysisArtifactPublishResult ReplayPublication(
        AnalysisJobAcknowledgementData acknowledgement,
        AnalysisArtifactPublicationRequest request)
    {
        if (acknowledgement.OperationFamily
            != AnalysisJobOperationFamily.Publication)
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Conflict,
                OperationFamilyConflict);
        }
        if (!string.Equals(
                acknowledgement.PayloadFingerprint,
                request.PayloadFingerprint,
                StringComparison.Ordinal))
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Conflict,
                OperationFamilyConflict);
        }
        if (acknowledgement.PublicationResult
            is not AnalysisArtifactPublishResult historical)
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        if (historical.Status is not (
            AnalysisArtifactPublishStatus.PublishedAndCompleted
            or AnalysisArtifactPublishStatus.Replayed
            or AnalysisArtifactPublishStatus.ExistingSameTuple))
        {
            return historical;
        }
        if (acknowledgement.JobId is not Guid jobId
            || acknowledgement.Snapshot
                is not AnalysisJobSnapshot completedJob
            || acknowledgement.Publication
                is not AnalysisArtifactPublicationRecord publication
            || historical.Publication is null
            || historical.Job is null)
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        if (request.CompleteTransition.ExpectedRevision == long.MaxValue
            || jobId != request.CompleteTransition.JobId
            || completedJob.Job.JobId
                != request.CompleteTransition.JobId
            || completedJob.Job.Revision
                != request.CompleteTransition.ExpectedRevision + 1
            || completedJob.Job.State != AnalysisJobState.Completed
            || completedJob.Job.ReasonCode is not null
            || completedJob.Job.ArtifactId
                is not Guid completedArtifactId
            || completedArtifactId != publication.Artifact.ArtifactId
            || publication.Artifact.State != AnalysisArtifactState.Fresh
            || completedJob.Job.Intent != publication.Artifact.Intent
            || completedJob.Request.Intent != publication.Artifact.Intent
            || completedJob.Job.UpdatedAtUtc
                != request.CompleteTransition.RecordedAtUtc
            || !SameArtifactTuple(
                publication.Artifact,
                request.Artifact)
            || !string.Equals(
                publication.ManualStateFingerprint,
                request.ExpectedManualStateFingerprint,
                StringComparison.OrdinalIgnoreCase)
            || completedJob.Authorization.GrantId
                != request.Authorization.GrantId
            || completedJob.Authorization.Target
                != request.Authorization.Target
            || completedJob.Authorization.Generation
                != request.ExpectedSourceGeneration)
        {
            return PublicationFailure(
                AnalysisArtifactPublishStatus.Unknown,
                PublicationInconsistentRows);
        }
        return historical.Status is
            AnalysisArtifactPublishStatus.PublishedAndCompleted
            or AnalysisArtifactPublishStatus.ExistingSameTuple
            ? AnalysisArtifactPublishResult.Completed(
                AnalysisArtifactPublishStatus.Replayed,
                publication,
                completedJob)
            : historical;
    }

    private static JobMutation<AnalysisArtifactPublishResult>
        PublicationMutation(
            AnalysisArtifactPublishStatus status,
            string reasonCode) =>
        new(
            PublicationFailure(status, reasonCode),
            Acknowledgement: null);

    private static AnalysisArtifactPublishResult PublicationFailure(
        AnalysisArtifactPublishStatus status,
        string reasonCode) =>
        AnalysisArtifactPublishResult.Failed(
            status,
            string.IsNullOrWhiteSpace(reasonCode)
                ? PublicationInvalidRequest
                : reasonCode);

    private sealed record PublicationResolution(
        Guid ArtifactId,
        AnalysisArtifactPublicationRecord? Publication,
        AnalysisArtifactPublishStatus? FailureStatus,
        string? FailureReason)
    {
        internal static PublicationResolution CreateNew(Guid artifactId) =>
            new(
                artifactId,
                Publication: null,
                FailureStatus: null,
                FailureReason: null);

        internal static PublicationResolution Reuse(
            Guid artifactId,
            AnalysisArtifactPublicationRecord publication) =>
            new(
                artifactId,
                publication,
                FailureStatus: null,
                FailureReason: null);

        internal static PublicationResolution Failed(
            AnalysisArtifactPublishStatus status,
            string reason) =>
            new(
                Guid.Empty,
                Publication: null,
                status,
                reason);

        internal static PublicationResolution Success() =>
            new(
                Guid.Empty,
                Publication: null,
                FailureStatus: null,
                FailureReason: null);
    }
}
