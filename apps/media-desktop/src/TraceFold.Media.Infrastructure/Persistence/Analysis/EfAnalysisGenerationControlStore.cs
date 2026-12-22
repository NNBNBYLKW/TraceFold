using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Space-bound generation-control store. Every operation retains one exact
/// managed-space use and one provider-owned context use through its transaction
/// and cleanup. Missing real access fails closed before a context is opened.
/// </summary>
internal sealed class EfAnalysisGenerationControlStore(
    SpaceId spaceId,
    IAnalysisGrantPersistenceSpaceGate? spaceGate = null,
    CurrentSpaceAnalysisGenerationBoundaryVerifier? boundaryVerifier = null,
    TimeProvider? timeProvider = null) : IAnalysisGenerationControlStore
{
    private const string SpaceAccessUnavailable =
        "analysis.generation.space_access_unavailable";
    private const string SpaceAccessInvalid =
        "analysis.generation.space_access_invalid";
    private const string SpaceMismatch =
        "analysis.generation.space_mismatch";
    private const string AdvanceProducerUnavailable =
        "analysis.generation.advance_producer_unavailable";
    private const string CommitUnknown =
        "analysis.generation.commit_unknown";

    private readonly SpaceId _spaceId = spaceId.IsAssigned
        ? spaceId
        : throw new ArgumentException(
            "An assigned analysis space binding is required.",
            nameof(spaceId));
    private readonly IAnalysisGrantPersistenceSpaceGate? _spaceGate =
        spaceGate;
    private readonly CurrentSpaceAnalysisGenerationBoundaryVerifier?
        _boundaryVerifier =
        boundaryVerifier;
    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;

    public async Task<AnalysisGenerationOperationLookupResult>
        FindOperationAsync(
            Guid operationId,
            CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty)
        {
            return AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);
        }

        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(cancellationToken);
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return AnalysisGenerationOperationLookupResult.Unknown(
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

            await using (spaceUse)
            {
                await using IAnalysisGrantPersistenceContextUse contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                return await ReadOperationAsync(
                    contextUse.Context,
                    operationId,
                    _spaceId,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return AnalysisGenerationOperationLookupResult.Unknown(
                UnknownReason(exception));
        }
    }

    public async Task<AnalysisGenerationCurrentReadResult>
        ReadCurrentAsync(
            Guid spaceId,
            CancellationToken cancellationToken)
    {
        if (spaceId == Guid.Empty)
        {
            return AnalysisGenerationCurrentReadResult.Unknown(
                SpaceMismatch);
        }
        if (spaceId != _spaceId.Value)
        {
            return AnalysisGenerationCurrentReadResult.Unknown(
                SpaceMismatch);
        }

        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(cancellationToken);
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return AnalysisGenerationCurrentReadResult.Unknown(
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

            await using (spaceUse)
            {
                await using IAnalysisGrantPersistenceContextUse contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                return await ReadCurrentGenerationAsync(
                    contextUse.Context,
                    _spaceId.Value,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return AnalysisGenerationCurrentReadResult.Unknown(
                UnknownReason(exception));
        }
    }

    public async Task<AnalysisGenerationControlResult>
        InitializeIfAbsentAsync(
            AnalysisGenerationInitializeRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SpaceId != _spaceId.Value)
        {
            return Unknown(SpaceMismatch);
        }
        bool commitStarted = false;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(cancellationToken);
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return Unknown(
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

            await using (spaceUse)
            {
                await using IAnalysisGrantPersistenceContextUse contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;

                AnalysisGenerationOperationLookupResult preflight =
                    await ReadOperationAsync(
                        context,
                        request.OperationId,
                        _spaceId,
                        cancellationToken);
                AnalysisGenerationControlResult? replay =
                    ResolvePreflight(
                        preflight,
                        request.OperationId,
                        request.SpaceId,
                        request.EffectFingerprint);
                if (replay is not null)
                {
                    return replay;
                }
                CurrentSpaceAnalysisGenerationBoundaryVerifier?
                    boundaryVerifier = _boundaryVerifier;
                if (boundaryVerifier is null)
                {
                    return Unknown(SpaceAccessUnavailable);
                }

                AnalysisGenerationCurrentReadResult current =
                    await ReadCurrentGenerationAsync(
                        context,
                        request.SpaceId,
                        cancellationToken);
                AnalysisGenerationControlDecision decision =
                    AnalysisGenerationControlRules.EvaluateInitialize(
                        preflight,
                        current,
                        request);
                AnalysisGenerationControlResult? rejected =
                    ResolveDecision(decision);
                if (rejected is not null)
                {
                    return rejected;
                }

                AnalysisGenerationBoundaryVerificationResult verification =
                    boundaryVerifier.VerifyInitialize(
                        request,
                        spaceUse);
                if (!Verified(verification, request.EffectFingerprint))
                {
                    return Unknown(
                        verification.ReasonCode
                        ?? AnalysisGenerationControlCode.Unknown);
                }

                await using var transaction =
                    await context.Database.BeginTransactionAsync(
                        cancellationToken);
                AnalysisGenerationOperationLookupResult lockedOperation =
                    await ReadOperationAsync(
                        context,
                        request.OperationId,
                        _spaceId,
                        cancellationToken);
                replay = ResolvePreflight(
                    lockedOperation,
                    request.OperationId,
                    request.SpaceId,
                    request.EffectFingerprint);
                if (replay is not null)
                {
                    return replay;
                }

                current = await ReadCurrentGenerationAsync(
                    context,
                    request.SpaceId,
                    cancellationToken);
                decision = AnalysisGenerationControlRules.EvaluateInitialize(
                    lockedOperation,
                    current,
                    request);
                rejected = ResolveDecision(decision);
                if (rejected is not null)
                {
                    return rejected;
                }

                DateTimeOffset appliedAtUtc =
                    _timeProvider.GetUtcNow();
                AnalysisGenerationControlRecord record =
                    AnalysisGenerationControlRecord.FromInitialize(
                        request,
                        appliedAtUtc);
                AnalysisSourceGenerationPersistenceRow generationRow =
                    AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                        request.InitialGeneration,
                        appliedAtUtc);
                AnalysisGenerationControlPersistenceRow operationRow =
                    AnalysisGenerationControlPersistenceRowCodec.Encode(
                        record);
                AnalysisGenerationControlRecord canonicalRecord =
                    AnalysisGenerationControlPersistenceRowCodec.Decode(
                        operationRow);

                context.Set<AnalysisSourceGenerationPersistenceRow>()
                    .Add(generationRow);
                context.Set<AnalysisGenerationControlPersistenceRow>()
                    .Add(operationRow);
                int changed = await context.SaveChangesAsync(
                    cancellationToken);
                if (changed != 2)
                {
                    return Unknown(
                        AnalysisGenerationControlCode.Unknown);
                }

                commitStarted = true;
                await transaction.CommitAsync(cancellationToken);
                return AnalysisGenerationControlResult.Applied(
                    AnalysisGenerationControlStatus.Initialized,
                    canonicalRecord);
            }
        }
        catch (OperationCanceledException)
            when (commitStarted)
        {
            return Unknown(CommitUnknown);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
            when (commitStarted)
        {
            return Unknown(CommitUnknown);
        }
        catch (Exception exception)
        {
            return Unknown(UnknownReason(exception));
        }
    }

    public async Task<AnalysisGenerationControlResult>
        AdvanceAsync(
            AnalysisGenerationAdvanceRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SpaceId != _spaceId.Value)
        {
            return Unknown(SpaceMismatch);
        }

        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(cancellationToken);
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse spaceUse)
            {
                return Unknown(
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

            await using (spaceUse)
            {
                await using IAnalysisGrantPersistenceContextUse contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                AnalysisGenerationOperationLookupResult preflight =
                    await ReadOperationAsync(
                        contextUse.Context,
                        request.OperationId,
                        _spaceId,
                        cancellationToken);
                AnalysisGenerationControlResult? replay =
                    ResolvePreflight(
                        preflight,
                        request.OperationId,
                        request.SpaceId,
                        request.EffectFingerprint);
                return replay
                    ?? Unknown(AdvanceProducerUnavailable);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Unknown(UnknownReason(exception));
        }
    }

    private async ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>>
        AcquireSpaceUseAsync(CancellationToken cancellationToken)
    {
        if (_spaceGate is null)
        {
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    SpaceAccessUnavailable);
        }

        try
        {
            return await AcquireValidatedAsync(
                _spaceGate.AcquireAsync(
                    _spaceId,
                    cancellationToken),
                ValidSpaceUse,
                SpaceAccessInvalid);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    SpaceAccessUnavailable);
        }
    }

    private static async ValueTask<
        AnalysisGrantPersistenceGateResult<T>>
        AcquireValidatedAsync<T>(
            ValueTask<AnalysisGrantPersistenceGateResult<T>>
                acquisition,
            Func<T, bool> validate,
            string invalidReason)
        where T : class, IAsyncDisposable
    {
        T? owned = null;
        try
        {
            AnalysisGrantPersistenceGateResult<T> result =
                await acquisition;
            if (result.Status
                == AnalysisGrantPersistenceGateStatus.Verified)
            {
                owned = result.Value;
                if (owned is null || !validate(owned))
                {
                    return AnalysisGrantPersistenceGateResult<T>
                        .Unknown(invalidReason);
                }
                T accepted = owned;
                owned = null;
                return AnalysisGrantPersistenceGateResult<T>
                    .Verified(accepted);
            }
            if (result.Value is T rejected)
            {
                owned = rejected;
                return AnalysisGrantPersistenceGateResult<T>.Unknown(
                    result.ReasonCode ?? invalidReason);
            }
            return result;
        }
        finally
        {
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }
        }
    }

    private bool ValidSpaceUse(IAnalysisGrantPersistenceSpaceUse use)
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

    private static async Task<
        AnalysisGenerationOperationLookupResult>
        ReadOperationAsync(
            MediaDesktopDbContext context,
            Guid operationId,
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
    {
        Guid? owningSpaceId =
            await context
                .Set<AnalysisGenerationControlPersistenceRow>()
                .AsNoTracking()
                .Where(value => value.OperationId == operationId)
                .Select(value => (Guid?)value.SpaceId)
                .SingleOrDefaultAsync(
                    cancellationToken);
        if (owningSpaceId is not Guid ownerSpaceId)
        {
            return AnalysisGenerationOperationLookupResult.KnownAbsent();
        }
        if (ownerSpaceId != expectedSpaceId.Value)
        {
            return AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);
        }

        AnalysisGenerationControlPersistenceRow? row =
            await context
                .Set<AnalysisGenerationControlPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.OperationId == operationId
                        && value.SpaceId == ownerSpaceId,
                    cancellationToken);
        if (row is null)
        {
            return AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);
        }

        AnalysisGenerationControlRecord record =
            AnalysisGenerationControlPersistenceRowCodec.Decode(row);
        return record.SpaceId == expectedSpaceId.Value
            ? AnalysisGenerationOperationLookupResult.Found(record)
            : AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);
    }

    private static async Task<AnalysisGenerationCurrentReadResult>
        ReadCurrentGenerationAsync(
            MediaDesktopDbContext context,
            Guid spaceId,
            CancellationToken cancellationToken)
    {
        AnalysisSourceGenerationPersistenceRow? row =
            await context
                .Set<AnalysisSourceGenerationPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId,
                    cancellationToken);
        return row is null
            ? AnalysisGenerationCurrentReadResult.KnownAbsent()
            : AnalysisGenerationCurrentReadResult.Found(
                AnalysisGrantPersistenceRowCodec
                    .DecodeGeneration(row)
                    .Generation);
    }

    private static AnalysisGenerationControlResult?
        ResolvePreflight(
            AnalysisGenerationOperationLookupResult lookup,
            Guid operationId,
            Guid spaceId,
            string effectFingerprint)
    {
        if (lookup.Status
            == AnalysisGenerationOperationLookupStatus.Unknown)
        {
            return Unknown(
                lookup.ReasonCode
                ?? AnalysisGenerationControlCode
                    .OperationLookupUnknown);
        }
        if (lookup.Status
            == AnalysisGenerationOperationLookupStatus.KnownAbsent)
        {
            return null;
        }

        AnalysisGenerationControlRecord record =
            lookup.Record
            ?? throw new InvalidOperationException(
                "Found operation lookup requires a record.");
        if (record.OperationId == operationId
            && record.SpaceId == spaceId
            && string.Equals(
                record.EffectFingerprint,
                effectFingerprint,
                StringComparison.Ordinal))
        {
            return AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Replayed,
                record);
        }
        return AnalysisGenerationControlResult.Rejected(
            AnalysisGenerationControlStatus.Conflict,
            AnalysisGenerationControlCode.EffectConflict);
    }

    private static AnalysisGenerationControlResult?
        ResolveDecision(
            AnalysisGenerationControlDecision decision) =>
        decision.Status switch
        {
            AnalysisGenerationControlDecisionStatus.Apply => null,
            AnalysisGenerationControlDecisionStatus.Replayed =>
                decision.ExistingRecord is AnalysisGenerationControlRecord
                    record
                    ? AnalysisGenerationControlResult.Applied(
                        AnalysisGenerationControlStatus.Replayed,
                        record)
                    : Unknown(
                        AnalysisGenerationControlCode.Unknown),
            AnalysisGenerationControlDecisionStatus.AlreadyInitialized =>
                Rejected(
                    AnalysisGenerationControlStatus.AlreadyInitialized,
                    decision.ReasonCode),
            AnalysisGenerationControlDecisionStatus.NotInitialized =>
                Rejected(
                    AnalysisGenerationControlStatus.NotInitialized,
                    decision.ReasonCode),
            AnalysisGenerationControlDecisionStatus.StaleGeneration =>
                Rejected(
                    AnalysisGenerationControlStatus.StaleGeneration,
                    decision.ReasonCode),
            AnalysisGenerationControlDecisionStatus.Conflict =>
                Rejected(
                    AnalysisGenerationControlStatus.Conflict,
                    decision.ReasonCode),
            _ => Rejected(
                AnalysisGenerationControlStatus.Unknown,
                decision.ReasonCode)
        };

    private static AnalysisGenerationControlResult Rejected(
        AnalysisGenerationControlStatus status,
        string? reasonCode) =>
        AnalysisGenerationControlResult.Rejected(
            status,
            reasonCode
            ?? AnalysisGenerationControlCode.Unknown);

    private static AnalysisGenerationControlResult Unknown(
        string reasonCode) =>
        AnalysisGenerationControlResult.Rejected(
            AnalysisGenerationControlStatus.Unknown,
            string.IsNullOrWhiteSpace(reasonCode)
                ? AnalysisGenerationControlCode.Unknown
                : reasonCode);

    private static bool Verified(
        AnalysisGenerationBoundaryVerificationResult? verification,
        string effectFingerprint) =>
        verification is
        {
            Status:
                AnalysisGenerationBoundaryVerificationStatus.Verified,
            EffectFingerprint: string verifiedFingerprint
        }
        && string.Equals(
            verifiedFingerprint,
            effectFingerprint,
            StringComparison.Ordinal);

    private static string UnknownReason(Exception exception) =>
        exception is AnalysisPersistenceRowException row
            ? row.Code
            : AnalysisGenerationControlCode.Unknown;
}
