using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal enum AnalysisMetadataRuleRunAdmissionStatus
{
    Unknown = 0,
    Rejected = 1,
    CreatedButUnavailable = 2,
    Historical = 3,
    Ready = 4
}

internal sealed class AnalysisMetadataRuleRunRequest
{
    private readonly SemaphoreSlim _serialization = new(1, 1);
    private AnalysisMetadataRuleRunDerivedPlan? _plan;
    private bool _attemptStarted;

    private AnalysisMetadataRuleRunRequest(
        AnalysisConsentSourceKey source,
        Guid assetId,
        Guid requestId)
    {
        Source = source;
        AssetId = assetId;
        RequestId = requestId;
    }

    internal static AnalysisMetadataRuleRunRequest Create(
        AnalysisConsentSourceKey source,
        Guid assetId)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (assetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A non-empty MetadataRule asset ID is required.",
                nameof(assetId));
        }
        Guid requestId = Guid.NewGuid();
        if (requestId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "A MetadataRule request ID could not be created.");
        }
        return new(source, assetId, requestId);
    }

    internal AnalysisConsentSourceKey Source { get; }

    internal Guid AssetId { get; }

    internal Guid RequestId { get; }

    internal bool AttemptStarted => _attemptStarted;

    internal AnalysisMetadataRuleRunDerivedPlan? Plan => _plan;

    internal ValueTask EnterAsync(CancellationToken cancellationToken) =>
        new(_serialization.WaitAsync(cancellationToken));

    internal void Exit() => _serialization.Release();

    internal void StartAttempt(AnalysisMetadataRuleRunDerivedPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_attemptStarted || _plan is not null)
        {
            throw new InvalidOperationException(
                "A MetadataRule request attempt is immutable.");
        }
        _plan = plan;
        _attemptStarted = true;
    }
}

internal sealed record AnalysisMetadataRuleRunDerivedPlan(
    Guid SpaceId,
    AnalysisGrantCreateRequest Request,
    AnalysisTargetIdentity Target,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset LatestPermittedExpiryUtc,
    RootIdentity DataRootIdentity,
    RootIdentity DatabaseIdentity,
    Guid ApprovalOperationId,
    string ApprovalGroupFingerprint,
    int ApprovalGroupSchemaVersion);

internal sealed record AnalysisMetadataRuleRunAdmissionResult(
    AnalysisMetadataRuleRunAdmissionStatus Status,
    Guid? RequestId,
    Guid? GrantId,
    AnalysisGrantPersistenceRecord? Grant,
    AnalysisGrantValidationResult? Validation,
    string? ReasonCode)
{
    internal bool IsReady =>
        Status == AnalysisMetadataRuleRunAdmissionStatus.Ready
        && Grant is not null
        && Validation?.IsValid == true;
}

internal enum AnalysisGrantExecutionCleanupStage
{
    WriteAuthorization,
    Transaction,
    Connection,
    ContextUse,
    SpaceUse
}

internal sealed record AnalysisGrantExecutionCleanupFailure(
    AnalysisGrantExecutionCleanupStage Stage,
    Exception Cause);

internal sealed record AnalysisGrantExecutionDiagnostic(
    string PrimaryCode,
    AnalysisGrantExecutionCleanupStage? PrimaryStage,
    Exception? PrimaryCause,
    IReadOnlyList<AnalysisGrantExecutionCleanupFailure> CleanupFailures);

internal sealed record AnalysisGrantExecutionResult<T>(
    T Result,
    AnalysisGrantExecutionDiagnostic? Diagnostic);

internal sealed class AnalysisGrantExecutionCapture
{
    private readonly List<AnalysisGrantExecutionCleanupFailure>
        _cleanupFailures = [];

    internal string? PrimaryCode { get; private set; }

    internal Exception? PrimaryCause { get; private set; }

    internal bool WriteStarted { get; private set; }

    internal bool CommitStarted { get; private set; }

    internal IReadOnlyList<AnalysisGrantExecutionCleanupFailure>
        CleanupFailures => _cleanupFailures;

    internal void ObservePrimary(string primaryCode, Exception? cause)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryCode);
        if (PrimaryCode is not null)
        {
            return;
        }
        PrimaryCode = primaryCode;
        PrimaryCause = cause;
    }

    internal void AddCleanup(
        AnalysisGrantExecutionCleanupStage stage,
        Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        _cleanupFailures.Add(
            new AnalysisGrantExecutionCleanupFailure(stage, cause));
    }

    internal void MarkWriteStarted() => WriteStarted = true;

    internal void MarkCommitStarted() => CommitStarted = true;

    internal AnalysisGrantExecutionDiagnostic? BuildDiagnostic(
        string fallbackCode)
    {
        if (PrimaryCode is not null)
        {
            return new AnalysisGrantExecutionDiagnostic(
                PrimaryCode,
                null,
                PrimaryCause,
                Array.AsReadOnly(_cleanupFailures.ToArray()));
        }
        if (PrimaryCause is not null)
        {
            return new AnalysisGrantExecutionDiagnostic(
                fallbackCode,
                null,
                PrimaryCause,
                Array.AsReadOnly(_cleanupFailures.ToArray()));
        }
        if (_cleanupFailures.Count == 0)
        {
            return null;
        }
        return new AnalysisGrantExecutionDiagnostic(
            fallbackCode,
            _cleanupFailures[0].Stage,
            _cleanupFailures[0].Cause,
            Array.AsReadOnly(_cleanupFailures.Skip(1).ToArray()));
    }
}

