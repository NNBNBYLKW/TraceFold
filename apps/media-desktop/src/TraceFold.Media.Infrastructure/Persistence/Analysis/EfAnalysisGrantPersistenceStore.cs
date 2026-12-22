using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Grant persistence consumer. Reads require a retained exact managed-space use;
/// new writes additionally require independent exact-effect authorization after
/// historical replay has been ruled out. No authority provider is registered in
/// this source.
/// </summary>
internal sealed partial class EfAnalysisGrantPersistenceStore(
    SpaceId spaceId,
    IAnalysisGrantPersistenceSpaceGate? spaceGate = null,
    IAnalysisGrantPersistenceWriteGate? writeGate = null,
    TimeProvider? timeProvider = null)
    : IAnalysisGrantPersistenceStore
{
    private const string GrantReadUnknown =
        "analysis.grant.read_unknown";
    private const string SourceGenerationReadUnknown =
        "analysis.source_generation.read_unknown";
    private const string SpaceAccessUnavailable =
        "analysis.grant.space_access_unavailable";
    private const string SpaceAccessInvalid =
        "analysis.grant.space_access_invalid";
    private const string CleanupUnknown =
        "analysis.grant.cleanup_unknown";

    private readonly SpaceId _spaceId = spaceId.IsAssigned
        ? spaceId
        : throw new ArgumentException(
            "An assigned analysis space binding is required.",
            nameof(spaceId));
    private readonly IAnalysisGrantPersistenceSpaceGate? _spaceGate =
        spaceGate;
    private readonly IAnalysisGrantPersistenceWriteGate? _writeGate =
        writeGate;
    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;

    public async Task<AnalysisGrantReadResult> FindAsync(
        Guid grantId,
        CancellationToken cancellationToken) =>
        (await FindExecutionAsync(grantId, cancellationToken)).Result;

    internal async Task<
        AnalysisGrantExecutionResult<AnalysisGrantReadResult>>
        FindExecutionAsync(
            Guid grantId,
            CancellationToken cancellationToken)
    {
        if (grantId == Guid.Empty)
        {
            return new(
                new AnalysisGrantReadResult(
                    AnalysisGrantReadStatus.Unknown,
                    Record: null,
                    "analysis.grant.read_invalid"),
                Diagnostic: null);
        }

        var capture = new AnalysisGrantExecutionCapture();
        AnalysisGrantReadResult result = new(
            AnalysisGrantReadStatus.Unknown,
            Record: null,
            GrantReadUnknown);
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
                != AnalysisGrantPersistenceGateStatus.Verified
                || spaceUse is null)
            {
                result = new(
                    AnalysisGrantReadStatus.Unknown,
                    Record: null,
                    access.ReasonCode ?? SpaceAccessUnavailable);
                capture.ObservePrimary(
                    result.ReasonCode!,
                    cause: null);
            }
            else
            {
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                StoredGrant? stored =
                    await ReadGrantAsync(
                        context,
                        _spaceId,
                        grantId,
                        cancellationToken);
                result = stored is null
                    ? new(
                        AnalysisGrantReadStatus.NotFound,
                        Record: null,
                        ReasonCode: null)
                    : new(
                        AnalysisGrantReadStatus.Found,
                        stored.Record,
                        ReasonCode: null);
            }
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            capture.ObservePrimary(GrantReadUnknown, exception);
            result = new(
                AnalysisGrantReadStatus.Unknown,
                Record: null,
                GrantReadUnknown);
        }
        catch (Exception exception)
        {
            string reasonCode =
                UnknownReason(exception, GrantReadUnknown);
            capture.ObservePrimary(reasonCode, exception);
            result = new(
                AnalysisGrantReadStatus.Unknown,
                Record: null,
                reasonCode);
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
            ExceptionDispatchInfo.Capture(cancellation).Throw();
        }
        if (capture.CleanupFailures.Count > 0)
        {
            if (result.Status == AnalysisGrantReadStatus.Unknown
                && result.ReasonCode is string businessReason)
            {
                capture.ObservePrimary(businessReason, cause: null);
            }
            string reasonCode =
                result.ReasonCode
                ?? capture.PrimaryCode
                ?? CleanupUnknown;
            result = new(
                AnalysisGrantReadStatus.Unknown,
                Record: null,
                reasonCode);
        }
        return new(
            result,
            capture.BuildDiagnostic(
                result.ReasonCode ?? GrantReadUnknown));
    }

    public async Task<AnalysisSourceGenerationReadResult>
        ReadCurrentSourceGenerationAsync(
            Guid spaceId,
            CancellationToken cancellationToken)
    {
        if (spaceId != _spaceId.Value)
        {
            return new(
                AnalysisSourceGenerationReadStatus.Unknown,
                Generation: null,
                "analysis.source_generation.read_space_mismatch");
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
                return new(
                    AnalysisSourceGenerationReadStatus.Unknown,
                    Generation: null,
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }

            await using (spaceUse)
            {
                await using IAnalysisGrantPersistenceContextUse contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                AnalysisGrantSourceGeneration? generation =
                    await ReadGenerationAsync(
                        context,
                        _spaceId,
                        cancellationToken);
                return generation is null
                    ? new(
                        AnalysisSourceGenerationReadStatus.NotFound,
                        Generation: null,
                        ReasonCode: null)
                    : new(
                        AnalysisSourceGenerationReadStatus.Found,
                        generation,
                        ReasonCode: null);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new(
                AnalysisSourceGenerationReadStatus.Unknown,
                Generation: null,
                UnknownReason(
                    exception,
                    SourceGenerationReadUnknown));
        }
    }

    private async ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>>
        AcquireSpaceUseAsync(
            CancellationToken cancellationToken,
            AnalysisGrantExecutionCapture? capture = null)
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
                SpaceAccessInvalid,
                capture,
                AnalysisGrantExecutionCleanupStage.SpaceUse);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            capture?.ObservePrimary(
                SpaceAccessUnavailable,
                exception);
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
            string invalidReason,
            AnalysisGrantExecutionCapture? capture = null,
            AnalysisGrantExecutionCleanupStage cleanupStage =
                AnalysisGrantExecutionCleanupStage.SpaceUse)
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
                    capture?.ObservePrimary(
                        invalidReason,
                        cause: null);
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
                capture?.ObservePrimary(
                    result.ReasonCode ?? invalidReason,
                    cause: null);
                return AnalysisGrantPersistenceGateResult<T>
                    .Unknown(
                        result.ReasonCode ?? invalidReason);
            }
            return result;
        }
        finally
        {
            if (owned is not null)
            {
                if (capture is null)
                {
                    await owned.DisposeAsync();
                }
                else
                {
                    try
                    {
                        await owned.DisposeAsync();
                    }
                    catch (Exception exception)
                    {
                        capture.AddCleanup(cleanupStage, exception);
                    }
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

    private static async Task<StoredGrant?> ReadGrantAsync(
        MediaDesktopDbContext context,
        SpaceId spaceId,
        Guid grantId,
        CancellationToken cancellationToken)
    {
        StoredGrant? stored =
            await ReadRawGrantAsync(
                context,
                spaceId,
                grantId,
                cancellationToken);
        if (stored is null)
        {
            return null;
        }

        if (stored.Record.RevokedAtUtc is not null
            || stored.Record.RevocationId is not null)
        {
            await RequireAckMatchesAsync(
                context,
                spaceId,
                stored.Row,
                stored.Record,
                cancellationToken);
        }
        return stored;
    }

    private static async Task<StoredGrant?> ReadRawGrantAsync(
        MediaDesktopDbContext context,
        SpaceId spaceId,
        Guid grantId,
        CancellationToken cancellationToken)
    {
        AnalysisGrantPersistenceRow? row =
            await context
                .Set<AnalysisGrantPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId.Value
                        && value.GrantId == grantId,
                    cancellationToken);
        return row is null
            ? null
            : new(
                row,
                AnalysisGrantPersistenceRowCodec.Decode(row));
    }

    private static async Task RequireAckMatchesAsync(
        MediaDesktopDbContext context,
        SpaceId spaceId,
        AnalysisGrantPersistenceRow grantRow,
        AnalysisGrantPersistenceRecord record,
        CancellationToken cancellationToken)
    {
        if (record.RevocationId is not Guid revocationId)
        {
            throw new AnalysisPersistenceRowException(
                RevokeAckInvalid,
                "A revoked grant requires a revocation ID.");
        }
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
            throw new AnalysisPersistenceRowException(
                RevokeAckMissing,
                "A revoked grant requires its immutable acknowledgement.");
        }

        AnalysisGrantRevokeAckPersistenceData ack =
            AnalysisGrantRevokeAckPersistenceRowCodec.Decode(
                ackRow,
                grantRow);
        if (ack.Request.GrantId != record.Grant.GrantId
            || ack.ExpectedGeneration.SpaceId != spaceId.Value
            || ack.NextGeneration.SpaceId != spaceId.Value
            || ack.PostRevokedGrant.Grant.GrantId
                != record.Grant.GrantId
            || ack.PostRevokedGrant.RevocationId != revocationId)
        {
            throw new AnalysisPersistenceRowException(
                RevokeAckInvalid,
                "Grant revocation acknowledgement does not match its original generation.");
        }

        AnalysisGrantRevokeResult replay =
            AnalysisGrantReplayRules.ReplayRevoke(
                spaceId.Value,
                ack.Request,
                ack.Request,
                record);
        if (replay.Status
            != AnalysisGrantRevokeStatus.AlreadyRevoked)
        {
            throw new AnalysisPersistenceRowException(
                RevokeAckInvalid,
                "Grant revocation acknowledgement failed historical replay validation.");
        }
    }

    private static async Task<AnalysisGrantSourceGeneration?>
        ReadGenerationAsync(
            MediaDesktopDbContext context,
            SpaceId spaceId,
            CancellationToken cancellationToken)
    {
        StoredGeneration? stored =
            await ReadGenerationRowAsync(
                context,
                spaceId,
                cancellationToken);
        return stored?.Generation;
    }

    private static async Task<StoredGeneration?>
        ReadGenerationRowAsync(
            MediaDesktopDbContext context,
            SpaceId spaceId,
            CancellationToken cancellationToken)
    {
        AnalysisSourceGenerationPersistenceRow? row =
            await context
                .Set<AnalysisSourceGenerationPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId.Value,
                    cancellationToken);
        return row is null
            ? null
            : new(
                row,
                AnalysisGrantPersistenceRowCodec
                    .DecodeGeneration(row)
                    .Generation);
    }

    private static string UnknownReason(
        Exception exception,
        string fallback) =>
        exception is AnalysisPersistenceRowException row
            ? row.Code
            : fallback;

    private static async ValueTask TryDisposeAsync(
        IAsyncDisposable? disposable,
        AnalysisGrantExecutionCleanupStage stage,
        AnalysisGrantExecutionCapture capture)
    {
        if (disposable is null)
        {
            return;
        }
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            capture.AddCleanup(stage, exception);
        }
    }

    private sealed record StoredGrant(
        AnalysisGrantPersistenceRow Row,
        AnalysisGrantPersistenceRecord Record);

    private sealed record StoredGeneration(
        AnalysisSourceGenerationPersistenceRow Row,
        AnalysisGrantSourceGeneration Generation);
}
