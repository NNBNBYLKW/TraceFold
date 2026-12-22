using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed partial class EfAnalysisGrantPersistenceStore
{
    private const string WriteAuthorityUnavailable =
        "analysis.grant.write_authority_unavailable";
    private const string WriteAuthorityInvalid =
        "analysis.grant.write_authority_invalid";
    private const string WriteAuthorityRejected =
        "analysis.grant.write_authority_rejected";
    private const string CreateEffectUnsupported =
        "analysis.grant.create_effect_unsupported";
    private const string SourceGenerationMissing =
        "analysis.grant.source_generation_missing";
    private const string SourceGenerationChanged =
        "analysis.grant.source_generation_changed";
    private const string CreateTargetMissing =
        "analysis.grant.create_target_missing";
    private const string CreateTargetUnknown =
        "analysis.grant.create_target_unknown";
    private const string CreateSourceNotApproved =
        "analysis.grant.create_source_not_approved";
    private const string CreateApprovalInvalid =
        "analysis.grant.create_approval_invalid";
    private const string CreateGrantBindingMismatch =
        "analysis.grant.create_binding_mismatch";
    private const string CreateTimeInactive =
        "analysis.grant.create_time_inactive";
    private const string CreateClockInvalid =
        "analysis.grant.create_clock_invalid";
    private const string CreateClockRegression =
        "analysis.grant.create_clock_regression";
    private const string RevokeAckMissing =
        "analysis.grant.revoke_ack_missing";
    private const string RevokeAckInvalid =
        "analysis.grant.revoke_ack_invalid";
    private const string RevokedWithDifferentId =
        "analysis.grant.revoked_with_different_id";
    private const string RevokeRevisionConflict =
        "analysis.persistence.revision_conflict";
    private const string ConcurrentStateChanged =
        "analysis.grant.concurrent_state_changed";
    private const string CommitUnknown =
        "analysis.grant.commit_unknown";
    private const string MutationUnknown =
        "analysis.grant.mutation_unknown";

    public async Task<AnalysisGrantCreateResult> CreateAsync(
        AnalysisGrantCreateRequest request,
        CancellationToken cancellationToken) =>
        (await CreateExecutionAsync(request, cancellationToken)).Result;

    internal async Task<
        AnalysisGrantExecutionResult<AnalysisGrantCreateResult>>
        CreateExecutionAsync(
            AnalysisGrantCreateRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var capture = new AnalysisGrantExecutionCapture();
        AnalysisGrantCreateResult result;
        try
        {
            result = await CreateCoreAsync(
                request,
                capture,
                cancellationToken);
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : GrantReadUnknown;
            capture.ObservePrimary(reasonCode, exception);
            if (!capture.WriteStarted
                && !capture.CommitStarted
                && capture.CleanupFailures.Count == 0)
            {
                throw;
            }
            result = CreateResult(
                AnalysisGrantCreateStatus.Unknown,
                reasonCode);
        }
        catch (Exception exception)
        {
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : UnknownReason(
                        exception,
                        AnalysisPersistenceCode.Unknown);
            capture.ObservePrimary(reasonCode, exception);
            result = CreateResult(
                AnalysisGrantCreateStatus.Unknown,
                reasonCode);
        }

        if (capture.CleanupFailures.Count > 0)
        {
            if (result.Status is not AnalysisGrantCreateStatus.Created
                    and not AnalysisGrantCreateStatus.Idempotent
                && result.ReasonCode is string businessReason)
            {
                capture.ObservePrimary(businessReason, cause: null);
            }
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : result.ReasonCode
                        ?? capture.PrimaryCode
                        ?? CleanupUnknown;
            result = CreateResult(
                AnalysisGrantCreateStatus.Unknown,
                reasonCode);
        }
        return new(
            result,
            capture.BuildDiagnostic(
                result.ReasonCode
                    ?? AnalysisPersistenceCode.Unknown));
    }

    private async Task<AnalysisGrantCreateResult> CreateCoreAsync(
        AnalysisGrantCreateRequest request,
        AnalysisGrantExecutionCapture capture,
        CancellationToken cancellationToken)
    {
        if (request.Grant.Target.SpaceId != _spaceId.Value)
        {
            return CreateResult(
                AnalysisGrantCreateStatus.Conflict,
                AnalysisPersistenceCode.BindingConflict);
        }

        bool commitStarted = false;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(
                    cancellationToken,
                    capture);
            if (access.Status
                == AnalysisGrantPersistenceGateStatus.Unauthorized)
            {
                return CreateResult(
                    AnalysisGrantCreateStatus.Unauthorized,
                    access.ReasonCode ?? SpaceAccessInvalid);
            }
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return CreateResult(
                    AnalysisGrantCreateStatus.Unknown,
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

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
                StoredGrant? stored =
                    await ReadGrantAsync(
                        context,
                        _spaceId,
                        request.Grant.GrantId,
                        cancellationToken);
                if (stored is not null)
                {
                    return AnalysisGrantReplayRules.ReplayCreate(
                        _spaceId.Value,
                        request,
                        stored.Record);
                }
                if (!SupportedCreateEffect(request))
                {
                    return CreateResult(
                        AnalysisGrantCreateStatus.Unauthorized,
                        CreateEffectUnsupported);
                }

                if (_writeGate is null)
                {
                    return CreateResult(
                        AnalysisGrantCreateStatus.Unknown,
                        WriteAuthorityUnavailable);
                }
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceCreateAuthorization>
                    authorizationResult =
                    await AcquireValidatedAsync(
                        _writeGate.AuthorizeCreateAsync(
                            _spaceId,
                            spaceUse,
                            request,
                            cancellationToken),
                        authorization =>
                            MatchesCreateAuthorization(
                                authorization,
                                request),
                        WriteAuthorityInvalid,
                        capture,
                        AnalysisGrantExecutionCleanupStage.WriteAuthorization);
                if (authorizationResult.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized)
                {
                    return CreateResult(
                        AnalysisGrantCreateStatus.Unauthorized,
                        authorizationResult.ReasonCode
                            ?? WriteAuthorityRejected);
                }
                if (authorizationResult.Status
                        != AnalysisGrantPersistenceGateStatus.Verified
                    || authorizationResult.Value is not
                        IAnalysisGrantPersistenceCreateAuthorization
                        authorization)
                {
                    return CreateResult(
                        AnalysisGrantCreateStatus.Unknown,
                        authorizationResult.ReasonCode
                            ?? WriteAuthorityUnavailable);
                }

            await using var authorizationScope =
                new AnalysisGrantExecutionScope<
                    IAnalysisGrantPersistenceCreateAuthorization>(
                    authorization,
                    AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                    capture);
            await using var transactionScope =
                new AnalysisGrantExecutionScope<
                    IDbContextTransaction>(
                    await context.Database.BeginTransactionAsync(
                        cancellationToken),
                    AnalysisGrantExecutionCleanupStage.Transaction,
                    capture);
            IDbContextTransaction transaction = transactionScope.Value;
                    StoredGrant? concurrent =
                        await ReadGrantAsync(
                            context,
                            _spaceId,
                            request.Grant.GrantId,
                            cancellationToken);
                    if (concurrent is not null)
                    {
                        return AnalysisGrantReplayRules.ReplayCreate(
                            _spaceId.Value,
                            request,
                            concurrent.Record);
                    }

                    AnalysisGrantSourceGeneration? currentGeneration =
                        await ReadGenerationAsync(
                            context,
                            _spaceId,
                            cancellationToken);
                    if (currentGeneration is null)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            SourceGenerationMissing);
                    }
                    if (currentGeneration
                        != request.ExpectedSourceGeneration)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.SourceChanged,
                            SourceGenerationChanged);
                    }

                    AnalysisConsentSourceKey source;
                    try
                    {
                        source = AnalysisConsentSourceKey.Create(
                            _spaceId.Value,
                            request.Grant.Source.Kind,
                            request.Grant.Source.SourceId);
                    }
                    catch (Exception exception)
                        when (exception is ArgumentException
                            or AnalysisContractException)
                    {
                        capture.ObservePrimary(
                            CreateSourceNotApproved,
                            exception);
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unauthorized,
                            CreateSourceNotApproved);
                    }

                    DateTimeOffset observationAtUtc =
                        _timeProvider.GetUtcNow();
                    if (!IsTrustedUtc(observationAtUtc))
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            CreateClockInvalid);
                    }

                    AnalysisConsentApprovalReadResult approval =
                        await AnalysisConsentApprovalReader.ReadAsync(
                            context,
                            source,
                            cancellationToken);
                    if (approval.HeadRead.Status
                        == AnalysisConsentReadStatus.Unknown)
                    {
                        string reasonCode =
                            approval.HeadRead.ReasonCode
                            ?? CreateApprovalInvalid;
                        capture.ObservePrimary(
                            reasonCode,
                            approval.PrimaryCause);
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            reasonCode);
                    }
                    if (approval.HeadRead.Status
                            != AnalysisConsentReadStatus.Found
                        || approval.HeadRead.Head
                            is not AnalysisConsentSourceHead head
                        || head.State != AnalysisConsentHeadState.Active)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unauthorized,
                            CreateSourceNotApproved);
                    }
                    if (approval.ReceiptRead.Status
                            != AnalysisConsentReadStatus.Found
                        || approval.ReceiptRead.Receipt
                            is not AnalysisConsentOperationReceipt receipt)
                    {
                        string reasonCode =
                            approval.ReceiptRead.ReasonCode
                            ?? CreateApprovalInvalid;
                        capture.ObservePrimary(
                            reasonCode,
                            approval.PrimaryCause);
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            reasonCode);
                    }

                    AnalysisCurrentTargetsReadResult currentTargets =
                        await AnalysisGrantCurrentTargetReader.ReadAsync(
                            context,
                            _spaceId.Value,
                            [request.Grant.Target.AssetId],
                            cancellationToken);
                    if (!currentTargets.IsReliable)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            CreateTargetUnknown);
                    }
                    AnalysisTargetIdentity? currentTarget =
                        currentTargets.Targets.FirstOrDefault(target =>
                            target.AssetId
                                == request.Grant.Target.AssetId);
                    if (currentTarget is null)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unauthorized,
                            CreateTargetMissing);
                    }

                    DateTimeOffset evaluatedAtUtc =
                        _timeProvider.GetUtcNow();
                    if (!IsTrustedUtc(evaluatedAtUtc))
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            CreateClockInvalid);
                    }
                    if (evaluatedAtUtc < observationAtUtc)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            CreateClockRegression);
                    }

                    foreach (AnalysisCapability capability
                             in request.Grant.Capabilities)
                    {
                        AnalysisConsentGrantBindingResult binding =
                            AnalysisConsentSourceRules.BindGrant(
                                source,
                                approval.HeadRead,
                                approval.ReceiptRead,
                                currentGeneration,
                                currentTarget,
                                request.Grant.Locator,
                                capability,
                                evaluatedAtUtc);
                        if (binding.Status
                            != AnalysisConsentGrantBindingStatus.Eligible)
                        {
                            if (binding.Status
                                == AnalysisConsentGrantBindingStatus.Unknown)
                            {
                                capture.ObservePrimary(
                                    binding.ReasonCode
                                        ?? CreateApprovalInvalid,
                                    approval.PrimaryCause);
                            }
                            return MapCreateBindingFailure(binding);
                        }
                        if (binding.Binding
                                is not AnalysisConsentGrantBinding
                                    approvedBinding
                            || !AnalysisConsentGrantWindow.MatchesBinding(
                                request.Grant,
                                approvedBinding))
                        {
                            return CreateResult(
                                AnalysisGrantCreateStatus.Conflict,
                                CreateGrantBindingMismatch);
                        }
                    }
                    if (!AnalysisConsentGrantWindow.Matches(
                            request.Grant,
                            head,
                            receipt,
                            evaluatedAtUtc))
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unauthorized,
                            CreateTimeInactive);
                    }

                    var requestedRecord = new AnalysisGrantPersistenceRecord(
                        request.Grant,
                        request.ExpectedSourceGeneration,
                        request.CreatedAtUtc,
                        revokedAtUtc: null,
                        revocationId: null);
                    AnalysisGrantPersistenceRow row =
                        AnalysisGrantPersistenceRowCodec.Encode(
                            requestedRecord);
                    AnalysisGrantPersistenceRecord record =
                        AnalysisGrantPersistenceRowCodec.Decode(row);
                    context
                        .Set<AnalysisGrantPersistenceRow>()
                        .Add(row);
                    capture.MarkWriteStarted();
                    int changed = await context.SaveChangesAsync(
                        cancellationToken);
                    if (changed != 1)
                    {
                        return CreateResult(
                            AnalysisGrantCreateStatus.Unknown,
                            AnalysisPersistenceCode.Unknown);
                    }

                    commitStarted = true;
                    capture.MarkCommitStarted();
                    await transaction.CommitAsync(cancellationToken);
                    return new(
                        AnalysisGrantCreateStatus.Created,
                        record,
                        ReasonCode: null);
        }
        catch (OperationCanceledException exception)
            when (commitStarted)
        {
            capture.ObservePrimary(CommitUnknown, exception);
            return CreateResult(
                AnalysisGrantCreateStatus.Unknown,
                CommitUnknown);
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            string reasonCode = capture.WriteStarted
                ? MutationUnknown
                : GrantReadUnknown;
            capture.ObservePrimary(reasonCode, exception);
            throw;
        }
        catch (Exception exception)
        {
            string reasonCode = commitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : UnknownReason(
                        exception,
                        AnalysisPersistenceCode.Unknown);
            capture.ObservePrimary(reasonCode, exception);
            return CreateResult(
                AnalysisGrantCreateStatus.Unknown,
                reasonCode);
        }
    }

    public async Task<AnalysisGrantRevokeResult> RevokeAsync(
        AnalysisGrantRevokeRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool commitStarted = false;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(cancellationToken);
            if (access.Status
                == AnalysisGrantPersistenceGateStatus.Unauthorized)
            {
                return RevokeResult(
                    AnalysisGrantRevokeStatus.Unauthorized,
                    access.ReasonCode ?? SpaceAccessInvalid);
            }
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return RevokeResult(
                    AnalysisGrantRevokeStatus.Unknown,
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

            await using (spaceUse)
            {
                await using IAnalysisGrantPersistenceContextUse contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                AnalysisGrantRevokeAckPersistenceData? acknowledged =
                    await ReadRevokeAckAsync(
                        context,
                        _spaceId,
                        request.RevocationId,
                        cancellationToken);
                if (acknowledged is not null)
                {
                    return ReplayAcknowledgedRevoke(
                        request,
                        acknowledged);
                }

                StoredGrant? marked =
                    await ReadGrantByRevocationIdAsync(
                        context,
                        _spaceId,
                        request.RevocationId,
                        cancellationToken);
                if (marked is not null)
                {
                    return RevokeResult(
                        AnalysisGrantRevokeStatus.Unknown,
                        RevokeAckMissing);
                }

                StoredGrant? stored =
                    await ReadRawGrantAsync(
                        context,
                        _spaceId,
                        request.GrantId,
                        cancellationToken);
                if (stored is null)
                {
                    return RevokeResult(
                        AnalysisGrantRevokeStatus.NotFound,
                        reasonCode: null);
                }
                if (stored.Record.RevokedAtUtc is not null
                    || stored.Record.RevocationId is not null)
                {
                    return stored.Record.RevocationId
                        == request.RevocationId
                        ? RevokeResult(
                            AnalysisGrantRevokeStatus.Unknown,
                            RevokeAckMissing)
                        : RevokeResult(
                            AnalysisGrantRevokeStatus.RevisionConflict,
                            RevokedWithDifferentId);
                }

                if (_writeGate is null)
                {
                    return RevokeResult(
                        AnalysisGrantRevokeStatus.Unknown,
                        WriteAuthorityUnavailable);
                }
                AnalysisGrantSourceGeneration? authorizedExpected = null;
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceRevokeAuthorization>
                    authorizationResult =
                    await AcquireValidatedAsync(
                        _writeGate.AuthorizeRevokeAsync(
                            _spaceId,
                            spaceUse,
                            request,
                            cancellationToken),
                        authorization =>
                            TryMatchRevokeAuthorization(
                                authorization,
                                request,
                                out authorizedExpected),
                        WriteAuthorityInvalid);
                if (authorizationResult.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized)
                {
                    return RevokeResult(
                        AnalysisGrantRevokeStatus.Unauthorized,
                        authorizationResult.ReasonCode
                            ?? WriteAuthorityRejected);
                }
                if (authorizationResult.Status
                        != AnalysisGrantPersistenceGateStatus.Verified
                    || authorizationResult.Value is not
                        IAnalysisGrantPersistenceRevokeAuthorization
                        authorization)
                {
                    return RevokeResult(
                        AnalysisGrantRevokeStatus.Unknown,
                        authorizationResult.ReasonCode
                            ?? WriteAuthorityUnavailable);
                }

                await using (authorization)
                {
                    if (authorizedExpected is null
                        || authorizedExpected.SpaceId != _spaceId.Value)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.Unknown,
                            WriteAuthorityInvalid);
                    }
                    await using var transaction =
                        await context.Database.BeginTransactionAsync(
                            cancellationToken);
                    AnalysisGrantRevokeAckPersistenceData?
                        concurrentAcknowledgement =
                        await ReadRevokeAckAsync(
                            context,
                            _spaceId,
                            request.RevocationId,
                            cancellationToken);
                    if (concurrentAcknowledgement is not null)
                    {
                        return ReplayAcknowledgedRevoke(
                            request,
                            concurrentAcknowledgement);
                    }
                    StoredGrant? concurrentMarker =
                        await ReadGrantByRevocationIdAsync(
                            context,
                            _spaceId,
                            request.RevocationId,
                            cancellationToken);
                    if (concurrentMarker is not null)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.Unknown,
                            ConcurrentStateChanged);
                    }
                    StoredGrant? concurrentGrant =
                        await ReadRawGrantAsync(
                            context,
                            _spaceId,
                            request.GrantId,
                            cancellationToken);
                    if (concurrentGrant is null
                        || concurrentGrant.Record.RevokedAtUtc is not null
                        || concurrentGrant.Record.RevocationId is not null
                        || !string.Equals(
                            concurrentGrant.Row.RecordSha256,
                            stored.Row.RecordSha256,
                            StringComparison.Ordinal))
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.Unknown,
                            ConcurrentStateChanged);
                    }
                    StoredGrant confirmedStored = concurrentGrant;
                    AnalysisGrantSourceGeneration expected =
                        authorizedExpected;
                    if (confirmedStored.Record.Grant.AuthorizationRevision
                            != request.ExpectedAuthorizationRevision)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.RevisionConflict,
                            RevokeRevisionConflict);
                    }
                    StoredGeneration? currentGeneration =
                        await ReadGenerationRowAsync(
                            context,
                            _spaceId,
                            cancellationToken);
                    if (currentGeneration is null)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.Unknown,
                            SourceGenerationMissing);
                    }
                    if (currentGeneration.Generation != expected)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.RevisionConflict,
                            RevokeRevisionConflict);
                    }
                    if (request.RevokedAtUtc
                        < confirmedStored.Record.CreatedAtUtc)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.RevisionConflict,
                            RevokeRevisionConflict);
                    }

                    var requestedPostRevokedRecord =
                        new AnalysisGrantPersistenceRecord(
                            confirmedStored.Record.Grant,
                            confirmedStored.Record.SourceGeneration,
                            confirmedStored.Record.CreatedAtUtc,
                            request.RevokedAtUtc,
                            request.RevocationId);
                    AnalysisGrantPersistenceRow postRevokedRow =
                        AnalysisGrantPersistenceRowCodec.Encode(
                            requestedPostRevokedRecord);
                    AnalysisGrantPersistenceRecord postRevokedRecord =
                        AnalysisGrantPersistenceRowCodec.Decode(
                            postRevokedRow);
                    var nextGeneration =
                        new AnalysisGrantSourceGeneration(
                            _spaceId.Value,
                            expected.SourceRevision,
                            expected.RestoreGeneration,
                            request.NextRevocationGeneration);
                    AnalysisSourceGenerationPersistenceRow nextRow =
                        AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                            nextGeneration,
                            request.RevokedAtUtc);
                    string originalGenerationRecordSha256 =
                        currentGeneration.Row.RecordSha256;
                    int generationChanged = await context
                        .Set<AnalysisSourceGenerationPersistenceRow>()
                        .Where(row =>
                            row.SpaceId == _spaceId.Value
                            && row.RecordSha256
                                == originalGenerationRecordSha256
                            && row.SourceRevision
                                == expected.SourceRevision
                            && row.RestoreGeneration
                                == expected.RestoreGeneration
                            && row.RevocationGeneration
                                == expected.RevocationGeneration)
                        .ExecuteUpdateAsync(
                            setters => setters
                                .SetProperty(
                                    row =>
                                        row.RevocationGeneration,
                                    request.NextRevocationGeneration)
                                .SetProperty(
                                    row => row.UpdatedAtUtc,
                                    nextRow.UpdatedAtUtc)
                                .SetProperty(
                                    row => row.RecordSha256,
                                    nextRow.RecordSha256),
                            cancellationToken);
                    if (generationChanged != 1)
                    {
                        return generationChanged == 0
                            ? RevokeResult(
                                AnalysisGrantRevokeStatus
                                    .RevisionConflict,
                                RevokeRevisionConflict)
                            : RevokeResult(
                                AnalysisGrantRevokeStatus.Unknown,
                                AnalysisPersistenceCode.Unknown);
                    }

                    string originalGrantRecordSha256 =
                        confirmedStored.Row.RecordSha256;
                    int grantChanged = await context
                        .Set<AnalysisGrantPersistenceRow>()
                        .Where(row =>
                            row.SpaceId == _spaceId.Value
                            && row.GrantId == request.GrantId
                            && row.RecordSha256
                                == originalGrantRecordSha256
                            && row.RevocationId == null
                            && row.RevokedAtUtc == null)
                        .ExecuteUpdateAsync(
                            setters => setters
                                .SetProperty(
                                    row => row.RevocationId,
                                    request.RevocationId)
                                .SetProperty(
                                    row => row.RevokedAtUtc,
                                    postRevokedRow.RevokedAtUtc)
                                .SetProperty(
                                    row => row.RecordSha256,
                                    postRevokedRow.RecordSha256),
                            cancellationToken);
                    if (grantChanged != 1)
                    {
                        return grantChanged == 0
                            ? RevokeResult(
                                AnalysisGrantRevokeStatus
                                    .RevisionConflict,
                                RevokeRevisionConflict)
                            : RevokeResult(
                                AnalysisGrantRevokeStatus.Unknown,
                                AnalysisPersistenceCode.Unknown);
                    }

                    AnalysisGrantRevokeAckPersistenceRow ackRow =
                        AnalysisGrantRevokeAckPersistenceRowCodec.Encode(
                            request,
                            expected,
                            nextGeneration,
                            postRevokedRow);
                    context
                        .Set<AnalysisGrantRevokeAckPersistenceRow>()
                        .Add(ackRow);
                    int acknowledgementChanged =
                        await context.SaveChangesAsync(
                            cancellationToken);
                    if (acknowledgementChanged != 1)
                    {
                        return RevokeResult(
                            AnalysisGrantRevokeStatus.Unknown,
                            AnalysisPersistenceCode.Unknown);
                    }

                    commitStarted = true;
                    await transaction.CommitAsync(cancellationToken);
                    return new(
                        AnalysisGrantRevokeStatus.Revoked,
                        postRevokedRecord,
                        ReasonCode: null);
                }
            }
        }
        catch (OperationCanceledException)
            when (commitStarted)
        {
            return RevokeResult(
                AnalysisGrantRevokeStatus.Unknown,
                CommitUnknown);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return RevokeResult(
                AnalysisGrantRevokeStatus.Unknown,
                commitStarted
                    ? CommitUnknown
                    : UnknownReason(
                        exception,
                        AnalysisPersistenceCode.Unknown));
        }
    }

    private static async Task<
        AnalysisGrantRevokeAckPersistenceData?>
        ReadRevokeAckAsync(
            MediaDesktopDbContext context,
            SpaceId spaceId,
            Guid revocationId,
            CancellationToken cancellationToken)
    {
        AnalysisGrantRevokeAckPersistenceRow? ackRow =
            await context
                .Set<AnalysisGrantRevokeAckPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId.Value
                        && value.RevocationId == revocationId,
                    cancellationToken);
        if (ackRow is null)
        {
            return null;
        }

        StoredGrant? postRevokedGrant =
            await ReadRawGrantAsync(
                context,
                spaceId,
                ackRow.GrantId,
                cancellationToken);
        if (postRevokedGrant is null)
        {
            throw new AnalysisPersistenceRowException(
                RevokeAckInvalid,
                "Grant revoke acknowledgement has no post-revoked grant row.");
        }
        return AnalysisGrantRevokeAckPersistenceRowCodec.Decode(
            ackRow,
            postRevokedGrant.Row);
    }

    private static async Task<StoredGrant?>
        ReadGrantByRevocationIdAsync(
            MediaDesktopDbContext context,
            SpaceId spaceId,
            Guid revocationId,
            CancellationToken cancellationToken)
    {
        AnalysisGrantPersistenceRow? row =
            await context
                .Set<AnalysisGrantPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId.Value
                        && value.RevocationId == revocationId,
                    cancellationToken);
        return row is null
            ? null
            : new(
                row,
                AnalysisGrantPersistenceRowCodec.Decode(row));
    }

    private AnalysisGrantRevokeResult ReplayAcknowledgedRevoke(
        AnalysisGrantRevokeRequest request,
        AnalysisGrantRevokeAckPersistenceData acknowledged)
    {
        AnalysisGrantRevokeResult replay =
            AnalysisGrantReplayRules.ReplayRevoke(
                _spaceId.Value,
                request,
                acknowledged.Request,
                acknowledged.PostRevokedGrant);
        return replay.Status
            is AnalysisGrantRevokeStatus.AlreadyRevoked
                or AnalysisGrantRevokeStatus.RevisionConflict
            ? replay
            : RevokeResult(
                AnalysisGrantRevokeStatus.Unknown,
                replay.ReasonCode
                    ?? AnalysisPersistenceCode.Unknown);
    }

    private bool SupportedCreateEffect(
        AnalysisGrantCreateRequest request)
    {
        AnalysisGrant grant = request.Grant;
        return grant.Target.SpaceId == _spaceId.Value
            && grant.Source.Kind
                == AnalysisGrantSourceKind.ExplicitAssetSelection
            && grant.Capabilities.Count == 1
            && grant.Capabilities[0]
                == AnalysisCapability.MetadataRuleCandidates
            && grant.Locator is AnalysisWholeAssetLocator
            && grant.Target.PageOrderVersion is null;
    }

    private static bool MatchesCreateAuthorization(
        IAnalysisGrantPersistenceCreateAuthorization authorization,
        AnalysisGrantCreateRequest request)
    {
        AnalysisGrantCreateRequest? bound = authorization.BoundRequest;
        if (bound is null
            || bound.ExpectedSourceGeneration
                != request.ExpectedSourceGeneration
            || bound.CreatedAtUtc.UtcTicks
                != request.CreatedAtUtc.UtcTicks)
        {
            return false;
        }

        try
        {
            return string.Equals(
                AnalysisGrantReplayRules
                    .ComputeCanonicalGrantFingerprint(bound.Grant),
                AnalysisGrantReplayRules
                    .ComputeCanonicalGrantFingerprint(request.Grant),
                StringComparison.Ordinal);
        }
        catch (Exception exception)
            when (exception is ArgumentException
                or AnalysisContractException)
        {
            return false;
        }
    }

    private bool TryMatchRevokeAuthorization(
        IAnalysisGrantPersistenceRevokeAuthorization authorization,
        AnalysisGrantRevokeRequest request,
        out AnalysisGrantSourceGeneration? authorizedExpected)
    {
        authorizedExpected = null;
        AnalysisGrantRevokeRequest? bound = authorization.BoundRequest;
        AnalysisGrantSourceGeneration? expected =
            authorization.ExpectedGeneration;
        if (bound is null
            || expected is null
            || expected.SpaceId != _spaceId.Value
            || expected.RevocationGeneration
                != request.ExpectedRevocationGeneration
            || !MatchesRevokeRequest(bound, request))
        {
            return false;
        }
        authorizedExpected = expected;
        return true;
    }

    private static bool MatchesRevokeRequest(
        AnalysisGrantRevokeRequest first,
        AnalysisGrantRevokeRequest second) =>
        first.RevocationId == second.RevocationId
        && first.GrantId == second.GrantId
        && first.ExpectedAuthorizationRevision
            == second.ExpectedAuthorizationRevision
        && first.ExpectedRevocationGeneration
            == second.ExpectedRevocationGeneration
        && first.NextRevocationGeneration
            == second.NextRevocationGeneration
        && first.RevokedAtUtc.UtcTicks
            == second.RevokedAtUtc.UtcTicks;

    private static AnalysisGrantCreateResult CreateResult(
        AnalysisGrantCreateStatus status,
        string? reasonCode) =>
        new(status, Record: null, reasonCode);

    private static AnalysisGrantCreateResult MapCreateBindingFailure(
        AnalysisConsentGrantBindingResult binding)
    {
        AnalysisGrantCreateStatus status = binding.Status switch
        {
            AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch =>
                AnalysisGrantCreateStatus.SourceChanged,
            AnalysisConsentGrantBindingStatus.Unknown =>
                AnalysisGrantCreateStatus.Unknown,
            _ => AnalysisGrantCreateStatus.Unauthorized
        };
        return CreateResult(
            status,
            binding.ReasonCode ?? CreateGrantBindingMismatch);
    }

    private static bool IsTrustedUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

    private static AnalysisGrantRevokeResult RevokeResult(
        AnalysisGrantRevokeStatus status,
        string? reasonCode) =>
        new(status, Record: null, reasonCode);
}
