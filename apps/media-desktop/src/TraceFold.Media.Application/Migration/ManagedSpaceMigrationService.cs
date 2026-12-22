using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Migration;

/// <summary>
/// One operation, one genuine maintenance owner. All collaborators must belong
/// to the independent App-root maintenance lifetime, not the old Host scope.
/// Construction is inert; no service resolution occurs after Host closure.
/// </summary>
public sealed class ManagedSpaceMigrationService : IManagedSpaceMigrationService
{
    private readonly IManagedSpaceMigrationHost _host;
    private readonly IManagedSpaceRelocationMaintenanceFactory _factory;
    private readonly IUserDataRelocationDatabaseSnapshotter _snapshotter;
    private readonly IUserDataRelocationDatabaseRebinder _rebinder;
    private readonly IAudioRelocationTargetBinder _audio;
    private readonly SemaphoreSlim _run = new(1, 1);

    public ManagedSpaceMigrationService(IManagedSpaceMigrationHost host,
        IManagedSpaceRelocationMaintenanceFactory maintenanceFactory,
        IUserDataRelocationDatabaseSnapshotter snapshotter,
        IUserDataRelocationDatabaseRebinder rebinder, IAudioRelocationTargetBinder audioBinder)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _factory = maintenanceFactory ?? throw new ArgumentNullException(nameof(maintenanceFactory));
        _snapshotter = snapshotter ?? throw new ArgumentNullException(nameof(snapshotter));
        _rebinder = rebinder ?? throw new ArgumentNullException(nameof(rebinder));
        _audio = audioBinder ?? throw new ArgumentNullException(nameof(audioBinder));
    }

    public async Task<ManagedSpaceMigrationResult> RelocateAsync(ManagedSpaceMigrationRequest request,
        Func<ManagedSpaceMigrationReview, CancellationToken, Task<ManagedSpaceMigrationDecision>> confirmReviewAsync,
        CancellationToken cancellationToken)
    {
        await _run.WaitAsync(cancellationToken);
        try { return await RunAsync(request, confirmReviewAsync, cancellationToken); }
        finally { _run.Release(); }
    }

    private async Task<ManagedSpaceMigrationResult> RunAsync(ManagedSpaceMigrationRequest request,
        Func<ManagedSpaceMigrationReview, CancellationToken, Task<ManagedSpaceMigrationDecision>> confirm,
        CancellationToken token)
    {
        ManagedSpaceMigrationPhase phase = ManagedSpaceMigrationPhase.ValidateRequest;
        ManagedSpaceMigrationReceipt receipt = new(null, null, ManagedSpaceMaintenanceOwnership.Unknown,
            null, null, null, null, null, null, null, null, Array.Empty<string>());
        IManagedSpaceRelocationMaintenance? maintenance = null;
        IManagedSpaceRelocationTarget? target = null;
        IManagedSpaceMaintenanceUse? use = null;
        IRootClaimLease? source = null;
        IRootClaimLease? targetWriter = null;
        ManagedSpaceMigrationReview? review = null;
        SpaceContext? sourceContext = null, targetContext = null;
        var knownPaths = new HashSet<string>(StringComparer.Ordinal);
        var cleanup = new List<Exception>();
        Exception? primary = null;
        ManagedSpaceMigrationHostReadyException? hostReadyFailure = null;
        bool primaryFromBody = false, drainConfirmed = false, transferAttempted = false;
        bool transferred = false, activationAttempted = false, activationReady = false;
        bool activationUnknown = false;
        bool sourceDetached = false, sourceClosed = false, sourceClosureConfirmed = false, sourceConfirmationAttempted = false;
        ManagedSpaceMigrationOutcome outcome = ManagedSpaceMigrationOutcome.Declined;

        ManagedSpaceMaintenanceReceipt? Observe()
        {
            if (maintenance is null) return null;
            ManagedSpaceMaintenanceReceipt observed = maintenance.ReadReceipt();
            ArgumentNullException.ThrowIfNull(observed);
            ArgumentNullException.ThrowIfNull(observed.KnownOwnedPaths);
            foreach (string path in observed.KnownOwnedPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) throw new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete);
                knownPaths.Add(path);
            }
            transferred |= observed.Ownership == ManagedSpaceMaintenanceOwnership.New;
            sourceClosureConfirmed |= sourceClosed && observed.SourceHostClosed == true;
            receipt = new(observed.MigrationId == Guid.Empty ? null : observed.MigrationId,
                observed.SourceContext?.SpaceId ?? sourceContext?.SpaceId, observed.Ownership,
                observed.SourceContext ?? sourceContext, observed.TargetContext ?? targetContext,
                drainConfirmed && observed.SourceDrained == true ? true : observed.SourceDrained == false ? false : null,
                observed.SourceLeaseReleased, observed.TargetWritersClosed,
                activationReady ? true : activationUnknown ? null : observed.TargetActivated, observed.MaintenanceReleased, observed.JournalFinalized,
                Array.AsReadOnly(knownPaths.ToArray()), transferred ? true : transferAttempted ? null : false,
                sourceClosureConfirmed ? true : observed.SourceHostClosed == false ? false : null);
            return observed;
        }

        void ObserveCleanup()
        {
            try { Observe(); }
            catch (Exception error)
            {
                cleanup.Add(error);
                if (transferAttempted) receipt = receipt with { Ownership = ManagedSpaceMaintenanceOwnership.Unknown };
            }
        }

        async Task JoinSourceClosureAsync()
        {
            if (source is null || maintenance is null)
                throw new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete);
            if (!sourceDetached)
            {
                await _host.AcknowledgeSourceHandoffAsync(source, CancellationToken.None);
                sourceDetached = true;
            }
            if (!sourceClosed)
            {
                await _host.CloseSourceAsync(CancellationToken.None);
                sourceClosed = true;
            }
            _host.EnsureMaintenanceLifetimeActive();
            if (!sourceClosureConfirmed)
            {
                // A failed acknowledgement is observed, not blindly republished
                // in the same session. The backend retains an uncertain fence.
                if (!sourceConfirmationAttempted)
                {
                    sourceConfirmationAttempted = true;
                    await maintenance.ConfirmSourceHostClosedAsync(source, CancellationToken.None);
                }
                Observe();
                if (!sourceClosureConfirmed)
                    throw new StageFailure(ManagedSpaceMigrationErrorCode.QuiescenceUnconfirmed);
            }
        }

        try
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(confirm);
            ManagedSpaceRelocationIntent intent;
            try { intent = new(request.DestinationParentDirectory, request.DirectoryName); }
            catch (ArgumentException error) { throw new StageFailure(ManagedSpaceMigrationErrorCode.InvalidRequest, error); }
            _host.EnsureMaintenanceLifetimeActive();
            source = _host.SourceLease
                ?? throw new StageFailure(ManagedSpaceMigrationErrorCode.SourceUnavailable);

            // Create is inert. Ownership is accepted before reading any other
            // backend getter or beginning a durable/OS operation.
            maintenance = _factory.Create(source, intent)
                ?? throw new StageFailure(ManagedSpaceMigrationErrorCode.SourceUnavailable);
            sourceContext = source.Context;
            RootClaimLeaseReference sourceReference = source.Reference;
            if (!sourceContext.SpaceId.IsAssigned || sourceReference.SpaceId != sourceContext.SpaceId)
                throw new StageFailure(ManagedSpaceMigrationErrorCode.SourceUnavailable);

            if (maintenance is IManagedSpaceRelocationBeginPreflight preflight)
            {
                ManagedSpaceRelocationBeginEligibility eligibility;
                try
                {
                    eligibility =
                        await preflight.InspectBeginEligibilityAsync(
                            token);
                }
                catch (ManagedSpaceRelocationBeginConflictException)
                {
                    throw;
                }
                catch (OperationCanceledException error)
                    when (token.IsCancellationRequested)
                {
                    throw new StageFailure(
                        ManagedSpaceMigrationErrorCode.Cancelled,
                        error);
                }
                catch (Exception error)
                {
                    throw new StageFailure(
                        ManagedSpaceMigrationErrorCode
                            .PreflightUnavailable,
                        error);
                }
                if (eligibility
                    != ManagedSpaceRelocationBeginEligibility.Ready)
                {
                    throw new ManagedSpaceRelocationBeginConflictException(
                        eligibility);
                }
            }

            phase = ManagedSpaceMigrationPhase.SealAdmission;
            await _host.SealSourceAdmissionAsync(token);
            phase = ManagedSpaceMigrationPhase.BeginMaintenance;
            await maintenance.BeginAsync(token);
            Observe();
            RequireSource(receipt, sourceContext);

            phase = ManagedSpaceMigrationPhase.DrainSource;
            ManagedSpaceMigrationQuiescence quiescence = await _host.DrainSourceAsync(token);
            token.ThrowIfCancellationRequested();
            if (quiescence is null || quiescence.SourceLease != sourceReference
                || quiescence.State != ManagedSpaceMigrationQuiescenceState.Confirmed
                || quiescence.UnconfirmedResources is null || quiescence.UnconfirmedResources.Count != 0)
                throw new StageFailure(ManagedSpaceMigrationErrorCode.QuiescenceUnconfirmed);
            drainConfirmed = true;

            phase = ManagedSpaceMigrationPhase.HandoffSource;
            await maintenance.HandoffDrainedSourceAsync(token);
            Observe();
            if (receipt.SourceDrained != true || receipt.SourceLeaseReleased != true)
                throw new StageFailure(ManagedSpaceMigrationErrorCode.QuiescenceUnconfirmed);
            phase = ManagedSpaceMigrationPhase.CloseSource;
            await JoinSourceClosureAsync();
            token.ThrowIfCancellationRequested();

            phase = ManagedSpaceMigrationPhase.CreateTarget;
            target = await maintenance.CreateTargetAsync(token)
                ?? throw new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete);
            use = target.RetainUse() ?? throw new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete);
            use.EnsureActive();
            targetContext = target.TargetContext;
            if (target.MigrationId == Guid.Empty || target.MigrationId != maintenance.MigrationId
                || use.MigrationId != target.MigrationId || target.SpaceId != sourceContext.SpaceId
                || target.SourceContext.SpaceId != sourceContext.SpaceId || targetContext.SpaceId != sourceContext.SpaceId
                || !Equals(target.SourceContext.DataRoot.Identity, sourceContext.DataRoot.Identity)
                || Equals(targetContext.DataRoot.Identity, sourceContext.DataRoot.Identity))
                throw new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete);
            Observe();

            phase = ManagedSpaceMigrationPhase.CaptureDatabase;
            ManagedSpaceRelocationDatabaseFacts snapshot = (await _snapshotter.CaptureAsync(use, target, token)).Validate();
            // Preflight schema/operational rows before business payload copying.
            // No originals have yet been copied; Validate does not rebase them.
            await _rebinder.ValidateAsync(use, target, new(new HashSet<string>(StringComparer.Ordinal)), token);
            phase = ManagedSpaceMigrationPhase.CopyFiles;
            ManagedSpaceRelocationCopyResult copied = (await maintenance.CopyAndVerifyFilesAsync(token)).Validate();
            foreach (string path in copied.KnownOwnedPaths) knownPaths.Add(path);
            use.EnsureActive();

            phase = ManagedSpaceMigrationPhase.RebindDatabase;
            await _rebinder.RebindAsync(use, target, new(copied.AvailableOriginalIdentities), token);
            AudioRelocationTargetBindingResult audio = await _audio.RebindIfPresentAsync(use, target, token);
            if (audio.State is not (AudioRelocationTargetBindingState.NoState or AudioRelocationTargetBindingState.Rebound
                or AudioRelocationTargetBindingState.AlreadyBound))
                throw new StageFailure(ManagedSpaceMigrationErrorCode.AudioBindingUnconfirmed);
            phase = ManagedSpaceMigrationPhase.VerifyTarget;
            ManagedSpaceRelocationDatabaseFacts finalDatabase =
                (await _snapshotter.ObserveFinalAsync(use, target, snapshot, token)).Validate();
            if (snapshot.SourceDatabaseLength != finalDatabase.SourceDatabaseLength
                || !HashEquals(snapshot.SourceDatabaseSha256, finalDatabase.SourceDatabaseSha256))
                throw new StageFailure(ManagedSpaceMigrationErrorCode.InvalidReview);
            phase = ManagedSpaceMigrationPhase.ReleaseOperation;
            IManagedSpaceMaintenanceUse completedUse = use;
            use = null;
            await completedUse.DisposeAsync();
            IManagedSpaceRelocationTarget completedTarget = target;
            target = null;
            await completedTarget.DisposeAsync();

            phase = ManagedSpaceMigrationPhase.VerifyTarget;
            ManagedSpaceOwnershipTransferFacts facts = await maintenance.CreateReviewAsync(finalDatabase, token);
            Observe();
            RequireReview(facts, receipt, sourceContext, targetContext, copied, finalDatabase);
            review = ToReview(facts);
            _host.EnsureMaintenanceLifetimeActive();
            phase = ManagedSpaceMigrationPhase.Review;
            ManagedSpaceMigrationDecision decision = await confirm(review, token);
            token.ThrowIfCancellationRequested();
            _host.EnsureMaintenanceLifetimeActive();
            if (decision == ManagedSpaceMigrationDecision.Unknown || !Enum.IsDefined(decision))
                throw new StageFailure(ManagedSpaceMigrationErrorCode.DecisionInvalid);
            if (decision == ManagedSpaceMigrationDecision.Confirm)
            {
                phase = ManagedSpaceMigrationPhase.TransferOwnership;
                transferAttempted = true;
                receipt = receipt with { Ownership = ManagedSpaceMaintenanceOwnership.Unknown, OwnershipTransferred = null };
                ManagedSpaceOwnershipTransferReceipt publication = (await maintenance.PublishOwnershipAsync(facts, token)).Validate();
                transferred = publication.Ownership == ManagedSpaceMaintenanceOwnership.New;
                foreach (string path in publication.KnownOwnedPaths) knownPaths.Add(path);
                Observe();
                if (publication.Ownership != ManagedSpaceMaintenanceOwnership.New || receipt.Ownership != ManagedSpaceMaintenanceOwnership.New)
                    throw new StageFailure(ManagedSpaceMigrationErrorCode.OwnershipUnconfirmed);

                // Known-New cannot be cancelled into an Old rollback by a
                // review/page/old Host token. Finish only the target path.
                _host.EnsureMaintenanceLifetimeActive();
                phase = ManagedSpaceMigrationPhase.ActivateTarget;
                targetWriter = await maintenance.CreateTargetWriterLeaseAsync(CancellationToken.None);
                if (targetWriter is null || targetWriter.Context.SpaceId != sourceContext.SpaceId
                    || !Equals(targetWriter.Context.DataRoot.Identity, targetContext.DataRoot.Identity)
                    || !HashEquals(targetWriter.Context.DescriptorSha256, targetContext.DescriptorSha256)
                    || targetWriter.Reference.SpaceId != sourceContext.SpaceId
                    || !Equals(targetWriter.Reference.RootIdentity, targetContext.DataRoot.Identity))
                    throw new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete);
                activationAttempted = true;
                await _host.ActivateTargetAsync(targetWriter, CancellationToken.None);
                activationReady = true;
                await maintenance.ConfirmActivatedAsync(targetWriter, CancellationToken.None);
                Observe();
                phase = ManagedSpaceMigrationPhase.Complete;
                await maintenance.CompleteAsync(CancellationToken.None);
                Observe();
                outcome = ManagedSpaceMigrationOutcome.Completed;
            }
        }
        catch (Exception error)
        {
            primary = error;
            if (activationAttempted && phase == ManagedSpaceMigrationPhase.ActivateTarget
                && error is ManagedSpaceMigrationHostReadyException ready)
            {
                hostReadyFailure = ready;
                primary = ready.PrimaryFailure;
                cleanup.AddRange(ready.CleanupFailures);
                activationReady = ReferenceEquals(ready.ReadyLease, targetWriter);
                activationUnknown = !activationReady;
                receipt = receipt with { TargetActivated = activationReady ? true : null };
            }
            primaryFromBody = phase != ManagedSpaceMigrationPhase.ReleaseOperation;
        }
        finally
        {
            // Handoff can have succeeded before its acknowledgement failed.
            // Read the real operation before disposing any maintenance owner.
            if (maintenance is not null) ObserveCleanup();
            if (drainConfirmed && receipt.SourceLeaseReleased == true && !sourceClosureConfirmed)
            {
                try { await JoinSourceClosureAsync(); }
                catch (Exception error)
                {
                    if (!ReferenceEquals(error, primary)) cleanup.Add(error);
                }
            }
            if (activationAttempted && !activationReady && !activationUnknown && targetWriter is not null && maintenance is not null)
            {
                try
                {
                    await _host.CloseUnconfirmedTargetAsync(CancellationToken.None);
                    await maintenance.ConfirmUnactivatedTargetHostClosedAsync(targetWriter, CancellationToken.None);
                }
                catch (Exception error) { cleanup.Add(error); }
            }
            if (use is not null)
            {
                try { await use.DisposeAsync(); }
                catch (Exception error) { cleanup.Add(error); }
            }
            if (target is not null)
            {
                try { await target.DisposeAsync(); }
                catch (Exception error) { cleanup.Add(error); }
            }
            if (maintenance is not null)
            {
                try { await maintenance.DisposeAsync(); }
                catch (Exception error) { cleanup.Add(error); }
                ObserveCleanup();
            }
        }

        if (primary is null && cleanup.Count > 0)
        {
            primary = cleanup[0];
            cleanup.RemoveAt(0);
            phase = ManagedSpaceMigrationPhase.ReleaseOperation;
        }
        if (primary is not null)
            throw new ManagedSpaceMigrationServiceException(ErrorCode(primary, primaryFromBody && !transferred), phase,
                receipt, primary, cleanup, hostReadyFailure);
        if (review is null || receipt.MaintenanceReleased != true || receipt.JournalFinalized != true
            || receipt.TargetWritersClosed != true || receipt.SourceDrained != true || receipt.SourceLeaseReleased != true
            || receipt.SourceHostClosed != true
            || (outcome == ManagedSpaceMigrationOutcome.Completed
                ? receipt.Ownership != ManagedSpaceMaintenanceOwnership.New || receipt.TargetActivated != true || receipt.OwnershipTransferred != true
                : receipt.Ownership != ManagedSpaceMaintenanceOwnership.Old))
            throw new ManagedSpaceMigrationServiceException(ManagedSpaceMigrationErrorCode.Incomplete,
                ManagedSpaceMigrationPhase.ReleaseOperation, receipt,
                new StageFailure(ManagedSpaceMigrationErrorCode.Incomplete), []);
        return new(outcome, review, receipt);
    }

    private static void RequireSource(ManagedSpaceMigrationReceipt receipt, SpaceContext source)
    {
        if (receipt.MigrationId is null || receipt.MigrationId == Guid.Empty || receipt.SourceContext is null
            || receipt.SpaceId != source.SpaceId || !Equals(receipt.SourceContext.DataRoot.Identity, source.DataRoot.Identity)
            || !HashEquals(receipt.SourceContext.DescriptorSha256, source.DescriptorSha256)
            || receipt.Ownership != ManagedSpaceMaintenanceOwnership.Old)
            throw new StageFailure(ManagedSpaceMigrationErrorCode.SourceUnavailable);
    }

    private static void RequireReview(ManagedSpaceOwnershipTransferFacts facts, ManagedSpaceMigrationReceipt receipt,
        SpaceContext source, SpaceContext target, ManagedSpaceRelocationCopyResult copy, ManagedSpaceRelocationDatabaseFacts database)
    {
        if (facts is null || facts.MigrationId != receipt.MigrationId || facts.SpaceId != source.SpaceId
            || !Equals(facts.SourceRoot.Identity, source.DataRoot.Identity) || !Equals(facts.TargetRoot.Identity, target.DataRoot.Identity)
            || !HashEquals(facts.SourceDescriptorSha256, source.DescriptorSha256)
            || !HashEquals(facts.TargetDescriptorSha256, target.DescriptorSha256)
            || !HashEquals(facts.InventorySha256, copy.InventorySha256)
            || facts.SourceDatabaseLength != database.SourceDatabaseLength || facts.TargetDatabaseLength != database.TargetDatabaseLength
            || !HashEquals(facts.SourceDatabaseSha256, database.SourceDatabaseSha256)
            || !HashEquals(facts.TargetDatabaseSha256, database.TargetDatabaseSha256)
            || !facts.AppliedMigrations.SequenceEqual(database.AppliedMigrations, StringComparer.Ordinal)
            || receipt.TargetWritersClosed != true || receipt.Ownership != ManagedSpaceMaintenanceOwnership.Old)
            throw new StageFailure(ManagedSpaceMigrationErrorCode.InvalidReview);
    }

    private static ManagedSpaceMigrationReview ToReview(ManagedSpaceOwnershipTransferFacts facts) =>
        new(facts.MigrationId, facts.SpaceId, facts.SourceRoot, facts.TargetRoot, facts.SourceDescriptorSha256,
            facts.TargetDescriptorSha256, facts.RegistryGeneration, facts.RegistryRawSha256, facts.InventorySha256,
            facts.SourceDatabaseLength, facts.SourceDatabaseSha256, facts.TargetDatabaseLength, facts.TargetDatabaseSha256,
            Array.AsReadOnly(facts.AppliedMigrations.ToArray()), facts.MaintenanceEpoch);

    private static bool HashEquals(string first, string second) => StringComparer.OrdinalIgnoreCase.Equals(first, second);

    private static string ErrorCode(Exception primary, bool fromBody)
    {
        if (primary is StageFailure stage) return stage.Code;
        if (primary is UserDataRelocationDatabaseException database) return database.Code;
        if (primary is ManagedSpaceRelocationBeginConflictException conflict)
            return ManagedSpaceMigrationErrorCode.ForBeginEligibility(
                conflict.Eligibility);
        if (PrimaryCancellation(primary))
            return fromBody ? ManagedSpaceMigrationErrorCode.Cancelled : ManagedSpaceMigrationErrorCode.Failed;
        if (SpacesFailureFacts.TryRead(primary, out SpacesFailureFacts? facts))
            return facts.PrimaryStableCode ?? facts.BoundaryStableCode ?? ManagedSpaceMigrationErrorCode.Failed;
        return ManagedSpaceMigrationErrorCode.Failed;
    }

    private static bool PrimaryCancellation(Exception failure)
    {
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        Exception? current = failure;
        while (current is not null && visited.Add(current))
        {
            if (current is OperationCanceledException) return true;
            if (current is ManagedSpaceMigrationServiceException migration) { current = migration.PrimaryFailure; continue; }
            if (!SpacesFailureFacts.TryRead(current, out SpacesFailureFacts? facts) || !facts.PrimaryAttributionKnown) return false;
            current = facts.PrimaryFailure;
        }
        return false;
    }

    private sealed class StageFailure(string code, Exception? inner = null) : InvalidOperationException(code, inner)
    {
        public string Code { get; } = code;
    }
}