internal sealed class AnalysisGrantExecutionScope<T>(
    T value,
    AnalysisGrantExecutionCleanupStage stage,
    AnalysisGrantExecutionCapture capture)
    : IAsyncDisposable
    where T : class, IAsyncDisposable
{
    internal T Value { get; } = value
        ?? throw new ArgumentNullException(nameof(value));

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Value.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            capture.AddCleanup(stage, exception);
        }
    }
}

internal sealed record AnalysisMetadataRuleRunAdmissionDiagnostic(
    Guid? RequestId,
    Guid? GrantId,
    AnalysisMetadataRuleRunAdmissionStatus Status,
    string? ReasonCode,
    AnalysisGrantExecutionDiagnostic Diagnostic);

internal interface IAnalysisMetadataRuleRunAdmissionDiagnosticSink
{
    ValueTask ReceiveAsync(AnalysisMetadataRuleRunAdmissionDiagnostic diagnostic);
}

internal sealed class AnalysisMetadataRuleRunAdmission
{
    private static readonly TimeSpan ShortGrantLifetime =
        TimeSpan.FromMinutes(5);

    private const string InvalidRequest =
        "analysis.metadata_rule_run.invalid_request";
    private const string SpaceUnavailable =
        "analysis.metadata_rule_run.space_unavailable";
    private const string SpaceInvalid =
        "analysis.metadata_rule_run.space_invalid";
    private const string ClockInvalid =
        "analysis.metadata_rule_run.clock_invalid";
    private const string ClockRegression =
        "analysis.metadata_rule_run.clock_regression";
    private const string GenerationMissing =
        "analysis.metadata_rule_run.generation_missing";
    private const string GenerationUnknown =
        "analysis.metadata_rule_run.generation_unknown";
    private const string TargetUnavailable =
        "analysis.metadata_rule_run.target_unavailable";
    private const string ApprovalInvalid =
        "analysis.metadata_rule_run.approval_invalid";
    private const string TimeInactive =
        "analysis.metadata_rule_run.time_inactive";
    private const string DerivationUnknown =
        "analysis.metadata_rule_run.derivation_unknown";
    private const string CleanupUnknown =
        "analysis.metadata_rule_run.cleanup_unknown";
    private const string GrantCreateUnknown =
        "analysis.metadata_rule_run.grant_create_unknown";
    private const string GrantValidationUnknown =
        "analysis.metadata_rule_run.grant_validation_unknown";
    private const string GrantUnavailable =
        "analysis.metadata_rule_run.grant_unavailable";
    private const string HistoricalAcknowledgement =
        "analysis.metadata_rule_run.historical_acknowledgement";
    private const string RecoveryNotFound =
        "analysis.metadata_rule_run.recovery_not_found";
    private const string RecordConflict =
        "analysis.metadata_rule_run.record_conflict";
    private const string PhysicalBindingMismatch =
        "analysis.metadata_rule_run.physical_binding_mismatch";
    private const string WriteAuthorityConsumed =
        "analysis.metadata_rule_run.write_authority_consumed";
    private const string RevokeUnsupported =
        "analysis.metadata_rule_run.revoke_unsupported";

    private readonly SpaceId _spaceId;
    private readonly IAnalysisGrantPersistenceSpaceGate _spaceGate;
    private readonly IAnalysisMetadataRuleRunAdmissionDiagnosticSink
        _diagnostics;
    private readonly TimeProvider _timeProvider;

