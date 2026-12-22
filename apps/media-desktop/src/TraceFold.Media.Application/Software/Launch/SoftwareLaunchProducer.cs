using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Source-only orchestration. Construction/discovery has no OS effect. The
/// native factory is called only after startup admission, current planning,
/// A's private Host use and a Created durable Starting acknowledgement.
/// </summary>
public sealed class SoftwareLaunchProducer(
    ISoftwareLaunchCatalogReader catalog,
    ISoftwareLaunchStartupAdmissionGate admission,
    ISoftwareLaunchHostUseFactory hostUses,
    ISoftwareLaunchLedgerStore ledger,
    ISoftwareLaunchNativeProcessFactory nativeProcesses,
    TimeProvider? timeProvider = null) : ISoftwareLaunchProducer
{
    private readonly ISoftwareLaunchCatalogReader _catalog = catalog
        ?? throw new ArgumentNullException(nameof(catalog));
    private readonly ISoftwareLaunchStartupAdmissionGate _admission = admission
        ?? throw new ArgumentNullException(nameof(admission));
    private readonly ISoftwareLaunchHostUseFactory _hostUses = hostUses
        ?? throw new ArgumentNullException(nameof(hostUses));
    private readonly ISoftwareLaunchLedgerStore _ledger = ledger
        ?? throw new ArgumentNullException(nameof(ledger));
    private readonly ISoftwareLaunchNativeProcessFactory _nativeProcesses =
        nativeProcesses ?? throw new ArgumentNullException(
            nameof(nativeProcesses));
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<SoftwareLaunchProducerResult> StartAsync(
        IRootClaimLease actualManagedLease,
        SoftwareLaunchProducerRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actualManagedLease);
        Validate(request);
        ISoftwareLaunchStartupAdmissionLease? startupLease = null;
        ISoftwareLaunchHostUse? hostUse = null;
        var resources = new SoftwareLaunchOwnedResourceChain();
        ISoftwareLaunchSuspendedProcess? processOwner = null;
        SoftwareLaunchLedgerIntent? intent = null;
        SoftwareLaunchLedgerRecord? durableRecord = null;
        bool nativeAttempted = false;
        bool resumeAttempted = false;
        try
        {
            startupLease = _admission.BeginStartup(
                request.ToAdmissionRequest(), cancellationToken);
            hostUse = await _hostUses.AcquireAsync(actualManagedLease,
                resources, cancellationToken);
            hostUse.EnsureActive(cancellationToken);
            SoftwareLaunchCatalogSnapshot? snapshot =
                await _catalog.ReadAsync(request.PackageId,
                    request.MediaAssetId, cancellationToken);
            SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(snapshot,
                request.ToPlanRequest());
            intent = SoftwareLaunchLedgerIntent.FromPlan(request.LaunchId, plan);
            resources.AttachIntent(intent);
            SoftwareLaunchHostStartPaths paths =
                await hostUse.ResolveStartPathsAsync(plan, cancellationToken);
            hostUse.EnsureActive(cancellationToken);

            SoftwareLaunchLedgerWriteResult starting =
                await RecordStartingWithRecoveryAsync(
                    _ledger, new SoftwareLaunchLedgerStart(intent, Now()),
                    resources, cancellationToken);
            SoftwareLaunchLedgerStateMachine.ValidateRecord(starting.Record);
            if (starting.Record.Intent != intent)
                throw new SoftwareLaunchLedgerException(
                    SoftwareLaunchLedgerErrorCode.StoreContract);
            if (starting.Disposition == SoftwareLaunchLedgerWriteDisposition.Created)
            {
                ValidateLedgerReceipt(starting.Record,
                    SoftwareLaunchLedgerState.Starting, intent);
                durableRecord = starting.Record;
            }
            else if (starting.Disposition
                == SoftwareLaunchLedgerWriteDisposition.Idempotent)
            {
                durableRecord = starting.Record;
                resources.MarkNoProcessCreated();
                return await FinishWithoutProcessAsync(
                    SoftwareLaunchProducerStatus.Existing,
                    request.LaunchId, starting.Record, hostUse, resources);
            }
            else
            {
                throw new SoftwareLaunchLedgerException(
                    SoftwareLaunchLedgerErrorCode.StoreContract);
            }

            hostUse.EnsureActive(cancellationToken);
            nativeAttempted = true;
            SoftwareLaunchNativeCreateResult created =
                await _nativeProcesses.CreateSuspendedAsync(
                    new SoftwareLaunchNativeStartRequest(intent, hostUse,
                        paths.ApplicationPath, plan.Arguments,
                        paths.WorkingDirectory),
                    cancellationToken);
            processOwner = created.Process;
            if (created.Process is not null)
                resources.AttachProcess(created.Process);
            if (created.RetainedResource is not null)
                resources.AttachRetainedResource(created.RetainedResource);
            if (!Enum.IsDefined(created.Knowledge))
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(starting.Record,
                        "software.launch.create_knowledge_invalid",
                        cancellationToken, resources,
                        created.Process?.Metadata);
                if (created.Process is not null)
                {
                    var invalidKnowledgeRun = new SoftwareLaunchRun(intent,
                        hostUse, resources, unknown, _ledger, _time);
                    hostUse = null;
                    processOwner = null;
                    return new(SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, unknown, invalidKnowledgeRun,
                        "software.launch.create_knowledge_invalid");
                }
                if (created.ProcessLifetimeResolved)
                    resources.MarkNoProcessCreated();
                if (!resources.SoftwareLaunchLifetimeResolved)
                    return RetainUnresolvedWithoutProcess(
                        SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, unknown, hostUse, resources,
                        "software.launch.create_knowledge_invalid");
                return await FinishWithoutProcessAsync(
                    SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, hostUse, resources,
                    "software.launch.create_knowledge_invalid");
            }
            if (created.Knowledge
                == SoftwareLaunchNativeCreationKnowledge.NotCreated)
            {
                if (created.Process is not null || created.Metadata is not null)
                {
                    SoftwareLaunchLedgerRecord invalid =
                        await TryAppendUnknownAsync(starting.Record,
                            "software.launch.create_result_invalid",
                            cancellationToken, resources,
                            created.Process?.Metadata);
                    if (created.Process is not null
                        && !created.ProcessLifetimeResolved)
                    {
                        var invalidCreateRun = new SoftwareLaunchRun(intent,
                            hostUse, resources, invalid, _ledger, _time);
                        hostUse = null;
                        processOwner = null;
                        return new(SoftwareLaunchProducerStatus.Unknown,
                            request.LaunchId, invalid, invalidCreateRun,
                            "software.launch.create_result_invalid");
                    }
                    if (created.ProcessLifetimeResolved)
                        resources.MarkNoProcessCreated();
                    if (!resources.SoftwareLaunchLifetimeResolved)
                        return RetainUnresolvedWithoutProcess(
                            SoftwareLaunchProducerStatus.Unknown,
                            request.LaunchId, invalid, hostUse, resources,
                            "software.launch.create_result_invalid");
                    return await FinishWithoutProcessAsync(
                        SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, invalid, hostUse, resources,
                        "software.launch.create_result_invalid");
                }
                resources.MarkNoProcessCreated();
                SoftwareLaunchLedgerRecord notStarted =
                    await AppendNotStartedAsync(starting.Record, resources,
                        cancellationToken);
                return await FinishWithoutProcessAsync(
                    SoftwareLaunchProducerStatus.NotStarted,
                    request.LaunchId, notStarted, hostUse, resources,
                    created.ErrorCode
                        ?? "software.launch.native_create_failed");
            }
            if (created.Knowledge
                == SoftwareLaunchNativeCreationKnowledge.Unsupported)
            {
                if (created.Process is not null
                    || created.Metadata is not null)
                {
                    SoftwareLaunchLedgerRecord invalid =
                        await TryAppendUnknownAsync(starting.Record,
                            "software.launch.native_unsupported_result_invalid",
                            cancellationToken, resources,
                            created.Process?.Metadata);
                    if (created.Process is not null)
                    {
                        var invalidRun = new SoftwareLaunchRun(intent,
                            hostUse, resources, invalid, _ledger, _time);
                        hostUse = null;
                        processOwner = null;
                        return new(SoftwareLaunchProducerStatus.Unknown,
                            request.LaunchId, invalid, invalidRun,
                            "software.launch.native_unsupported_result_invalid");
                    }
                    if (created.ProcessLifetimeResolved)
                        resources.MarkNoProcessCreated();
                    if (!resources.SoftwareLaunchLifetimeResolved)
                        return RetainUnresolvedWithoutProcess(
                            SoftwareLaunchProducerStatus.Unknown,
                            request.LaunchId, invalid, hostUse, resources,
                            "software.launch.native_unsupported_result_invalid");
                    return await FinishWithoutProcessAsync(
                        SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, invalid, hostUse, resources,
                        "software.launch.native_unsupported_result_invalid");
                }
                resources.MarkNoProcessCreated();
                SoftwareLaunchLedgerRecord notStarted =
                    await AppendNotStartedAsync(starting.Record,
                        resources, cancellationToken);
                return await FinishWithoutProcessAsync(
                    SoftwareLaunchProducerStatus.Unsupported,
                    request.LaunchId, notStarted, hostUse, resources,
                    created.ErrorCode ?? "software.launch.native_unsupported");
            }
            if (created.Knowledge == SoftwareLaunchNativeCreationKnowledge.Unknown)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(starting.Record,
                        "software.launch.create_unknown", cancellationToken,
                        resources, created.Process?.Metadata);
                if (created.Process is null)
                {
                    if (created.ProcessLifetimeResolved)
                        resources.MarkNoProcessCreated();
                    if (!resources.SoftwareLaunchLifetimeResolved)
                        return RetainUnresolvedWithoutProcess(
                            SoftwareLaunchProducerStatus.Unknown,
                            request.LaunchId, unknown, hostUse, resources,
                            "software.launch.create_unknown");
                    return await FinishWithoutProcessAsync(
                        SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, unknown, hostUse, resources,
                        "software.launch.create_unknown");
                }
                var earlyRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, unknown, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, earlyRun);
            }
            if (created.Process is null || created.Metadata is null
                || created.ProcessLifetimeResolved
                || created.Process.Metadata != created.Metadata
                || created.Metadata.ProcessId is not > 0
                || created.Metadata.ProcessCreationTimeUtcFileTime is not > 0
                || string.IsNullOrWhiteSpace(created.Metadata.JobReference))
            {
                if (created.Process is not null
                    && !created.ProcessLifetimeResolved)
                    await TryTerminateNeverResumedAsync(resources,
                        cancellationToken);
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(starting.Record,
                        "software.launch.created_identity_unknown",
                        cancellationToken, resources,
                        created.Process?.Metadata);
                if (created.Process is null)
                {
                    if (created.ProcessLifetimeResolved)
                        resources.MarkNoProcessCreated();
                    if (!resources.SoftwareLaunchLifetimeResolved)
                        return RetainUnresolvedWithoutProcess(
                            SoftwareLaunchProducerStatus.Unknown,
                            request.LaunchId, unknown, hostUse, resources,
                            "software.launch.created_identity_unknown");
                    return await FinishWithoutProcessAsync(
                        SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, unknown, hostUse, resources,
                        "software.launch.created_identity_unknown");
                }
                var invalidRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, unknown, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, invalidRun);
            }

            var suspendedTransition = new SoftwareLaunchCreatedSuspendedTransition(
                Guid.NewGuid(), intent.LaunchId, starting.Record.Revision,
                Now(), created.Metadata);
            SoftwareLaunchLedgerWriteResult suspended;
            try
            {
                suspended = await AppendTransitionWithRecoveryAsync(
                    _ledger, suspendedTransition, intent, resources,
                    cancellationToken, created.Metadata);
            }
            catch (Exception error)
            {
                resources.RetainPrimary(error);
                if (error is SoftwareLaunchLedgerCommitUnknownException)
                    throw;
                await TryTerminateNeverResumedAsync(resources,
                    CancellationToken.None);
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(starting.Record,
                        "software.launch.created_suspended_ack_unknown",
                        CancellationToken.None, resources, created.Metadata);
                var suspendedRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, unknown, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, suspendedRun,
                    "software.launch.created_suspended_ack_unknown",
                    PrimaryFailure: error);
            }
            if (suspended.Record.State
                != SoftwareLaunchLedgerState.CreatedSuspended)
            {
                await TryTerminateNeverResumedAsync(resources,
                    cancellationToken);
                var conflictRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, suspended.Record, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, suspended.Record, conflictRun,
                    "software.launch.created_state_conflict");
            }
            durableRecord = suspended.Record;

            SoftwareLaunchResumeResult resume;
            try
            {
                resumeAttempted = true;
                resume = created.Process.Resume();
            }
            catch (Exception error)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(suspended.Record,
                        "software.launch.resume_unknown", cancellationToken,
                        resources);
                var resumeUnknownRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, unknown, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, resumeUnknownRun,
                    "software.launch.resume_unknown",
                    PrimaryFailure: error);
            }
            if (resume.PreviousSuspendCount != 1)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(suspended.Record,
                        "software.launch.resume_suspend_state_unknown",
                        cancellationToken, resources);
                var unexpectedRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, unknown, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, unexpectedRun,
                    "software.launch.resume_suspend_state_unknown");
            }

            var runningTransition = new SoftwareLaunchRunningTransition(
                Guid.NewGuid(), intent.LaunchId, suspended.Record.Revision,
                Now(), created.Metadata);
            SoftwareLaunchLedgerWriteResult running;
            try
            {
                running = await AppendTransitionWithRecoveryAsync(
                    _ledger, runningTransition, intent, resources,
                    cancellationToken, created.Metadata,
                    recoverInvalidResponse: true);
            }
            catch (Exception error)
            {
                resources.RetainPrimary(error);
                if (error is SoftwareLaunchLedgerCommitUnknownException)
                    throw;
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(suspended.Record,
                        "software.launch.running_ack_unknown",
                        CancellationToken.None, resources);
                var runningAckUnknown = new SoftwareLaunchRun(intent, hostUse,
                    resources, unknown, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, unknown, runningAckUnknown,
                    "software.launch.running_ack_unknown",
                    PrimaryFailure: error);
            }
            if (running.Record.State != SoftwareLaunchLedgerState.Running)
            {
                var conflictRun = new SoftwareLaunchRun(intent, hostUse,
                    resources, running.Record, _ledger, _time);
                hostUse = null;
                processOwner = null;
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, running.Record, conflictRun,
                    "software.launch.running_state_conflict");
            }
            var run = new SoftwareLaunchRun(intent, hostUse, resources,
                running.Record, _ledger, _time);
            hostUse = null;
            processOwner = null;
            return new(SoftwareLaunchProducerStatus.Started,
                request.LaunchId, running.Record, run);
        }
        catch (SoftwareLaunchLedgerCommitUnknownException error)
        {
            resources.RetainPrimary(error);
            Exception primaryFailure = error.PrimaryFailure;
            if (processOwner is not null && hostUse is not null
                && intent is not null && durableRecord is not null)
            {
                if (!resumeAttempted)
                    await TryTerminateNeverResumedAsync(resources,
                        CancellationToken.None);
                return PreserveCreatedUnknown(hostUse, resources, intent,
                    durableRecord, error.Message, primaryFailure);
            }
            if (nativeAttempted
                && !resources.SoftwareLaunchLifetimeResolved)
            {
                return RetainUnresolvedWithoutProcess(
                    SoftwareLaunchProducerStatus.Unknown, request.LaunchId,
                    durableRecord, hostUse, resources, error.Message,
                    primaryFailure);
            }
            resources.MarkNoProcessCreated();
            Exception? cleanup = await TryDisposeResourcesAndHostAsync(
                resources, hostUse);
            if (cleanup is not null)
                return RetainedCleanupFailure(
                    SoftwareLaunchProducerStatus.Unknown, request.LaunchId,
                    durableRecord, hostUse, resources, error.Message,
                    primaryFailure,
                    cleanup);
            return new(SoftwareLaunchProducerStatus.Unknown,
                request.LaunchId, durableRecord, null, error.Message,
                PrimaryFailure: primaryFailure);
        }
        catch (SoftwareLaunchException error)
        {
            resources.RetainPrimary(error);
            if (processOwner is not null && hostUse is not null
                && intent is not null && durableRecord is not null)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(durableRecord,
                        "software.launch.plan_or_host_unknown",
                        CancellationToken.None, resources,
                        processOwner.Metadata);
                return PreserveCreatedUnknown(hostUse, resources, intent,
                    unknown, "software.launch.plan_or_host_unknown", error);
            }
            return await FinishNoProcessFailureAsync(
                SoftwareLaunchProducerStatus.Blocked, request.LaunchId,
                durableRecord, hostUse, resources, error.Code.ToString(),
                error, nativeAttempted);
        }
        catch (SoftwareLaunchLedgerException error)
        {
            resources.RetainPrimary(error);
            if (processOwner is not null && hostUse is not null
                && intent is not null && durableRecord is not null)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(durableRecord,
                        error.Code.ToString(), CancellationToken.None, resources,
                        processOwner.Metadata);
                return PreserveCreatedUnknown(hostUse, resources, intent,
                    unknown, error.Code.ToString(), error);
            }
            var status = error.Code == SoftwareLaunchLedgerErrorCode.IntentConflict
                    || error.Code == SoftwareLaunchLedgerErrorCode
                        .TransitionConflict
                    ? SoftwareLaunchProducerStatus.Blocked
                    : SoftwareLaunchProducerStatus.Unknown;
            return await FinishNoProcessFailureAsync(status,
                request.LaunchId, durableRecord, hostUse, resources,
                error.Code.ToString(), error, nativeAttempted);
        }
        catch (OperationCanceledException cancellation)
            when (cancellationToken.IsCancellationRequested)
        {
            resources.RetainPrimary(cancellation);
            if (processOwner is not null && hostUse is not null
                && intent is not null && durableRecord is not null)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(durableRecord,
                        "software.launch.cancelled_after_create",
                        CancellationToken.None, resources,
                        processOwner.Metadata);
                return PreserveCreatedUnknown(hostUse, resources, intent,
                    unknown, "software.launch.cancelled_after_create",
                    cancellation);
            }
            if (nativeAttempted && !resources.SoftwareLaunchLifetimeResolved)
            {
                SoftwareLaunchLedgerRecord? unknown = durableRecord is null
                    ? null
                    : await TryAppendUnknownAsync(durableRecord,
                        "software.launch.cancelled_after_create",
                        CancellationToken.None, resources);
                return RetainUnresolvedWithoutProcess(
                    SoftwareLaunchProducerStatus.Unknown, request.LaunchId,
                    unknown, hostUse, resources,
                    "software.launch.cancelled_after_create", cancellation);
            }
            resources.MarkNoProcessCreated();
            Exception? cleanup = await TryDisposeResourcesAndHostAsync(
                resources, hostUse);
            if (cleanup is not null)
                return RetainedCleanupFailure(
                    SoftwareLaunchProducerStatus.Unknown, request.LaunchId,
                    durableRecord, hostUse, resources,
                    "software.launch.host_cleanup_unknown", cancellation,
                    cleanup);
            throw;
        }
        catch (SoftwareLaunchAdmissionException error)
        {
            resources.RetainPrimary(error);
            if (processOwner is not null && hostUse is not null
                && intent is not null && durableRecord is not null)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(durableRecord,
                        error.Code.ToString(), CancellationToken.None, resources,
                        processOwner.Metadata);
                return PreserveCreatedUnknown(hostUse, resources, intent,
                    unknown, error.Code.ToString(), error);
            }
            return await FinishNoProcessFailureAsync(
                SoftwareLaunchProducerStatus.Blocked, request.LaunchId,
                durableRecord, hostUse, resources, error.Code.ToString(),
                error, nativeAttempted);
        }
        catch (Exception error)
        {
            resources.RetainPrimary(error);
            if (processOwner is not null && hostUse is not null
                && intent is not null && durableRecord is not null)
            {
                SoftwareLaunchLedgerRecord unknown =
                    await TryAppendUnknownAsync(durableRecord,
                        "software.launch.producer_unknown",
                        CancellationToken.None, resources,
                        processOwner.Metadata);
                return PreserveCreatedUnknown(hostUse, resources, intent,
                    unknown, "software.launch.producer_unknown", error);
            }
            return await FinishNoProcessFailureAsync(
                SoftwareLaunchProducerStatus.Unknown, request.LaunchId,
                durableRecord, hostUse, resources,
                "software.launch.producer_unknown", error, nativeAttempted);
        }
        finally
        {
            if (startupLease is not null)
                await startupLease.DisposeAsync();
        }
    }

    private static async Task TryTerminateNeverResumedAsync(
        SoftwareLaunchOwnedResourceChain resources,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await resources.TerminateNeverResumedAndWaitAsync(
                cancellationToken);
        }
        catch (Exception error)
        {
            resources.RetainPrimary(error);
        }
    }

    private static async Task<SoftwareLaunchLedgerWriteResult>
        RecordStartingWithRecoveryAsync(
            ISoftwareLaunchLedgerStore ledger,
            SoftwareLaunchLedgerStart start,
            SoftwareLaunchOwnedResourceChain resources,
            CancellationToken cancellationToken)
    {
        try
        {
            return await ledger.RecordStartingAsync(start, cancellationToken);
        }
        catch (Exception primary)
        {
            resources.RetainPrimary(primary);
            SoftwareLaunchLedgerRecord? recovered = null;
            try
            {
                recovered = await ledger.FindAsync(start.Intent.LaunchId,
                    CancellationToken.None);
            }
            catch (Exception readFailure)
            {
                resources.RetainPrimary(readFailure);
            }
            if (recovered is not null)
            {
                try
                {
                    SoftwareLaunchLedgerStateMachine.ValidateRecord(recovered);
                    if (recovered.Intent != start.Intent)
                        throw new SoftwareLaunchLedgerCommitUnknownException(
                            null, primary, primary);
                    // Readback cannot prove this call won creation. Only a
                    // direct Created response may authorize a native attempt.
                    return new(recovered,
                        SoftwareLaunchLedgerWriteDisposition.Idempotent);
                }
                catch (SoftwareLaunchLedgerCommitUnknownException)
                {
                    throw;
                }
                catch (Exception validationFailure)
                {
                    resources.RetainPrimary(validationFailure);
                }
            }
            try
            {
                SoftwareLaunchLedgerWriteResult retried =
                    await ledger.RecordStartingAsync(start,
                        CancellationToken.None);
                return retried;
            }
            catch (Exception retryFailure)
            {
                resources.RetainPrimary(retryFailure);
                throw new SoftwareLaunchLedgerCommitUnknownException(
                    null, primary, retryFailure);
            }
        }
    }

    private static async Task<SoftwareLaunchLedgerWriteResult>
        AppendTransitionWithRecoveryAsync(
            ISoftwareLaunchLedgerStore ledger,
            SoftwareLaunchLedgerTransition transition,
            SoftwareLaunchLedgerIntent expectedIntent,
            SoftwareLaunchOwnedResourceChain? resources,
            CancellationToken cancellationToken,
            SoftwareLaunchProcessMetadata? expectedProcessMetadata = null,
            bool recoverInvalidResponse = false,
            bool retryWhenNotCommitted = false)
    {
        SoftwareLaunchLedgerWriteResult result;
        try
        {
            result = await ledger.AppendTransitionAsync(transition,
                cancellationToken);
        }
        catch (Exception primary)
        {
            resources?.RetainPrimary(primary);
            result = await RecoverTransitionAfterFailureAsync(ledger,
                transition, expectedIntent, resources, primary,
                expectedProcessMetadata, retryWhenNotCommitted);
        }
        if (recoverInvalidResponse)
        {
            try
            {
                SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
                    result.Record, transition, expectedIntent,
                    expectedProcessMetadata);
            }
            catch (Exception responseFailure)
            {
                resources?.RetainPrimary(responseFailure);
                result = await RecoverTransitionAfterFailureAsync(ledger,
                    transition, expectedIntent, resources, responseFailure,
                    expectedProcessMetadata, retryWhenNotCommitted: true);
            }
        }
        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            result.Record, transition, expectedIntent,
            expectedProcessMetadata);
        return result;
    }

    private static async Task<SoftwareLaunchLedgerWriteResult>
        RecoverTransitionAfterFailureAsync(
            ISoftwareLaunchLedgerStore ledger,
            SoftwareLaunchLedgerTransition transition,
            SoftwareLaunchLedgerIntent expectedIntent,
            SoftwareLaunchOwnedResourceChain? resources,
            Exception primary,
            SoftwareLaunchProcessMetadata? expectedProcessMetadata,
            bool retryWhenNotCommitted)
    {
        bool retryExactTransition = retryWhenNotCommitted;
        try
        {
            SoftwareLaunchLedgerRecord? recovered =
                await ledger.FindAsync(transition.LaunchId,
                    CancellationToken.None);
            if (recovered is not null)
            {
                try
                {
                    SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
                        recovered, transition, expectedIntent,
                        expectedProcessMetadata);
                    return new(recovered,
                        SoftwareLaunchLedgerWriteDisposition.Idempotent);
                }
                catch (SoftwareLaunchLedgerException)
                {
                    if (recovered.Intent == expectedIntent
                        && recovered.Revision == transition.ExpectedRevision)
                    {
                        if (!retryWhenNotCommitted)
                            {
                                System.Runtime.ExceptionServices
                                    .ExceptionDispatchInfo.Capture(primary).Throw();
                            }
                    }
                    else
                    {
                        throw new SoftwareLaunchLedgerCommitUnknownException(
                            transition, primary, primary);
                    }
                }
            }
            else if (!retryWhenNotCommitted)
            {
                throw new SoftwareLaunchLedgerCommitUnknownException(
                    transition, primary, primary);
            }
        }
        catch (Exception readFailure)
        {
            if (ReferenceEquals(readFailure, primary)
                || readFailure is SoftwareLaunchLedgerCommitUnknownException)
                throw;
            resources?.RetainPrimary(readFailure);
            retryExactTransition = true;
        }
        if (!retryExactTransition)
            throw new SoftwareLaunchLedgerCommitUnknownException(
                transition, primary, primary);
        try
        {
            return await ledger.AppendTransitionAsync(transition,
                CancellationToken.None);
        }
        catch (Exception retryFailure)
        {
            resources?.RetainPrimary(retryFailure);
            throw new SoftwareLaunchLedgerCommitUnknownException(
                transition, primary, retryFailure);
        }
    }

    private async Task<SoftwareLaunchLedgerRecord> AppendNotStartedAsync(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchOwnedResourceChain resources,
        CancellationToken cancellationToken)
    {
        var evidence = new SoftwareLaunchNoProcessCreatedEvidence(
            Guid.NewGuid(), current.Intent.LaunchId,
            current.Intent.ConfigFingerprint,
            SoftwareLaunchNotStartedReason
                .NativeCreateFailedBeforeProcessCreation);
        var transition = new SoftwareLaunchNotStartedTransition(Guid.NewGuid(),
            current.Intent.LaunchId, current.Revision, Now(), evidence);
        SoftwareLaunchLedgerWriteResult result =
            await AppendTransitionWithRecoveryAsync(_ledger, transition,
                current.Intent, resources,
                cancellationToken, recoverInvalidResponse: true,
                retryWhenNotCommitted: true);
        SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
            result.Record, transition, current.Intent);
        return result.Record;
    }

    private async Task<SoftwareLaunchLedgerRecord> TryAppendUnknownAsync(
        SoftwareLaunchLedgerRecord current,
        string reasonCode,
        CancellationToken cancellationToken,
        SoftwareLaunchOwnedResourceChain resources,
        SoftwareLaunchProcessMetadata? processMetadata = null)
    {
        if (current.State is SoftwareLaunchLedgerState.Unknown
            or SoftwareLaunchLedgerState.Exited
            or SoftwareLaunchLedgerState.NotStarted)
            return current;
        try
        {
            SoftwareLaunchLedgerRecord? durable =
                await _ledger.FindAsync(current.Intent.LaunchId,
                    CancellationToken.None);
            if (durable is null || durable.Intent != current.Intent)
                return current;
            SoftwareLaunchLedgerStateMachine.ValidateRecord(durable);
            current = durable;
            if (current.State is SoftwareLaunchLedgerState.Unknown
                or SoftwareLaunchLedgerState.Exited
                or SoftwareLaunchLedgerState.NotStarted)
                return current;
        }
        catch (Exception error)
        {
            resources.RetainPrimary(error);
            return current;
        }
        try
        {
            SoftwareLaunchProcessMetadata? metadata =
                processMetadata ?? current.ProcessMetadata;
            var transition = new SoftwareLaunchUnknownTransition(
                Guid.NewGuid(), current.Intent.LaunchId, current.Revision,
                Now(), reasonCode, metadata);
            SoftwareLaunchLedgerWriteResult result =
                await AppendTransitionWithRecoveryAsync(_ledger, transition,
                    current.Intent, resources, cancellationToken, metadata,
                    recoverInvalidResponse: true,
                    retryWhenNotCommitted: true);
            SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
                result.Record, transition, current.Intent, metadata);
            return result.Record;
        }
        catch (Exception error)
        {
            resources.RetainPrimary(error);
            return current;
        }
    }

    private SoftwareLaunchProducerResult PreserveCreatedUnknown(
        ISoftwareLaunchHostUse hostUse,
        SoftwareLaunchOwnedResourceChain resources,
        SoftwareLaunchLedgerIntent intent,
        SoftwareLaunchLedgerRecord record,
        string errorCode,
        Exception? primaryFailure = null)
    {
        resources.RetainPrimary(primaryFailure);
        var run = new SoftwareLaunchRun(intent, hostUse, resources, record,
            _ledger, _time);
        return new(SoftwareLaunchProducerStatus.Unknown,
            record.Intent.LaunchId, record, run, errorCode,
            PrimaryFailure: primaryFailure);
    }

    private async Task<SoftwareLaunchProducerResult>
        FinishNoProcessFailureAsync(
            SoftwareLaunchProducerStatus status,
            Guid launchId,
            SoftwareLaunchLedgerRecord? record,
            ISoftwareLaunchHostUse? hostUse,
            SoftwareLaunchOwnedResourceChain resources,
            string errorCode,
            Exception primaryFailure,
            bool nativeAttempted)
    {
        resources.RetainPrimary(primaryFailure);
        hostUse ??= RetainedHost(primaryFailure);
        if (nativeAttempted && !resources.SoftwareLaunchLifetimeResolved)
        {
            if (record is not null)
                record = await TryAppendUnknownAsync(record, errorCode,
                    CancellationToken.None, resources);
            return RetainUnresolvedWithoutProcess(status, launchId, record,
                hostUse, resources, errorCode, primaryFailure);
        }

        resources.MarkNoProcessCreated();
        if (record is not null)
            record = await TryAppendUnknownAsync(record, errorCode,
                CancellationToken.None, resources);
        return await FinishWithoutProcessAsync(status, launchId, record,
            hostUse, resources, errorCode, primaryFailure);
    }

    private static SoftwareLaunchProducerResult
        RetainUnresolvedWithoutProcess(
            SoftwareLaunchProducerStatus status,
            Guid launchId,
            SoftwareLaunchLedgerRecord? record,
            ISoftwareLaunchHostUse? hostUse,
            SoftwareLaunchOwnedResourceChain resources,
            string? errorCode,
            Exception? primaryFailure = null)
    {
        return new(status, launchId, record, null, errorCode,
            RetainedResource: RetainedOwner(hostUse, resources),
            PrimaryFailure: primaryFailure);
    }

    private async Task<SoftwareLaunchProducerResult>
        FinishWithoutProcessAsync(
            SoftwareLaunchProducerStatus status,
            Guid launchId,
            SoftwareLaunchLedgerRecord? record,
            ISoftwareLaunchHostUse? hostUse,
            SoftwareLaunchOwnedResourceChain resources,
            string? errorCode = null,
            Exception? primaryFailure = null)
    {
        resources.RetainPrimary(primaryFailure);
        Exception? cleanup =
            await TryDisposeResourcesAndHostAsync(resources, hostUse);
        if (cleanup is null)
            return new(status, launchId, record, null, errorCode,
                PrimaryFailure: primaryFailure);
        return RetainedCleanupFailure(SoftwareLaunchProducerStatus.Unknown,
            launchId, record, hostUse, resources,
            errorCode ?? "software.launch.host_cleanup_unknown",
            primaryFailure, cleanup);
    }

    private static SoftwareLaunchProducerResult RetainedCleanupFailure(
        SoftwareLaunchProducerStatus status,
        Guid launchId,
        SoftwareLaunchLedgerRecord? record,
        ISoftwareLaunchHostUse? hostUse,
        SoftwareLaunchOwnedResourceChain resources,
        string errorCode,
        Exception? primaryFailure,
        Exception cleanupFailure)
    {
        resources.RetainPrimary(cleanupFailure);
        return new(SoftwareLaunchProducerStatus.Unknown, launchId, record,
            null, errorCode, RetainedOwner(hostUse, resources),
            primaryFailure ?? cleanupFailure);
    }

    private static async Task<Exception?>
        TryDisposeResourcesAndHostAsync(
            SoftwareLaunchOwnedResourceChain resources,
            ISoftwareLaunchHostUse? hostUse)
    {
        try
        {
            await resources.DisposeAsync();
            if (!resources.SoftwareLaunchResourcesClosed)
                return new InvalidOperationException(
                    "software.launch.resources.unconfirmed");
        }
        catch (Exception error)
        {
            return error;
        }
        if (hostUse is null)
            return null;
        try
        {
            await hostUse.DisposeAsync();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private static IAsyncDisposable RetainedOwner(
        ISoftwareLaunchHostUse? hostUse,
        SoftwareLaunchOwnedResourceChain resources) =>
        hostUse is null
            ? resources
            : new SoftwareLaunchRetainedOwner(hostUse, resources);

    private static ISoftwareLaunchHostUse? RetainedHost(Exception? primary)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        while (primary is not null && seen.Add(primary))
        {
            if (primary is SoftwareLaunchProducerException
                {
                    RetainedResource: ISoftwareLaunchHostUse hostUse
                })
                return hostUse;
            primary = primary.InnerException;
        }
        return null;
    }

    private static void ValidateLedgerReceipt(
        SoftwareLaunchLedgerRecord record,
        SoftwareLaunchLedgerState expectedState,
        SoftwareLaunchLedgerIntent intent,
        SoftwareLaunchProcessMetadata? processMetadata = null,
        SoftwareLaunchNoProcessCreatedEvidence? noProcessEvidence = null)
    {
        SoftwareLaunchLedgerStateMachine.ValidateRecord(record);
        if (record.State != expectedState
            || record.Intent != intent
            || processMetadata is not null
                && record.ProcessMetadata != processMetadata
            || noProcessEvidence is not null
                && (!Equals(record.NoProcessEvidence, noProcessEvidence)
                    || record.ProcessMetadata is not null))
            throw new SoftwareLaunchLedgerException(
                SoftwareLaunchLedgerErrorCode.StoreContract);
    }

    private DateTimeOffset Now() => _time.GetUtcNow();

    private static void Validate(SoftwareLaunchProducerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LaunchId == Guid.Empty
            || request.PackageId == Guid.Empty
            || request.MediaAssetId == Guid.Empty
            || request.PackageId != request.MediaAssetId
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || request.LaunchOrdinal < 0)
            throw new ArgumentException(
                "software.launch.producer_request_invalid");
    }

    private sealed class SoftwareLaunchRun(
        SoftwareLaunchLedgerIntent intent,
        ISoftwareLaunchHostUse hostUse,
        SoftwareLaunchOwnedResourceChain resources,
        SoftwareLaunchLedgerRecord current,
        ISoftwareLaunchLedgerStore? ledger,
        TimeProvider? time)
        : ISoftwareLaunchRun
    {
        private readonly SemaphoreSlim _serial = new(1, 1);
        private readonly ISoftwareLaunchHostUse _hostUse = hostUse;
        private readonly SoftwareLaunchOwnedResourceChain _resources =
            resources;
        // The actual process identity never changes. Durable history may still
        // be Starting/Unknown with null metadata and is tracked separately.
        private readonly (SoftwareLaunchProcessMetadata? Actual,
            bool DurableTrusted) _metadataBinding =
            CaptureMetadataBinding(current, resources);
        private SoftwareLaunchProcessMetadata? _boundProcessMetadata =>
            _metadataBinding.Actual;
        private bool _durableMetadataTrusted =>
            _metadataBinding.DurableTrusted;
        private SoftwareLaunchProcessMetadata? _durableProcessMetadata =
            current.ProcessMetadata;
        private ISoftwareLaunchLedgerStore? _ledger = ledger;
        private readonly TimeProvider _time = time ?? TimeProvider.System;
        private SoftwareLaunchLedgerRecord _current = current;
        private SoftwareLaunchExitedTransition? _exitTransition;
        private SoftwareLaunchLedgerRecord? _exitBefore;
        private bool _resourcesReleased;

        public Guid LaunchId => intent.LaunchId;
        public SoftwareLaunchLedgerRecord Current => Volatile.Read(
            ref _current);
        public SoftwareLaunchProcessMetadata? ProcessMetadataBinding =>
            _boundProcessMetadata;

        public async Task<SoftwareLaunchLedgerRecord> WaitForExitAsync(
            CancellationToken cancellationToken)
        {
            await _serial.WaitAsync(cancellationToken);
            try
            {
                if (!await TryRefreshCurrentAsync(cancellationToken))
                    throw new SoftwareLaunchProducerException(
                        "software.launch.run_current_unknown",
                        SoftwareLaunchProducerStatus.Unknown, Current, this,
                        retainedResource:
                            new SoftwareLaunchRetainedOwner(_hostUse,
                                _resources));
                ValidateActualOwnerBinding();
                if (Current.State is SoftwareLaunchLedgerState.Exited
                    or SoftwareLaunchLedgerState.NotStarted)
                {
                    if (Current.State == SoftwareLaunchLedgerState.Exited)
                    {
                        if (_exitTransition is null || _exitBefore is null)
                            throw new SoftwareLaunchProducerException(
                                "software.launch.exited_receipt_binding_unknown",
                                SoftwareLaunchProducerStatus.Unknown, Current,
                                this);
                        ValidatePendingExitReceipt(Current);
                    }
                    await ReleaseResourcesAsync();
                    _ledger = null;
                    return Current;
                }
                if (_ledger is null)
                    throw new InvalidOperationException(
                        "software.launch.run_ledger_unavailable");
                SoftwareLaunchTreeExitObservation exit =
                    await _resources.WaitForTreeExitAsync(cancellationToken);
                if (exit.Knowledge == SoftwareLaunchTreeExitKnowledge.Unknown)
                {
                    _current = await TryUnknownAsync(
                        "software.launch.tree_exit_unknown",
                        cancellationToken);
                    return Current;
                }
                if (exit.Evidence is null)
                    throw new InvalidOperationException(
                        "software.launch.tree_exit_evidence_missing");
                if (_exitTransition is null
                    || _exitTransition.ExpectedRevision != Current.Revision)
                {
                    _exitBefore = Current;
                    _exitTransition = new SoftwareLaunchExitedTransition(
                        Guid.NewGuid(), intent.LaunchId, Current.Revision,
                        _time.GetUtcNow(), exit.Evidence);
                }
                SoftwareLaunchLedgerWriteResult completed;
                try
                {
                    completed = await AppendTransitionWithRecoveryAsync(
                        _ledger, _exitTransition, intent, _resources,
                        cancellationToken, _durableProcessMetadata,
                        recoverInvalidResponse: true,
                        retryWhenNotCommitted: true);
                }
                catch (Exception error)
                {
                    _resources.RetainPrimary(error);
                    throw new SoftwareLaunchProducerException(
                        "software.launch.exited_ack_unknown",
                        SoftwareLaunchProducerStatus.Unknown, Current, this,
                        error, _resources);
                }
                ValidatePendingExitReceipt(completed.Record);
                _current = completed.Record;
                await ReleaseResourcesAsync();
                _ledger = null;
                return Current;
            }
            finally
            {
                _serial.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Current.State is not (SoftwareLaunchLedgerState.Exited
                or SoftwareLaunchLedgerState.NotStarted))
                throw new SoftwareLaunchProducerException(
                    "software.launch.run_active",
                    SoftwareLaunchProducerStatus.Unknown, Current, this);
            await _serial.WaitAsync();
            try
            {
                await ReleaseResourcesAsync();
                _ledger = null;
            }
            finally
            {
                _serial.Release();
            }
        }

        private async Task<SoftwareLaunchLedgerRecord> TryUnknownAsync(
            string reasonCode,
            CancellationToken cancellationToken)
        {
            if (Current.State is SoftwareLaunchLedgerState.Unknown
                or SoftwareLaunchLedgerState.Exited
                or SoftwareLaunchLedgerState.NotStarted)
                return Current;
            if (_ledger is null) return Current;
            try
            {
                var transition = new SoftwareLaunchUnknownTransition(
                    Guid.NewGuid(), intent.LaunchId, Current.Revision,
                    _time.GetUtcNow(), reasonCode,
                    _boundProcessMetadata);
                SoftwareLaunchLedgerWriteResult result =
                    await AppendTransitionWithRecoveryAsync(_ledger,
                        transition, intent, _resources, cancellationToken,
                        _boundProcessMetadata);
                SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
                    result.Record, transition, intent,
                    _boundProcessMetadata);
                _durableProcessMetadata = result.Record.ProcessMetadata;
                return result.Record;
            }
            catch (Exception error)
            {
                _resources.RetainPrimary(error);
                return Current;
            }
        }

        private async Task<bool> TryRefreshCurrentAsync(
            CancellationToken cancellationToken)
        {
            if (_ledger is null) return true;
            try
            {
                SoftwareLaunchLedgerRecord? current =
                    await _ledger.FindAsync(intent.LaunchId,
                        cancellationToken);
                if (current is null || current.Intent != intent)
                    return false;
                SoftwareLaunchLedgerStateMachine.ValidateRecord(current);
                if (!_durableMetadataTrusted)
                {
                    _resources.RetainPrimary(
                        new SoftwareLaunchLedgerException(
                            SoftwareLaunchLedgerErrorCode.StoreContract));
                    return false;
                }
                if (current == Current)
                    return true;
                bool durableMetadataMatches =
                    current.ProcessMetadata == _durableProcessMetadata
                    || (_durableProcessMetadata is null
                        && current.ProcessMetadata == _boundProcessMetadata
                        && current.State is SoftwareLaunchLedgerState
                            .CreatedSuspended
                            or SoftwareLaunchLedgerState.Running
                            or SoftwareLaunchLedgerState.Unknown);
                if (current.Revision != Current.Revision + 1
                    || current.UpdatedAtUtc < Current.UpdatedAtUtc
                    || !AllowsRefresh(Current.State, current.State)
                    || current.State == SoftwareLaunchLedgerState.Starting
                    || current.State == SoftwareLaunchLedgerState.NotStarted
                    || (current.State == SoftwareLaunchLedgerState.Exited
                        && _exitTransition is null)
                    || (_exitTransition is not null
                        && (current.State != SoftwareLaunchLedgerState.Exited
                            || current.Revision
                                != _exitTransition.ExpectedRevision + 1))
                    || !durableMetadataMatches)
                {
                    _resources.RetainPrimary(
                        new SoftwareLaunchLedgerException(
                            SoftwareLaunchLedgerErrorCode.StoreContract));
                    return false;
                }
                if (_exitTransition is not null
                    && current.Revision
                        == _exitTransition.ExpectedRevision + 1)
                {
                    ValidatePendingExitReceipt(current);
                }
                _current = current;
                _durableProcessMetadata = current.ProcessMetadata;
                return true;
            }
            catch (Exception error)
            {
                _resources.RetainPrimary(error);
                return false;
            }
        }

        private static bool AllowsRefresh(
            SoftwareLaunchLedgerState current,
            SoftwareLaunchLedgerState next) =>
            current switch
            {
                SoftwareLaunchLedgerState.Starting =>
                    next is SoftwareLaunchLedgerState.CreatedSuspended
                        or SoftwareLaunchLedgerState.Unknown
                        or SoftwareLaunchLedgerState.Exited,
                SoftwareLaunchLedgerState.CreatedSuspended =>
                    next is SoftwareLaunchLedgerState.Running
                        or SoftwareLaunchLedgerState.Unknown
                        or SoftwareLaunchLedgerState.Exited,
                SoftwareLaunchLedgerState.Running =>
                    next is SoftwareLaunchLedgerState.Unknown
                        or SoftwareLaunchLedgerState.Exited,
                SoftwareLaunchLedgerState.Unknown =>
                    next == SoftwareLaunchLedgerState.Exited,
                _ => false
            };

        private void ValidateActualOwnerBinding()
        {
            if (_boundProcessMetadata is null)
                throw new SoftwareLaunchProducerException(
                    "software.launch.run_actual_owner_unknown",
                    SoftwareLaunchProducerStatus.Unknown, Current, this,
                    retainedResource:
                        new SoftwareLaunchRetainedOwner(_hostUse, _resources));
            if (_resources.SoftwareLaunchResourcesClosed
                || _resources.ProcessCloseConfirmed)
                return;
            if (_resources.ProcessMetadata == _boundProcessMetadata)
                return;
            throw new SoftwareLaunchProducerException(
                "software.launch.run_actual_owner_unknown",
                SoftwareLaunchProducerStatus.Unknown, Current, this,
                retainedResource: _resources);
        }

        private static (SoftwareLaunchProcessMetadata? Actual,
            bool DurableTrusted) CaptureMetadataBinding(
                SoftwareLaunchLedgerRecord current,
                SoftwareLaunchOwnedResourceChain resources)
        {
            SoftwareLaunchProcessMetadata? actual = resources.ProcessMetadata;
            return (actual, current.ProcessMetadata is null
                || actual is not null
                    && current.ProcessMetadata == actual);
        }

        private async ValueTask ReleaseResourcesAsync()
        {
            if (_resourcesReleased) return;
            try
            {
                await _resources.DisposeAsync();
                if (!_resources.SoftwareLaunchResourcesClosed)
                    throw new InvalidOperationException(
                        "software.launch.resources.close_unconfirmed");
            }
            catch (Exception error)
            {
                throw new SoftwareLaunchProducerException(
                    "software.launch.run_cleanup_unknown",
                    SoftwareLaunchProducerStatus.Unknown, Current, this,
                    error, _resources);
            }
            try
            {
                await _hostUse.DisposeAsync();
            }
            catch (Exception error)
            {
                _resources.RetainPrimary(error);
                throw new SoftwareLaunchProducerException(
                    "software.launch.parent_cleanup_unknown",
                    SoftwareLaunchProducerStatus.Unknown, Current, this,
                    error);
            }
            _resourcesReleased = true;
        }

        private void ValidatePendingExitReceipt(
            SoftwareLaunchLedgerRecord completed)
        {
            if (_exitBefore is null || _exitTransition is null)
                throw new SoftwareLaunchProducerException(
                    "software.launch.exited_receipt_binding_unknown",
                    SoftwareLaunchProducerStatus.Unknown, Current, this,
                    retainedResource:
                        new SoftwareLaunchRetainedOwner(_hostUse, _resources));
            if (_exitBefore.Intent != intent
                || _exitBefore.Revision != _exitTransition.ExpectedRevision
                || !AllowsRefresh(_exitBefore.State,
                    SoftwareLaunchLedgerState.Exited)
                || _exitTransition.RecordedAtUtc < _exitBefore.UpdatedAtUtc
                || _exitBefore.ProcessMetadata
                    != _durableProcessMetadata)
                throw new SoftwareLaunchProducerException(
                    "software.launch.exited_before_binding_unknown",
                    SoftwareLaunchProducerStatus.Unknown, Current, this,
                    retainedResource:
                        new SoftwareLaunchRetainedOwner(_hostUse, _resources));
            SoftwareLaunchLedgerStateMachine.ValidateTransitionReceipt(
                completed, _exitTransition, intent, _durableProcessMetadata);
            SoftwareLaunchLedgerStateMachine.ValidateRecord(completed);
            if (completed.State != SoftwareLaunchLedgerState.Exited
                || completed.Intent != intent
                || completed.ProcessMetadata != _durableProcessMetadata
                || !Equals(completed.TreeExitEvidence,
                    _exitTransition.TreeExitEvidence))
                throw new SoftwareLaunchProducerException(
                    "software.launch.exited_receipt_binding_unknown",
                    SoftwareLaunchProducerStatus.Unknown, Current, this,
                    new InvalidOperationException(
                        "software.launch.exited_receipt_binding_unknown"),
                    new SoftwareLaunchRetainedOwner(_hostUse, _resources));
        }
    }

    private sealed class SoftwareLaunchLedgerCommitUnknownException(
        SoftwareLaunchLedgerTransition? transition,
        Exception primaryFailure,
        Exception recoveryFailure) : Exception(
            "software.launch.ledger.commit_unknown",
            new AggregateException(primaryFailure, recoveryFailure))
    {
        public SoftwareLaunchLedgerTransition? Transition { get; } =
            transition;
        public Exception PrimaryFailure { get; } = primaryFailure;
        public Exception RecoveryFailure { get; } = recoveryFailure;
    }

    private sealed class SoftwareLaunchRetainedOwner(
        ISoftwareLaunchHostUse hostUse,
        SoftwareLaunchOwnedResourceChain resources) :
        IAsyncDisposable,
        ISoftwarePublicationCloseAcknowledgement
    {
        private int _disposed;

        public bool SoftwarePublicationCloseConfirmed =>
            Volatile.Read(ref _disposed) != 0;

        public async ValueTask DisposeAsync()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            await resources.DisposeAsync();
            if (!resources.SoftwareLaunchResourcesClosed)
                throw new InvalidOperationException(
                    "software.launch.resources.close_unconfirmed");
            await hostUse.DisposeAsync();
            if (hostUse is ISoftwarePublicationCloseAcknowledgement
                {
                    SoftwarePublicationCloseConfirmed: false
                })
                throw new InvalidOperationException(
                    "software.launch.parent.close_unconfirmed");
            Volatile.Write(ref _disposed, 1);
        }
    }
}