    internal AnalysisMetadataRuleRunAdmission(
        SpaceId spaceId,
        IAnalysisGrantPersistenceSpaceGate spaceGate,
        IAnalysisMetadataRuleRunAdmissionDiagnosticSink diagnostics,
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
        _diagnostics = diagnostics
            ?? throw new ArgumentNullException(nameof(diagnostics));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal async ValueTask<AnalysisMetadataRuleRunAdmissionResult>
        AdmitAsync(
            AnalysisMetadataRuleRunRequest request,
            CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Rejected,
                requestId: null,
                grantId: null,
                grant: null,
                validation: null,
                InvalidRequest,
                InvalidRequest,
                cause: null,
                []);
        }
        if (request.Source.SpaceId != _spaceId.Value
            || request.Source.Kind
                != AnalysisGrantSourceKind.ExplicitAssetSelection)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Rejected,
                request.RequestId,
                grantId: null,
                grant: null,
                validation: null,
                InvalidRequest,
                InvalidRequest,
                cause: null,
                []);
        }

        await request
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            if (request.AttemptStarted)
            {
                if (request.Plan is not
                    AnalysisMetadataRuleRunDerivedPlan plan)
                {
                    return await CompleteFailureAsync(
                        AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                        request.RequestId,
                        grantId: null,
                        grant: null,
                        validation: null,
                        RecoveryNotFound,
                        RecoveryNotFound,
                        cause: null,
                        []);
                }
                return await RecoverAttemptAsync(
                    request,
                    plan,
                    cancellationToken);
            }

            DateTimeOffset startedAtUtc;
            try
            {
                startedAtUtc = _timeProvider.GetUtcNow();
            }
            catch (Exception exception)
            {
                return await CompleteFailureAsync(
                    AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                    request.RequestId,
                    grantId: null,
                    grant: null,
                    validation: null,
                    ClockInvalid,
                    ClockInvalid,
                    exception,
                    []);
            }
            if (!IsTrustedUtc(startedAtUtc))
            {
                return await CompleteFailureAsync(
                    AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                    request.RequestId,
                    grantId: null,
                    grant: null,
                    validation: null,
                    ClockInvalid,
                    ClockInvalid,
                    cause: null,
                    []);
            }

            DerivationOutcome derivation =
                await DeriveAsync(
                    request,
                    startedAtUtc,
                    cancellationToken);
            if (derivation.Diagnostic
                is AnalysisGrantExecutionDiagnostic derivationDiagnostic)
            {
                return await CompleteFailureAsync(
                    derivation.Status,
                    request.RequestId,
                    grantId: null,
                    grant: null,
                    validation: null,
                    derivation.ReasonCode ?? DerivationUnknown,
                    derivationDiagnostic.PrimaryCode,
                    derivationDiagnostic.PrimaryCause,
                    derivationDiagnostic.CleanupFailures,
                    derivationDiagnostic.PrimaryStage);
            }
            if (derivation.Plan is not
                AnalysisMetadataRuleRunDerivedPlan derivedPlan)
            {
                return await CompleteFailureAsync(
                    AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                    request.RequestId,
                    grantId: null,
                    grant: null,
                    validation: null,
                    DerivationUnknown,
                    DerivationUnknown,
                    cause: null,
                    []);
            }

            request.StartAttempt(derivedPlan);
            return await CreateAndValidateAsync(
                request,
                derivedPlan,
                cancellationToken);
        }
        finally
        {
            request.Exit();
        }
    }

    private async ValueTask<DerivationOutcome> DeriveAsync(
        AnalysisMetadataRuleRunRequest request,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken)
    {
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        IDbContextTransaction? transaction = null;
        var cleanupFailures =
            new List<AnalysisGrantExecutionCleanupFailure>(3);
        Exception? primaryCause = null;
        string? failureCode = null;
        AnalysisMetadataRuleRunAdmissionStatus failureStatus =
            AnalysisMetadataRuleRunAdmissionStatus.Unknown;
        AnalysisMetadataRuleRunDerivedPlan? plan = null;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await _spaceGate.AcquireAsync(
                    _spaceId,
                    cancellationToken);
            spaceUse = access.Value;
            if (access.Status
                == AnalysisGrantPersistenceGateStatus.Unauthorized)
            {
                failureStatus =
                    AnalysisMetadataRuleRunAdmissionStatus.Rejected;
                failureCode =
                    access.ReasonCode ?? SpaceUnavailable;
            }
            else if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || spaceUse is null)
            {
                failureCode =
                    access.ReasonCode ?? SpaceUnavailable;
            }
            else if (!ValidSpaceUse(spaceUse))
            {
                failureCode = SpaceInvalid;
            }
            else
            {
                RootIdentity dataRootIdentity =
                    spaceUse.Context.DataRoot.Identity;
                RootIdentity databaseIdentity =
                    spaceUse.DatabaseIdentity;
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                transaction =
                    await context.Database.BeginTransactionAsync(
                        cancellationToken);

                AnalysisGrantSourceGeneration? generation = null;
                AnalysisSourceGenerationPersistenceRow? generationRow =
                    await context
                        .Set<AnalysisSourceGenerationPersistenceRow>()
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            row => row.SpaceId == _spaceId.Value,
                            cancellationToken);
                if (generationRow is null)
                {
                    failureCode = GenerationMissing;
                }
                else
                {
                    try
                    {
                        generation =
                            AnalysisGrantPersistenceRowCodec
                                .DecodeGeneration(generationRow)
                                .Generation;
                    }
                    catch (AnalysisPersistenceRowException exception)
                    {
                        primaryCause = exception;
                        failureCode = GenerationUnknown;
                    }
                }

                if (generation is not null)
                {
                    DateTimeOffset evaluatedAtUtc =
                        _timeProvider.GetUtcNow();
                    if (!IsTrustedUtc(evaluatedAtUtc))
                    {
                        failureCode = ClockInvalid;
                    }
                    else if (evaluatedAtUtc < startedAtUtc)
                    {
                        failureStatus =
                            AnalysisMetadataRuleRunAdmissionStatus.Rejected;
                        failureCode = ClockRegression;
                    }
                    else
                    {
                        AnalysisConsentApprovalReadResult approval =
                            await AnalysisConsentApprovalReader.ReadAsync(
                                context,
                                request.Source,
                                cancellationToken);
                        AnalysisCurrentTargetsReadResult currentTargets =
                            await AnalysisGrantCurrentTargetReader.ReadAsync(
                                context,
                                _spaceId.Value,
                                [request.AssetId],
                                cancellationToken);
                        AnalysisTargetIdentity? currentTarget =
                            currentTargets.Targets.FirstOrDefault(target =>
                                target.AssetId == request.AssetId);
                        if (!currentTargets.IsReliable
                            || currentTarget is null)
                        {
                            failureStatus =
                                AnalysisMetadataRuleRunAdmissionStatus
                                    .Rejected;
                            failureCode = TargetUnavailable;
                        }
                        else
                        {
                            AnalysisConsentGrantBindingResult bindingResult =
                                AnalysisConsentSourceRules.BindGrant(
                                    request.Source,
                                    approval.HeadRead,
                                    approval.ReceiptRead,
                                    generation,
                                    currentTarget,
                                    AnalysisWholeAssetLocator.Instance,
                                    AnalysisCapability
                                        .MetadataRuleCandidates,
                                    evaluatedAtUtc);
                            if (bindingResult.Status
                                    == AnalysisConsentGrantBindingStatus
                                        .Unknown)
                            {
                                primaryCause = approval.PrimaryCause;
                                failureCode =
                                    bindingResult.ReasonCode
                                    ?? ApprovalInvalid;
                            }
                            else if (bindingResult.Status
                                    != AnalysisConsentGrantBindingStatus
                                        .Eligible
                                || bindingResult.Binding
                                    is not AnalysisConsentGrantBinding
                                        binding
                                || approval.HeadRead.Head
                                    is not AnalysisConsentSourceHead head
                                || approval.ReceiptRead.Receipt
                                    is not AnalysisConsentOperationReceipt
                                        receipt
                                || head.ApprovedScope
                                    is not AnalysisConsentScope scope)
                            {
                                failureStatus =
                                    AnalysisMetadataRuleRunAdmissionStatus
                                        .Rejected;
                                failureCode =
                                    bindingResult.ReasonCode
                                    ?? ApprovalInvalid;
                            }
                            else
                            {
                                DateTimeOffset shortExpiry =
                                    evaluatedAtUtc.Add(
                                        ShortGrantLifetime);
                                DateTimeOffset expiresAtUtc =
                                    shortExpiry < scope.TimePolicy.ExpiresAtUtc
                                        ? shortExpiry
                                        : scope.TimePolicy.ExpiresAtUtc;
                                if (expiresAtUtc <= evaluatedAtUtc)
                                {
                                    failureStatus =
                                        AnalysisMetadataRuleRunAdmissionStatus
                                            .Rejected;
                                    failureCode = TimeInactive;
                                }
                                else
                                {
                                    AnalysisGrant grant =
                                        AnalysisGrant.Create(
                                            request.RequestId,
                                            currentTarget,
                                            AnalysisWholeAssetLocator
                                                .Instance,
                                            [AnalysisCapability
                                                .MetadataRuleCandidates],
                                            binding.GrantSource,
                                            binding.AuthorizationRevision,
                                            evaluatedAtUtc,
                                            expiresAtUtc,
                                            binding.CurrentGeneration
                                                .RevocationGeneration);
                                    var createRequest =
                                        new AnalysisGrantCreateRequest(
                                            grant,
                                            generation,
                                            evaluatedAtUtc);
                                    if (!AnalysisConsentGrantWindow
                                            .MatchesBinding(
                                                grant,
                                                binding)
                                        || !AnalysisConsentGrantWindow
                                            .Matches(
                                                grant,
                                                head,
                                                receipt,
                                                evaluatedAtUtc))
                                    {
                                        failureStatus =
                                            AnalysisMetadataRuleRunAdmissionStatus
                                                .Rejected;
                                        failureCode = TimeInactive;
                                    }
                                    else
                                    {
                                        plan =
                                            new AnalysisMetadataRuleRunDerivedPlan(
                                                _spaceId.Value,
                                                createRequest,
                                                currentTarget,
                                                evaluatedAtUtc,
                                                expiresAtUtc,
                                                dataRootIdentity,
                                                databaseIdentity,
                                                receipt.OperationId,
                                                receipt.GroupFingerprint,
                                                receipt.GroupSchemaVersion);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            primaryCause = exception;
        }
        catch (Exception exception)
        {
            primaryCause = exception;
            failureCode = DerivationUnknown;
        }
        finally
        {
            await TryDisposeAsync(
                transaction,
                AnalysisGrantExecutionCleanupStage.Transaction,
                cleanupFailures);
            await TryDisposeAsync(
                contextUse,
                AnalysisGrantExecutionCleanupStage.ContextUse,
                cleanupFailures);
            await TryDisposeAsync(
                spaceUse,
                AnalysisGrantExecutionCleanupStage.SpaceUse,
                cleanupFailures);
        }

        if (primaryCause is OperationCanceledException
            && cancellationToken.IsCancellationRequested
            && cleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primaryCause).Throw();
        }

        if (cleanupFailures.Count > 0)
        {
            bool hasEstablishedPrimary =
                failureCode is not null || primaryCause is not null;
            Exception? effectiveCause = primaryCause;
            AnalysisGrantExecutionCleanupStage? primaryStage = null;
            IReadOnlyList<AnalysisGrantExecutionCleanupFailure>
                remainingFailures =
                    Array.AsReadOnly(cleanupFailures.ToArray());
            if (!hasEstablishedPrimary)
            {
                effectiveCause = cleanupFailures[0].Cause;
                primaryStage = cleanupFailures[0].Stage;
                remainingFailures = Array.AsReadOnly(
                    cleanupFailures.Skip(1).ToArray());
            }
            string primaryCode =
                failureCode
                ?? (primaryCause is null
                    ? CleanupUnknown
                    : DerivationUnknown);
            return new(
                Plan: null,
                Status: AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                ReasonCode: failureCode ?? CleanupUnknown,
                Diagnostic: new AnalysisGrantExecutionDiagnostic(
                    primaryCode,
                    primaryStage,
                    effectiveCause,
                    remainingFailures));
        }
        if (primaryCause is not null)
        {
            string reasonCode = failureCode ?? DerivationUnknown;
            return new(
                Plan: null,
                Status: AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                ReasonCode: reasonCode,
                Diagnostic: new AnalysisGrantExecutionDiagnostic(
                    reasonCode,
                    null,
                    primaryCause,
                    Array.Empty<AnalysisGrantExecutionCleanupFailure>()));
        }
        if (plan is not null)
        {
            return new(
                plan,
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                ReasonCode: null,
                Diagnostic: null);
        }

        string failureReason = failureCode ?? DerivationUnknown;
        return new(
            Plan: null,
            failureStatus,
            failureReason,
            new AnalysisGrantExecutionDiagnostic(
                failureReason,
                null,
                null,
                Array.Empty<AnalysisGrantExecutionCleanupFailure>()));
    }

    private async ValueTask<AnalysisMetadataRuleRunAdmissionResult>
        CreateAndValidateAsync(
            AnalysisMetadataRuleRunRequest request,
            AnalysisMetadataRuleRunDerivedPlan plan,
            CancellationToken cancellationToken)
    {
        var auxiliaryCapture = new AnalysisGrantExecutionCapture();
        var physicalGate = new ExpectedBindingSpaceGate(
            _spaceGate,
            _spaceId,
            plan.DataRootIdentity,
            plan.DatabaseIdentity,
            auxiliaryCapture);
        var writeGate = new CreateOnlyGate(
            _spaceId,
            plan.DataRootIdentity,
            plan.DatabaseIdentity,
            plan.Request,
            plan.IssuedAtUtc,
            plan.LatestPermittedExpiryUtc);
        var store = new EfAnalysisGrantPersistenceStore(
            _spaceId,
            physicalGate,
            writeGate,
            _timeProvider);

        AnalysisGrantExecutionResult<AnalysisGrantCreateResult>
            createExecution;
        try
        {
            createExecution = await store.CreateExecutionAsync(
                plan.Request,
                cancellationToken);
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                plan.Request.Grant.GrantId,
                grant: null,
                validation: null,
                GrantCreateUnknown,
                GrantCreateUnknown,
                exception,
                auxiliaryCapture.CleanupFailures);
        }
        catch (Exception exception)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                plan.Request.Grant.GrantId,
                grant: null,
                validation: null,
                GrantCreateUnknown,
                GrantCreateUnknown,
                exception,
                auxiliaryCapture.CleanupFailures);
        }
        AnalysisGrantCreateResult create = createExecution.Result;
        AnalysisGrantExecutionDiagnostic? combinedDiagnostic =
            MergeExecutionDiagnostics(
                createExecution.Diagnostic,
                auxiliaryCapture.BuildDiagnostic(
                    create.ReasonCode ?? GrantCreateUnknown));

        if (create.Status == AnalysisGrantCreateStatus.Idempotent)
        {
            if (create.Record is not
                    AnalysisGrantPersistenceRecord historical
                || !MatchesPlan(historical, plan))
            {
                return await CompleteExecutionFailureAsync(
                    AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                    request.RequestId,
                    plan.Request.Grant.GrantId,
                    create.Record,
                    validation: null,
                    RecordConflict,
                    combinedDiagnostic,
                    []);
            }
            return new(
                AnalysisMetadataRuleRunAdmissionStatus.Historical,
                request.RequestId,
                historical.Grant.GrantId,
                historical,
                Validation: null,
                HistoricalAcknowledgement);
        }
        if (create.Status == AnalysisGrantCreateStatus.Created)
        {
            if (create.Record is not
                    AnalysisGrantPersistenceRecord created
                || !MatchesPlan(created, plan))
            {
                return await CompleteExecutionFailureAsync(
                    AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                    request.RequestId,
                    plan.Request.Grant.GrantId,
                    create.Record,
                    validation: null,
                    RecordConflict,
                    combinedDiagnostic,
                    []);
            }
            return await ValidateCreatedAsync(
                request,
                plan,
                created,
                physicalGate,
                auxiliaryCapture,
                combinedDiagnostic,
                cancellationToken);
        }
        if (create.Status is AnalysisGrantCreateStatus.Conflict
            or AnalysisGrantCreateStatus.SourceChanged
            or AnalysisGrantCreateStatus.Unauthorized)
        {
            return await CompleteExecutionFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Rejected,
                request.RequestId,
                plan.Request.Grant.GrantId,
                create.Record,
                validation: null,
                create.ReasonCode ?? GrantUnavailable,
                combinedDiagnostic,
                []);
        }
        return await CompleteExecutionFailureAsync(
            AnalysisMetadataRuleRunAdmissionStatus.Unknown,
            request.RequestId,
            plan.Request.Grant.GrantId,
            create.Record,
            validation: null,
            create.ReasonCode ?? GrantCreateUnknown,
            combinedDiagnostic,
            []);
    }

    private async ValueTask<AnalysisMetadataRuleRunAdmissionResult>
        ValidateCreatedAsync(
            AnalysisMetadataRuleRunRequest request,
            AnalysisMetadataRuleRunDerivedPlan plan,
            AnalysisGrantPersistenceRecord grant,
            IAnalysisGrantPersistenceSpaceGate physicalGate,
            AnalysisGrantExecutionCapture auxiliaryCapture,
            AnalysisGrantExecutionDiagnostic? createDiagnostic,
            CancellationToken cancellationToken)
    {
        AnalysisGrantExecutionResult<AnalysisGrantValidationResult>
            validationExecution;
        try
        {
            var validator = new EfAnalysisGrantValidator(
                _spaceId,
                physicalGate,
                _timeProvider);
            validationExecution = await validator.ValidateExecutionAsync(
                new AnalysisGrantValidationRequest(
                    grant.Grant.GrantId,
                    plan.Target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    plan.IssuedAtUtc),
                cancellationToken);
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                grant.Grant.GrantId,
                grant,
                validation: null,
                GrantValidationUnknown,
                GrantValidationUnknown,
                exception,
                auxiliaryCapture.CleanupFailures);
        }
        catch (Exception exception)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                grant.Grant.GrantId,
                grant,
                validation: null,
                GrantValidationUnknown,
                GrantValidationUnknown,
                exception,
                auxiliaryCapture.CleanupFailures);
        }
        AnalysisGrantValidationResult validation =
            validationExecution.Result;
        AnalysisGrantExecutionDiagnostic? incomingDiagnostic =
            MergeExecutionDiagnostics(
                createDiagnostic,
                MergeExecutionDiagnostics(
                    validationExecution.Diagnostic,
                    auxiliaryCapture.BuildDiagnostic(
                        validation.ReasonCode
                            ?? GrantValidationUnknown)));

        if (auxiliaryCapture.CleanupFailures.Count > 0)
        {
            return await CompleteExecutionFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                grant.Grant.GrantId,
                grant,
                validation,
                validation.ReasonCode ?? CleanupUnknown,
                incomingDiagnostic,
                []);
        }
        if (validation.Status == AnalysisGrantValidationStatus.Unknown)
        {
            return await CompleteExecutionFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                grant.Grant.GrantId,
                grant,
                validation,
                validation.ReasonCode ?? GrantValidationUnknown,
                incomingDiagnostic,
                []);
        }
        if (validation.IsValid
            && validation.ValidatedGrant is AnalysisGrant validated
            && AnalysisGrantReplayRules
                .ComputeCanonicalGrantFingerprint(validated)
                .Equals(
                    AnalysisGrantReplayRules
                        .ComputeCanonicalGrantFingerprint(grant.Grant),
                    StringComparison.Ordinal))
        {
            return new(
                AnalysisMetadataRuleRunAdmissionStatus.Ready,
                request.RequestId,
                grant.Grant.GrantId,
                grant,
                validation,
                ReasonCode: null);
        }

        return await CompleteExecutionFailureAsync(
            AnalysisMetadataRuleRunAdmissionStatus.CreatedButUnavailable,
            request.RequestId,
            grant.Grant.GrantId,
            grant,
            validation,
            validation.ReasonCode ?? GrantUnavailable,
            incomingDiagnostic,
            []);
    }

    private async ValueTask<AnalysisMetadataRuleRunAdmissionResult>
        RecoverAttemptAsync(
            AnalysisMetadataRuleRunRequest request,
            AnalysisMetadataRuleRunDerivedPlan plan,
            CancellationToken cancellationToken)
    {
        if (plan.SpaceId != _spaceId.Value)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                plan.Request.Grant.GrantId,
                grant: null,
                validation: null,
                RecoveryNotFound,
                RecoveryNotFound,
                cause: null,
                []);
        }

        var auxiliaryCapture = new AnalysisGrantExecutionCapture();
        var physicalGate = new ExpectedBindingSpaceGate(
            _spaceGate,
            _spaceId,
            plan.DataRootIdentity,
            plan.DatabaseIdentity,
            auxiliaryCapture);
        var store = new EfAnalysisGrantPersistenceStore(
            _spaceId,
            physicalGate,
            writeGate: null,
            _timeProvider);
        AnalysisGrantExecutionResult<AnalysisGrantReadResult> readExecution;
        try
        {
            readExecution = await store.FindExecutionAsync(
                plan.Request.Grant.GrantId,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return await CompleteFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                plan.Request.Grant.GrantId,
                grant: null,
                validation: null,
                RecoveryNotFound,
                RecoveryNotFound,
                exception,
                auxiliaryCapture.CleanupFailures);
        }
        AnalysisGrantReadResult read = readExecution.Result;
        AnalysisGrantExecutionDiagnostic? combinedDiagnostic =
            MergeExecutionDiagnostics(
                readExecution.Diagnostic,
                auxiliaryCapture.BuildDiagnostic(
                    read.ReasonCode ?? RecoveryNotFound));

        if (auxiliaryCapture.CleanupFailures.Count > 0)
        {
            return await CompleteExecutionFailureAsync(
                AnalysisMetadataRuleRunAdmissionStatus.Unknown,
                request.RequestId,
                plan.Request.Grant.GrantId,
                read.Record,
                validation: null,
                read.ReasonCode ?? CleanupUnknown,
                combinedDiagnostic,
                []);
        }
        if (read.Status == AnalysisGrantReadStatus.Found
            && read.Record is AnalysisGrantPersistenceRecord record
            && MatchesPlan(record, plan))
        {
            return new(
                AnalysisMetadataRuleRunAdmissionStatus.Historical,
                request.RequestId,
                record.Grant.GrantId,
                record,
                Validation: null,
                HistoricalAcknowledgement);
        }

        string reasonCode = read.Status == AnalysisGrantReadStatus.Found
            ? RecordConflict
            : read.ReasonCode ?? RecoveryNotFound;
        return await CompleteExecutionFailureAsync(
            AnalysisMetadataRuleRunAdmissionStatus.Unknown,
            request.RequestId,
            plan.Request.Grant.GrantId,
            read.Record,
            validation: null,
            reasonCode,
            combinedDiagnostic,
            []);
    }

    private async ValueTask<AnalysisMetadataRuleRunAdmissionResult>
        CompleteFailureAsync(
            AnalysisMetadataRuleRunAdmissionStatus status,
            Guid? requestId,
            Guid? grantId,
            AnalysisGrantPersistenceRecord? grant,
            AnalysisGrantValidationResult? validation,
            string reasonCode,
            string primaryCode,
            Exception? cause,
            IReadOnlyList<AnalysisGrantExecutionCleanupFailure>
                cleanupFailures,
            AnalysisGrantExecutionCleanupStage? primaryStage = null)
    {
        var diagnostic = new AnalysisMetadataRuleRunAdmissionDiagnostic(
            requestId,
            grantId,
            status,
            reasonCode,
            new AnalysisGrantExecutionDiagnostic(
                primaryCode,
                primaryStage,
                cause,
                cleanupFailures));
        try
        {
            await _diagnostics
                .ReceiveAsync(diagnostic)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Diagnostics are out-of-band and cannot replace the
            // admission result.
        }
        return new(status, requestId, grantId, grant, validation, reasonCode);
    }

    private async ValueTask<AnalysisMetadataRuleRunAdmissionResult>
        CompleteExecutionFailureAsync(
            AnalysisMetadataRuleRunAdmissionStatus status,
            Guid? requestId,
            Guid? grantId,
            AnalysisGrantPersistenceRecord? grant,
            AnalysisGrantValidationResult? validation,
            string reasonCode,
            AnalysisGrantExecutionDiagnostic? diagnostic,
            IReadOnlyList<AnalysisGrantExecutionCleanupFailure>
                additionalCleanupFailures)
    {
        string primaryCode = diagnostic?.PrimaryCode ?? reasonCode;
        AnalysisGrantExecutionCleanupStage? primaryStage =
            diagnostic?.PrimaryStage;
        Exception? cause = diagnostic?.PrimaryCause;
        IReadOnlyList<AnalysisGrantExecutionCleanupFailure>
            cleanupFailures;
        if (diagnostic is not null)
        {
            cleanupFailures = Array.AsReadOnly(
                diagnostic.CleanupFailures
                    .Concat(additionalCleanupFailures)
                    .ToArray());
        }
        else if (additionalCleanupFailures.Count > 0)
        {
            primaryStage = additionalCleanupFailures[0].Stage;
            cause = additionalCleanupFailures[0].Cause;
            cleanupFailures = Array.AsReadOnly(
                additionalCleanupFailures.Skip(1).ToArray());
        }
        else
        {
            cleanupFailures = additionalCleanupFailures;
        }
        return await CompleteFailureAsync(
            status,
            requestId,
            grantId,
            grant,
            validation,
            reasonCode,
            primaryCode,
            cause,
            cleanupFailures,
            primaryStage);
    }

    private static AnalysisGrantExecutionDiagnostic?
        MergeExecutionDiagnostics(
            AnalysisGrantExecutionDiagnostic? first,
            AnalysisGrantExecutionDiagnostic? second)
    {
        if (first is null)
        {
            return second;
        }
        if (second is null)
        {
            return first;
        }
        return new AnalysisGrantExecutionDiagnostic(
            first.PrimaryCode,
            first.PrimaryStage ?? second.PrimaryStage,
            first.PrimaryCause ?? second.PrimaryCause,
            Array.AsReadOnly(
                first.CleanupFailures
                    .Concat(second.CleanupFailures)
                    .ToArray()));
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

    private static bool MatchesPlan(
        AnalysisGrantPersistenceRecord record,
        AnalysisMetadataRuleRunDerivedPlan plan)
    {
        if (record.SourceGeneration != plan.Request.ExpectedSourceGeneration
            || record.CreatedAtUtc.UtcTicks
                != plan.Request.CreatedAtUtc.UtcTicks)
        {
            return false;
        }
        try
        {
            return string.Equals(
                AnalysisGrantReplayRules
                    .ComputeCanonicalGrantFingerprint(record.Grant),
                AnalysisGrantReplayRules
                    .ComputeCanonicalGrantFingerprint(
                        plan.Request.Grant),
                StringComparison.Ordinal);
        }
        catch (Exception exception)
            when (exception is ArgumentException
                or AnalysisContractException)
        {
            return false;
        }
    }

    private static async ValueTask TryDisposeAsync(
        IAsyncDisposable? disposable,
        AnalysisGrantExecutionCleanupStage stage,
        ICollection<AnalysisGrantExecutionCleanupFailure> failures)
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
            failures.Add(
                new AnalysisGrantExecutionCleanupFailure(
                    stage,
                    exception));
        }
    }

    private static bool IsTrustedUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

    private sealed record DerivationOutcome(
        AnalysisMetadataRuleRunDerivedPlan? Plan,
        AnalysisMetadataRuleRunAdmissionStatus Status,
        string? ReasonCode,
        AnalysisGrantExecutionDiagnostic? Diagnostic);

    private sealed class ExpectedBindingSpaceGate(
        IAnalysisGrantPersistenceSpaceGate inner,
        SpaceId spaceId,
        RootIdentity dataRootIdentity,
        RootIdentity databaseIdentity,
        AnalysisGrantExecutionCapture capture)
        : IAnalysisGrantPersistenceSpaceGate
    {
        public async ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> result =
                await inner.AcquireAsync(
                    expectedSpaceId,
                    cancellationToken);
            if (result.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || result.Value
                    is not IAnalysisGrantPersistenceSpaceUse use)
            {
                return result;
            }
            if (Matches(use, expectedSpaceId, spaceId, dataRootIdentity, databaseIdentity))
            {
                return result;
            }
            capture.ObservePrimary(
                PhysicalBindingMismatch,
                cause: null);

            try
            {
                await use.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                capture.AddCleanup(
                    AnalysisGrantExecutionCleanupStage.SpaceUse,
                    exception);
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        PhysicalBindingMismatch);
            }
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    PhysicalBindingMismatch);
        }

        private static bool Matches(
            IAnalysisGrantPersistenceSpaceUse use,
            SpaceId expectedSpaceId,
            SpaceId admittedSpaceId,
            RootIdentity admittedDataRoot,
            RootIdentity admittedDatabase) =>
            expectedSpaceId == admittedSpaceId
            && use.Context.SpaceId == admittedSpaceId
            && use.Context.DataRoot.Identity == admittedDataRoot
            && use.DatabaseIdentity == admittedDatabase;
    }

    private sealed class CreateOnlyGate(
        SpaceId spaceId,
        RootIdentity dataRootIdentity,
        RootIdentity databaseIdentity,
        AnalysisGrantCreateRequest expectedRequest,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset latestPermittedExpiryUtc)
        : IAnalysisGrantPersistenceWriteGate
    {
        private int _consumed;

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceCreateAuthorization>>
            AuthorizeCreateAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            AnalysisGrantCreateRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref _consumed, 1) != 0)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceCreateAuthorization>
                        .Unauthorized(WriteAuthorityConsumed));
            }
            if (!MatchesUse(
                    spaceUse,
                    expectedSpaceId,
                    spaceId,
                    dataRootIdentity,
                    databaseIdentity)
                || !MatchesRequest(
                    request,
                    expectedRequest,
                    issuedAtUtc,
                    latestPermittedExpiryUtc))
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceCreateAuthorization>
                        .Unauthorized(PhysicalBindingMismatch));
            }
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceCreateAuthorization>
                    .Verified(
                        new CreateOnlyAuthorization(expectedRequest)));
        }

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceRevokeAuthorization>>
            AuthorizeRevokeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            AnalysisGrantRevokeRequest request,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceRevokeAuthorization>
                    .Unauthorized(RevokeUnsupported));

        private static bool MatchesUse(
            IAnalysisGrantPersistenceSpaceUse use,
            SpaceId expectedSpaceId,
            SpaceId admittedSpaceId,
            RootIdentity admittedDataRoot,
            RootIdentity admittedDatabase) =>
            expectedSpaceId == admittedSpaceId
            && use.Context.SpaceId == admittedSpaceId
            && use.Context.DataRoot.Identity == admittedDataRoot
            && use.DatabaseIdentity == admittedDatabase
            && use.ManagedLease.Context.SpaceId == admittedSpaceId
            && use.ManagedLease.Reference.SpaceId == admittedSpaceId
            && use.ManagedLease.Reference.RootIdentity
                == admittedDataRoot;

        private static bool MatchesRequest(
            AnalysisGrantCreateRequest request,
            AnalysisGrantCreateRequest expected,
            DateTimeOffset issuedAtUtc,
            DateTimeOffset latestPermittedExpiryUtc)
        {
            if (request.ExpectedSourceGeneration
                    != expected.ExpectedSourceGeneration
                || request.CreatedAtUtc.UtcTicks
                    != expected.CreatedAtUtc.UtcTicks
                || request.Grant.IssuedAtUtc.UtcTicks
                    != issuedAtUtc.UtcTicks
                || request.Grant.ExpiresAtUtc
                    > latestPermittedExpiryUtc)
            {
                return false;
            }
            try
            {
                return string.Equals(
                    AnalysisGrantReplayRules
                        .ComputeCanonicalGrantFingerprint(request.Grant),
                    AnalysisGrantReplayRules
                        .ComputeCanonicalGrantFingerprint(
                            expected.Grant),
                    StringComparison.Ordinal);
            }
            catch (Exception exception)
                when (exception is ArgumentException
                    or AnalysisContractException)
            {
                return false;
            }
        }
    }

    private sealed class CreateOnlyAuthorization(
        AnalysisGrantCreateRequest request)
        : IAnalysisGrantPersistenceCreateAuthorization
    {
        public AnalysisGrantCreateRequest BoundRequest { get; } = request;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
