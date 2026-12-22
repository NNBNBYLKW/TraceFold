using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Migration;

/// <summary>Current-namespace recovery with no ordinary source Host/admission prerequisite.</summary>
public sealed class ManagedSpaceMigrationRecoveryService : IManagedSpaceMigrationRecoveryService
{
    private readonly IManagedSpaceRelocationRecoveryCatalog _catalog;
    private readonly IManagedSpaceRelocationRecoveryFactory _factory;
    private readonly IManagedSpaceMigrationRecoveryHost _host;
    private readonly IUserDataRelocationRecoveryDatabaseVerifier _database;
    private readonly IUserDataRelocationDatabaseSnapshotter? _snapshotter;
    private readonly IUserDataRelocationDatabaseRebinder? _rebinder;
    private readonly IAudioRelocationTargetBinder? _audio;
    private readonly SemaphoreSlim _run = new(1, 1);

    public ManagedSpaceMigrationRecoveryService(IManagedSpaceRelocationRecoveryCatalog catalog,
        IManagedSpaceRelocationRecoveryFactory recoveryFactory, IManagedSpaceMigrationRecoveryHost host,
        IUserDataRelocationRecoveryDatabaseVerifier databaseVerifier,
        IUserDataRelocationDatabaseSnapshotter? snapshotter = null,
        IUserDataRelocationDatabaseRebinder? rebinder = null,
        IAudioRelocationTargetBinder? audioBinder = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _factory = recoveryFactory ?? throw new ArgumentNullException(nameof(recoveryFactory));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _database = databaseVerifier ?? throw new ArgumentNullException(nameof(databaseVerifier));
        _snapshotter = snapshotter;
        _rebinder = rebinder;
        _audio = audioBinder;
    }

    public async Task<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _host.EnsureRecoveryLifetimeActive();
            IReadOnlyList<ManagedSpaceRelocationRecoverySummary> entries = await _catalog.ListAsync(cancellationToken);
            ArgumentNullException.ThrowIfNull(entries);
            var ids = new HashSet<Guid>();
            var copy = new List<ManagedSpaceRelocationRecoverySummary>();
            foreach (ManagedSpaceRelocationRecoverySummary entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry is null || !ids.Add(entry.MigrationId) || entry.Blocks is null)
                    throw new InvalidOperationException(ManagedSpaceMigrationRecoveryErrorCode.DiscoveryFailed);
                _ = new ManagedSpaceRecoverySelector(entry.MigrationId, entry.SelectedMaintenanceEpoch, entry.RegistryRawSha256);
                copy.Add(entry with { Blocks = Array.AsReadOnly(entry.Blocks.ToArray()) });
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Array.AsReadOnly(copy.OrderBy(entry => entry.MigrationId).ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ManagedSpaceMigrationRecoveryException(ManagedSpaceMigrationRecoveryErrorCode.DiscoveryFailed,
                ManagedSpaceMigrationRecoveryPhase.Discover, EmptyReceipt(), error, []);
        }
    }

    public async Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(ManagedSpaceMigrationRecoveryRequest request,
        Func<ManagedSpaceMigrationRecoveryReview, CancellationToken, Task<ManagedSpaceMigrationRecoveryDecision>> confirmReviewAsync,
        CancellationToken cancellationToken)
    {
        await _run.WaitAsync(cancellationToken);
        try { return await RunAsync(request, confirmReviewAsync, cancellationToken); }
        finally { _run.Release(); }
    }

    private async Task<ManagedSpaceMigrationRecoveryResult> RunAsync(ManagedSpaceMigrationRecoveryRequest request,
        Func<ManagedSpaceMigrationRecoveryReview, CancellationToken, Task<ManagedSpaceMigrationRecoveryDecision>> confirm,
        CancellationToken token)
    {
        ManagedSpaceMigrationRecoveryPhase phase = ManagedSpaceMigrationRecoveryPhase.ValidateRequest;
        ManagedSpaceMigrationRecoveryReceipt receipt = EmptyReceipt();
        IManagedSpaceRelocationRecovery? recovery = null;
        IManagedSpaceRelocationRecoveryData? data = null;
        IManagedSpaceRecoveryUse? use = null;
        IManagedSpaceRelocationMaintenance? child = null;
        IManagedSpaceRelocationTarget? childTarget = null;
        IManagedSpaceMaintenanceUse? childUse = null;
        ManagedSpaceOwnershipTransferFacts? childReview = null;
        bool? childWritersClosed = null;
        IRootClaimLease? ownerWriter = null;
        ManagedSpaceRelocationRecoveryFacts? facts = null;
        ManagedSpaceMigrationRecoveryReview? review = null;
        ManagedSpaceMaintenanceOwnership selectedOwner = ManagedSpaceMaintenanceOwnership.Unknown;
        var knownPaths = new HashSet<string>(StringComparer.Ordinal);
        var cleanup = new List<Exception>();
        Exception? primary = null;
        ManagedSpaceMigrationHostReadyException? hostReadyFailure = null;
        bool fromBody = false, verified = false, knownNew = false, actionCommitted = false, actionStarted = false;
        bool activationAttempted = false, activationReady = false;
        bool activationUnknown = false;

        void Observe()
        {
            if (recovery is null) return;
            ManagedSpaceRecoveryReceipt observed = recovery.ReadReceipt();
            ArgumentNullException.ThrowIfNull(observed);
            ArgumentNullException.ThrowIfNull(observed.KnownOwnedPaths);
            foreach (string path in observed.KnownOwnedPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
                knownPaths.Add(path);
            }
            if (!observed.PublicationUnknown && observed.Ownership == ManagedSpaceMaintenanceOwnership.New) knownNew = true;
            ManagedSpaceMaintenanceOwnership ownership = observed.PublicationUnknown
                ? ManagedSpaceMaintenanceOwnership.Unknown : observed.Ownership;
            bool? targetReady = selectedOwner == ManagedSpaceMaintenanceOwnership.New
                ? activationReady ? true : activationUnknown ? null : observed.TargetActivated : observed.TargetActivated;
            bool? sourceReady = selectedOwner == ManagedSpaceMaintenanceOwnership.Old
                ? activationReady ? true : activationUnknown ? null : observed.SourceActivated : observed.SourceActivated;
            // Original shutdown/lease facts are not inferred from recovery IO.
            var migration = new ManagedSpaceMigrationReceipt(observed.MigrationId == Guid.Empty ? null : observed.MigrationId,
                facts?.SpaceId, ownership, facts?.SourceContext, facts?.TargetContext, null, null, childWritersClosed,
                targetReady, null, observed.JournalFinalized, Array.AsReadOnly(knownPaths.ToArray()),
                knownNew ? true : null, observed.SourceHostClosed);
            receipt = new(migration, observed.RecoveryEpoch == Guid.Empty ? null : observed.RecoveryEpoch,
                verified && observed.CheckpointValidated == true ? true : observed.CheckpointValidated == false ? false : null,
                observed.RecoveryReleased, sourceReady);
        }

        void ObserveCleanup()
        {
            try { ObserveChild(); }
            catch (Exception error) { cleanup.Add(error); }
            try { Observe(); }
            catch (Exception error)
            {
                cleanup.Add(error);
                if (actionStarted) receipt = receipt with { Migration = receipt.Migration with
                    { Ownership = ManagedSpaceMaintenanceOwnership.Unknown, OwnershipTransferred = knownNew ? true : receipt.Migration.OwnershipTransferred } };
            }
        }

        void ObserveChild()
        {
            if (child is null) return;
            ManagedSpaceMaintenanceReceipt observed = child.ReadReceipt();
            if (observed is null || observed.MigrationId != request.MigrationId || observed.KnownOwnedPaths is null)
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            foreach (string path in observed.KnownOwnedPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
                knownPaths.Add(path);
            }
            if (observed.Ownership == ManagedSpaceMaintenanceOwnership.New) knownNew = true;
            childWritersClosed = observed.TargetWritersClosed;
        }

        async Task CloseChildAsync()
        {
            if (child is null) return;
            IManagedSpaceRelocationMaintenance closing = child;
            try { await closing.DisposeAsync(); }
            catch
            {
                try { ObserveChild(); } catch (Exception error) { cleanup.Add(error); }
                child = null;
                throw;
            }
            try { ObserveChild(); } finally { child = null; }
        }

        async Task VerifyCheckpointAsync(ManagedSpaceRelocationRecoveryFacts expected, CancellationToken verifyToken)
        {
            if (recovery is null) throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.AdmissionUnconfirmed);
            verified = false;
            data = await recovery.CreateDatabaseVerificationAccessAsync(expected, verifyToken)
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            use = data.RetainUse() ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            use.EnsureActive();
            if (data.MigrationId != expected.MigrationId || use.MigrationId != expected.MigrationId
                || data.RecoveryEpoch != expected.RecoveryEpoch || use.RecoveryEpoch != expected.RecoveryEpoch
                || data.Ownership != expected.Ownership || data.Checkpoint != expected.Checkpoint
                || !SameContext(data.SourceContext, expected.SourceContext) || !SameContext(data.TargetContext, expected.TargetContext))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            UserDataRelocationRecoveryDatabaseEvidence evidence = await _database.VerifyAsync(use, data, expected, verifyToken);
            RequireDatabase(evidence, expected);
            phase = ManagedSpaceMigrationRecoveryPhase.ReleaseRecovery;
            IManagedSpaceRecoveryUse closedUse = use; use = null;
            await closedUse.DisposeAsync();
            IManagedSpaceRelocationRecoveryData closedData = data; data = null;
            await closedData.DisposeAsync();
            verified = true;
        }

        async Task<ManagedSpaceRelocationRecoveryFacts> PrepareTargetAsync(ManagedSpaceRelocationRecoveryFacts initial)
        {
            IManagedSpaceRelocationRecovery parent = recovery
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            IUserDataRelocationDatabaseSnapshotter snapshotter = _snapshotter
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            IUserDataRelocationDatabaseRebinder rebinder = _rebinder
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            IAudioRelocationTargetBinder audioBinder = _audio
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            phase = ManagedSpaceMigrationRecoveryPhase.PrepareTarget;
            // The parent prepares its existing owned snapshot/staged database.
            // This child never borrows a normal source Host or starts a second maintenance owner.
            IManagedSpaceRelocationMaintenance activeChild = child = await parent.ResumeMigrationAsync(initial, token)
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            ObserveChild();
            phase = ManagedSpaceMigrationRecoveryPhase.Revalidate;
            ManagedSpaceRelocationRecoveryFacts prepared = (await parent.RevalidateAsync(token)).Validate();
            RequireFacts(prepared, new(request.MigrationId, request.MaintenanceEpoch, request.RegistrySha256));
            RequireIdentity(initial, prepared);
            if (prepared.Ownership != ManagedSpaceMaintenanceOwnership.Old
                || prepared.Checkpoint != ManagedSpaceRelocationCheckpoint.SnapshotFixed
                || prepared.TargetContext is null || !SameContext(initial.SourceContext, prepared.SourceContext)
                || initial.TargetContext is not null && !SameContext(initial.TargetContext, prepared.TargetContext))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            facts = prepared;
            await VerifyCheckpointAsync(prepared, token);
            phase = ManagedSpaceMigrationRecoveryPhase.PrepareTarget;
            IManagedSpaceRelocationTarget activeTarget = childTarget = await activeChild.CreateTargetAsync(token)
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            IManagedSpaceMaintenanceUse activeUse = childUse = activeTarget.RetainUse()
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete);
            activeUse.EnsureActive();
            if (activeChild.MigrationId != prepared.MigrationId || activeChild.Purpose != ManagedSpaceMaintenancePurpose.Relocate
                || activeUse.MigrationId != prepared.MigrationId || activeTarget.MigrationId != prepared.MigrationId
                || activeTarget.SpaceId != prepared.SpaceId || !SameContext(activeChild.SourceContext, prepared.SourceContext)
                || !SameContext(activeTarget.SourceContext, prepared.SourceContext)
                || !SameContext(activeTarget.TargetContext, prepared.TargetContext))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            phase = ManagedSpaceMigrationRecoveryPhase.ValidateTarget;
            await rebinder.ValidateAsync(activeUse, activeTarget, new(new HashSet<string>(StringComparer.Ordinal)), token);
            phase = ManagedSpaceMigrationRecoveryPhase.CopyFiles;
            ManagedSpaceRelocationCopyResult copied = (await activeChild.CopyAndVerifyFilesAsync(token)).Validate();
            foreach (string path in copied.KnownOwnedPaths) knownPaths.Add(path);
            activeUse.EnsureActive();
            phase = ManagedSpaceMigrationRecoveryPhase.RebindDatabase;
            UserDataRelocationDatabaseRebindResult rebound = await rebinder.RebindAsync(activeUse, activeTarget,
                new(copied.AvailableOriginalIdentities), token);
            if (rebound is null) throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            // Source evidence came from the live parent verifier. Target evidence
            // comes from this actual rebind, never an assumed source==target hash.
            var baseline = new ManagedSpaceRelocationDatabaseFacts(prepared.SourceDatabaseLength!.Value,
                prepared.SourceDatabaseSha256!, rebound.TargetDatabaseLength, rebound.TargetDatabaseSha256,
                rebound.AppliedMigrations).Validate();
            AudioRelocationTargetBindingResult audio = await audioBinder.RebindIfPresentAsync(activeUse, activeTarget, token);
            if (audio is null || audio.State is not (AudioRelocationTargetBindingState.NoState
                or AudioRelocationTargetBindingState.Rebound or AudioRelocationTargetBindingState.AlreadyBound))
                throw new StageFailure(ManagedSpaceMigrationErrorCode.AudioBindingUnconfirmed);
            phase = ManagedSpaceMigrationRecoveryPhase.VerifyTarget;
            ManagedSpaceRelocationDatabaseFacts finalDatabase =
                (await snapshotter.ObserveFinalAsync(activeUse, activeTarget, baseline, token)).Validate();
            if (finalDatabase.SourceDatabaseLength != prepared.SourceDatabaseLength
                || !Hash(finalDatabase.SourceDatabaseSha256, prepared.SourceDatabaseSha256)
                || !finalDatabase.AppliedMigrations.SequenceEqual(prepared.AppliedMigrations, StringComparer.Ordinal))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            phase = ManagedSpaceMigrationRecoveryPhase.ReleaseTarget;
            IManagedSpaceMaintenanceUse closedUse = activeUse; childUse = null;
            await closedUse.DisposeAsync();
            IManagedSpaceRelocationTarget closedTarget = activeTarget; childTarget = null;
            await closedTarget.DisposeAsync();
            ObserveChild();
            phase = ManagedSpaceMigrationRecoveryPhase.VerifyTarget;
            childReview = await activeChild.CreateReviewAsync(finalDatabase, token)
                ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            ManagedSpaceRelocationRecoveryFacts complete = (await parent.RevalidateAsync(token)).Validate();
            RequireFacts(complete, new(request.MigrationId, request.MaintenanceEpoch, request.RegistrySha256));
            RequireIdentity(prepared, complete);
            RequireTarget(complete);
            RequireTarget(complete with { TransferFacts = childReview });
            if (complete.Ownership != ManagedSpaceMaintenanceOwnership.Old
                || complete.Checkpoint != ManagedSpaceRelocationCheckpoint.Reviewed
                || !SameContext(prepared.SourceContext, complete.SourceContext)
                || !SameContext(prepared.TargetContext, complete.TargetContext)
                || !Hash(complete.InventorySha256, copied.InventorySha256)
                || complete.SourceDatabaseLength != finalDatabase.SourceDatabaseLength
                || !Hash(complete.SourceDatabaseSha256, finalDatabase.SourceDatabaseSha256)
                || complete.TargetDatabaseLength != finalDatabase.TargetDatabaseLength
                || !Hash(complete.TargetDatabaseSha256, finalDatabase.TargetDatabaseSha256)
                || !complete.AppliedMigrations.SequenceEqual(finalDatabase.AppliedMigrations, StringComparer.Ordinal))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            facts = complete;
            phase = ManagedSpaceMigrationRecoveryPhase.Revalidate;
            await VerifyCheckpointAsync(complete, token);
            return complete;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (request is null || confirm is null) throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.InvalidRequest);
            ManagedSpaceRecoverySelector selector;
            try { selector = new(request.MigrationId, request.MaintenanceEpoch, request.RegistrySha256); }
            catch (ArgumentException error) { throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.InvalidRequest, error); }
            _host.EnsureRecoveryLifetimeActive();
            recovery = _factory.Create(selector) ?? throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.AdmissionUnconfirmed);
            phase = ManagedSpaceMigrationRecoveryPhase.AdmitRecovery;
            facts = (await recovery.BeginAsync(token)).Validate();
            RequireFacts(facts, selector);
            knownNew = facts.Ownership == ManagedSpaceMaintenanceOwnership.New;
            Observe();
            phase = ManagedSpaceMigrationRecoveryPhase.Revalidate;
            ManagedSpaceRelocationRecoveryFacts admitted = facts;
            facts = (await recovery.RevalidateAsync(token)).Validate();
            RequireFacts(facts, selector);
            RequireIdentity(admitted, facts);
            Observe();

            // Only the real cap can mint database access. An early Old
            // checkpoint may have no DB artifact yet; do not fabricate one.
            await VerifyCheckpointAsync(facts, token);

            phase = ManagedSpaceMigrationRecoveryPhase.Review;
            review = ToReview(facts);
            _host.EnsureRecoveryLifetimeActive();
            ManagedSpaceMigrationRecoveryDecision decision = await confirm(review, token);
            token.ThrowIfCancellationRequested();
            _host.EnsureRecoveryLifetimeActive();
            if (!Enum.IsDefined(decision) || decision == ManagedSpaceMigrationRecoveryDecision.Unknown
                || facts.Ownership == ManagedSpaceMaintenanceOwnership.New && decision == ManagedSpaceMigrationRecoveryDecision.ReopenSource)
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.DecisionInvalid);
            bool prepareTarget = decision == ManagedSpaceMigrationRecoveryDecision.ResumeTarget
                && facts.Ownership == ManagedSpaceMaintenanceOwnership.Old
                && facts.Checkpoint is (ManagedSpaceRelocationCheckpoint.SourceDrained
                    or ManagedSpaceRelocationCheckpoint.TargetCreated or ManagedSpaceRelocationCheckpoint.SnapshotFixed);
            if (decision == ManagedSpaceMigrationRecoveryDecision.ResumeTarget && !prepareTarget)
                RequireTarget(facts);

            ManagedSpaceRelocationRecoveryFacts reviewed = facts;
            facts = (await recovery.ReobserveOwnershipAsync(reviewed, token)).Validate();
            RequireFacts(facts, selector);
            RequireSameReview(reviewed, facts);
            Observe();
            if (prepareTarget)
            {
                facts = await PrepareTargetAsync(facts);
                // The first prompt selected a continuation. Only this second,
                // complete copy/database binding can authorize publication.
                phase = ManagedSpaceMigrationRecoveryPhase.ReviewTarget;
                review = ToReview(facts);
                _host.EnsureRecoveryLifetimeActive();
                decision = await confirm(review, token);
                token.ThrowIfCancellationRequested();
                _host.EnsureRecoveryLifetimeActive();
                if (decision is not (ManagedSpaceMigrationRecoveryDecision.ResumeTarget
                    or ManagedSpaceMigrationRecoveryDecision.ReopenSource))
                    throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.DecisionInvalid);
                reviewed = facts;
                facts = (await recovery.ReobserveOwnershipAsync(reviewed, token)).Validate();
                RequireFacts(facts, selector);
                RequireSameReview(reviewed, facts);
                Observe();
            }
            ManagedSpaceOwnershipTransferReceipt resumed;
            actionStarted = true;
            if (facts.Ownership == ManagedSpaceMaintenanceOwnership.Old)
            {
                phase = ManagedSpaceMigrationRecoveryPhase.ResumeOld;
                selectedOwner = decision == ManagedSpaceMigrationRecoveryDecision.ReopenSource
                    ? ManagedSpaceMaintenanceOwnership.Old : ManagedSpaceMaintenanceOwnership.New;
                if (child is not null && selectedOwner == ManagedSpaceMaintenanceOwnership.New)
                {
                    if (childReview is null) throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
                    phase = ManagedSpaceMigrationRecoveryPhase.PublishOwnership;
                    resumed = (await child.PublishOwnershipAsync(childReview, token)).Validate();
                    ObserveChild();
                }
                else
                {
                    // A final explicit source choice closes only child work;
                    // the parent still owns the actual abort/source admission.
                    if (child is not null)
                    {
                        phase = ManagedSpaceMigrationRecoveryPhase.ReleaseTarget;
                        await CloseChildAsync();
                        phase = ManagedSpaceMigrationRecoveryPhase.ResumeOld;
                    }
                    resumed = (await recovery.ResumeOldAsync(facts,
                        selectedOwner == ManagedSpaceMaintenanceOwnership.Old
                            ? ManagedSpaceRecoveryOldAction.ReopenSource : ManagedSpaceRecoveryOldAction.ResumeTarget, token)).Validate();
                }
            }
            else
            {
                phase = ManagedSpaceMigrationRecoveryPhase.ResumeNew;
                selectedOwner = ManagedSpaceMaintenanceOwnership.New;
                resumed = (await recovery.ResumeNewAsync(facts, CancellationToken.None)).Validate();
            }
            foreach (string path in resumed.KnownOwnedPaths) knownPaths.Add(path);
            if (resumed.Ownership == ManagedSpaceMaintenanceOwnership.New) knownNew = true;
            actionCommitted = resumed.Ownership == selectedOwner;
            Observe();
            if (!actionCommitted || receipt.Migration.Ownership != selectedOwner)
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.OwnershipUnconfirmed);
            if (child is not null)
            {
                phase = ManagedSpaceMigrationRecoveryPhase.ReleaseTarget;
                await CloseChildAsync();
            }

            // The explicit Old abort/reopen or New continuation has committed.
            // Do not abandon its activation because an old prompt was cancelled.
            ManagedSpaceRelocationRecoveryFacts beforeResume = facts;
            facts = (await recovery.RevalidateAsync(CancellationToken.None)).Validate();
            RequireFacts(facts, selector);
            RequireIdentity(beforeResume, facts);
            if (beforeResume.InventorySha256 is not null && !Hash(beforeResume.InventorySha256, facts.InventorySha256)
                || beforeResume.RequiresOwnedSourceSnapshot
                    && (beforeResume.SourceDatabaseLength != facts.SourceDatabaseLength
                        || !Hash(beforeResume.SourceDatabaseSha256, facts.SourceDatabaseSha256))
                || beforeResume.AppliedMigrations.Count > 0
                    && !beforeResume.AppliedMigrations.SequenceEqual(facts.AppliedMigrations, StringComparer.Ordinal)
                || selectedOwner == ManagedSpaceMaintenanceOwnership.New
                    && (beforeResume.TargetDatabaseLength != facts.TargetDatabaseLength
                        || !Hash(beforeResume.TargetDatabaseSha256, facts.TargetDatabaseSha256)))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            if (facts.Ownership != selectedOwner || !SameContext(beforeResume.SourceContext, facts.SourceContext)
                || selectedOwner == ManagedSpaceMaintenanceOwnership.New && !SameContext(beforeResume.TargetContext, facts.TargetContext))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.OwnershipUnconfirmed);
            if (selectedOwner == ManagedSpaceMaintenanceOwnership.Old && facts.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                || selectedOwner == ManagedSpaceMaintenanceOwnership.New && facts.Checkpoint is not
                    (ManagedSpaceRelocationCheckpoint.OwnershipTransferred or ManagedSpaceRelocationCheckpoint.Activated or ManagedSpaceRelocationCheckpoint.Finalized))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
            // Reopening early Old advances to Aborted and creates newly
            // required source evidence. Verify that real artifact before any
            // writer is minted; metadata appearing in a receipt is not proof.
            phase = ManagedSpaceMigrationRecoveryPhase.Revalidate;
            await VerifyCheckpointAsync(facts, CancellationToken.None);
            phase = ManagedSpaceMigrationRecoveryPhase.CreateWriter;
            ownerWriter = await recovery.CreateCurrentOwnerWriterLeaseAsync(facts, CancellationToken.None);
            SpaceContext? expected = selectedOwner == ManagedSpaceMaintenanceOwnership.Old ? facts.SourceContext : facts.TargetContext;
            if (ownerWriter is null || expected is null || !SameContext(ownerWriter.Context, expected)
                || ownerWriter.Reference.SpaceId != facts.SpaceId || !Equals(ownerWriter.Reference.RootIdentity, expected.DataRoot.Identity))
                throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.OwnershipUnconfirmed);
            _host.EnsureRecoveryLifetimeActive();
            phase = ManagedSpaceMigrationRecoveryPhase.Activate;
            activationAttempted = true;
            if (selectedOwner == ManagedSpaceMaintenanceOwnership.Old)
                await _host.ActivateRecoveredSourceAsync(ownerWriter, CancellationToken.None);
            else await _host.ActivateRecoveredTargetAsync(ownerWriter, CancellationToken.None);
            activationReady = true;
            phase = ManagedSpaceMigrationRecoveryPhase.ConfirmActivation;
            await recovery.ConfirmActivatedAsync(ownerWriter, CancellationToken.None);
            Observe();
            phase = ManagedSpaceMigrationRecoveryPhase.Finalize;
            await recovery.CompleteAsync(CancellationToken.None);
            Observe();
        }
        catch (Exception error)
        {
            primary = error;
            if (activationAttempted && phase == ManagedSpaceMigrationRecoveryPhase.Activate
                && error is ManagedSpaceMigrationHostReadyException ready)
            {
                hostReadyFailure = ready;
                primary = ready.PrimaryFailure;
                cleanup.AddRange(ready.CleanupFailures);
                activationReady = ReferenceEquals(ready.ReadyLease, ownerWriter);
                activationUnknown = !activationReady;
                receipt = selectedOwner == ManagedSpaceMaintenanceOwnership.Old
                    ? receipt with { SourceActivated = activationReady ? true : null }
                    : receipt with { Migration = receipt.Migration with { TargetActivated = activationReady ? true : null } };
            }
            fromBody = phase is not (ManagedSpaceMigrationRecoveryPhase.ReleaseRecovery or ManagedSpaceMigrationRecoveryPhase.ReleaseTarget);
        }
        finally
        {
            if (recovery is not null) ObserveCleanup();
            if (activationAttempted && !activationReady && !activationUnknown && recovery is not null && ownerWriter is not null)
            {
                try
                {
                    await _host.CloseUnconfirmedRecoveredHostAsync(selectedOwner, CancellationToken.None);
                    await recovery.ConfirmUnactivatedHostClosedAsync(ownerWriter, CancellationToken.None);
                }
                catch (Exception error) { cleanup.Add(error); }
            }
            if (use is not null) { try { await use.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); } }
            if (data is not null) { try { await data.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); } }
            if (childUse is not null) { try { await childUse.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); } }
            if (childTarget is not null) { try { await childTarget.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); } }
            if (child is not null) { try { await CloseChildAsync(); } catch (Exception error) { cleanup.Add(error); } }
            if (recovery is not null)
            {
                try { await recovery.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
                ObserveCleanup();
            }
        }

        if (primary is null && cleanup.Count > 0)
        {
            primary = cleanup[0]; cleanup.RemoveAt(0); fromBody = false;
            phase = ManagedSpaceMigrationRecoveryPhase.ReleaseRecovery;
        }
        if (primary is not null)
            throw new ManagedSpaceMigrationRecoveryException(Code(primary, fromBody && !actionCommitted && !(actionStarted && knownNew)),
                phase, receipt, primary, cleanup, hostReadyFailure);
        if (review is null || !verified || receipt.CheckpointValidated != true || receipt.RecoveryReleased != true
            || receipt.Migration.JournalFinalized != true || receipt.Migration.SourceHostClosed != true
            || receipt.Migration.Ownership != selectedOwner
            || (selectedOwner == ManagedSpaceMaintenanceOwnership.Old ? receipt.SourceActivated != true : receipt.Migration.TargetActivated != true))
            throw new ManagedSpaceMigrationRecoveryException(ManagedSpaceMigrationRecoveryErrorCode.Incomplete,
                ManagedSpaceMigrationRecoveryPhase.ReleaseRecovery, receipt,
                new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.Incomplete), []);
        return new(selectedOwner == ManagedSpaceMaintenanceOwnership.Old ? ManagedSpaceMigrationRecoveryOutcome.SourceActivated
            : ManagedSpaceMigrationRecoveryOutcome.TargetActivated, review, receipt);
    }

    private static void RequireFacts(ManagedSpaceRelocationRecoveryFacts facts, ManagedSpaceRecoverySelector selector)
    {
        if (facts.MigrationId != selector.MigrationId || facts.SelectedMaintenanceEpoch != selector.MaintenanceEpoch
            || facts.SourceContext is null || facts.SourceContext.SpaceId != facts.SpaceId
            || facts.SourceHostClosed != true || facts.CheckpointValidated != true || facts.PublicationUnknown
            || facts.Blocks.Count > 0
            || facts.RequiresOwnedSourceSnapshot && (facts.InventorySha256 is null || facts.SourceDatabaseLength is null
                || facts.SourceDatabaseSha256 is null || facts.AppliedMigrations.Count == 0)
            || facts.RequiresOwnedTargetDatabase && (facts.TargetContext is null || facts.TargetDatabaseLength is null
                || facts.TargetDatabaseSha256 is null || facts.AppliedMigrations.Count == 0)
            || facts.Ownership is not (ManagedSpaceMaintenanceOwnership.Old or ManagedSpaceMaintenanceOwnership.New)
            || facts.TargetContext is not null && facts.TargetContext.SpaceId != facts.SpaceId)
            throw new ManagedSpaceRelocationRecoveryException(facts.Blocks.FirstOrDefault()?.Code
                ?? ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed, selector, facts, true);
    }

    private static void RequireTarget(ManagedSpaceRelocationRecoveryFacts facts)
    {
        if (facts.SourceContext is null || facts.TargetContext is null || facts.TargetDatabaseLength is null
            || facts.TargetDatabaseSha256 is null || facts.TransferFacts is null)
            throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
        if (facts.TransferFacts.MigrationId != facts.MigrationId || facts.TransferFacts.SpaceId != facts.SpaceId
            || facts.TransferFacts.MaintenanceEpoch != facts.SelectedMaintenanceEpoch
            || !Hash(facts.TransferFacts.SourceDescriptorSha256, facts.SourceContext.DescriptorSha256)
            || !Hash(facts.TransferFacts.TargetDescriptorSha256, facts.TargetContext.DescriptorSha256)
            || !facts.TransferFacts.AppliedMigrations.SequenceEqual(facts.AppliedMigrations, StringComparer.Ordinal)
            || !Equals(facts.TransferFacts.TargetRoot.Identity, facts.TargetContext.DataRoot.Identity)
            || !Equals(facts.TransferFacts.SourceRoot.Identity, facts.SourceContext!.DataRoot.Identity)
            || !Hash(facts.TransferFacts.InventorySha256, facts.InventorySha256)
            || !Hash(facts.TransferFacts.SourceDatabaseSha256, facts.SourceDatabaseSha256)
            || !Hash(facts.TransferFacts.TargetDatabaseSha256, facts.TargetDatabaseSha256)
            || facts.TransferFacts.RegistryGeneration != facts.RegistryGeneration
            || !Hash(facts.TransferFacts.RegistryRawSha256, facts.RegistryRawSha256)
            || facts.TransferFacts.SourceDatabaseLength != facts.SourceDatabaseLength
            || facts.TransferFacts.TargetDatabaseLength != facts.TargetDatabaseLength)
            throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
    }

    private static void RequireDatabase(UserDataRelocationRecoveryDatabaseEvidence evidence, ManagedSpaceRelocationRecoveryFacts facts)
    {
        if (evidence is null
            || facts.RequiresOwnedSourceSnapshot && (evidence.SourceSnapshotLength != facts.SourceDatabaseLength
                || !Hash(evidence.SourceSnapshotSha256, facts.SourceDatabaseSha256))
            || !facts.RequiresOwnedSourceSnapshot && (evidence.SourceSnapshotLength is not null || evidence.SourceSnapshotSha256 is not null)
            || facts.RequiresOwnedTargetDatabase && (evidence.TargetDatabaseLength != facts.TargetDatabaseLength
                || !Hash(evidence.TargetDatabaseSha256, facts.TargetDatabaseSha256))
            || !facts.RequiresOwnedTargetDatabase && (evidence.TargetDatabaseLength is not null || evidence.TargetDatabaseSha256 is not null)
            || !evidence.AppliedMigrations.SequenceEqual(facts.AppliedMigrations, StringComparer.Ordinal))
            throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
    }

    private static void RequireIdentity(ManagedSpaceRelocationRecoveryFacts expected, ManagedSpaceRelocationRecoveryFacts actual)
    {
        if (expected.MigrationId != actual.MigrationId || expected.SpaceId != actual.SpaceId
            || expected.SelectedMaintenanceEpoch != actual.SelectedMaintenanceEpoch || expected.RecoveryEpoch != actual.RecoveryEpoch)
            throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.AdmissionUnconfirmed);
    }

    private static void RequireSameReview(ManagedSpaceRelocationRecoveryFacts expected, ManagedSpaceRelocationRecoveryFacts actual)
    {
        RequireIdentity(expected, actual);
        if (expected.Ownership != actual.Ownership || expected.Checkpoint != actual.Checkpoint
            || expected.RegistryGeneration != actual.RegistryGeneration || !Hash(expected.RegistryRawSha256, actual.RegistryRawSha256)
            || !SameContext(expected.SourceContext, actual.SourceContext) || !SameContext(expected.TargetContext, actual.TargetContext)
            || !Hash(expected.InventorySha256, actual.InventorySha256) || expected.SourceDatabaseLength != actual.SourceDatabaseLength
            || !Hash(expected.SourceDatabaseSha256, actual.SourceDatabaseSha256) || expected.TargetDatabaseLength != actual.TargetDatabaseLength
            || !Hash(expected.TargetDatabaseSha256, actual.TargetDatabaseSha256)
            || !expected.AppliedMigrations.SequenceEqual(actual.AppliedMigrations, StringComparer.Ordinal))
            throw new StageFailure(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed);
    }

    private static ManagedSpaceMigrationRecoveryReview ToReview(ManagedSpaceRelocationRecoveryFacts facts)
    {
        ManagedSpaceMigrationReview? binding = facts.TransferFacts is not { } item ? null : new(item.MigrationId, item.SpaceId,
            item.SourceRoot, item.TargetRoot, item.SourceDescriptorSha256, item.TargetDescriptorSha256, item.RegistryGeneration,
            item.RegistryRawSha256, item.InventorySha256, item.SourceDatabaseLength, item.SourceDatabaseSha256,
            item.TargetDatabaseLength, item.TargetDatabaseSha256, Array.AsReadOnly(item.AppliedMigrations.ToArray()), item.MaintenanceEpoch);
        return new(facts.MigrationId, facts.SourceContext, facts.TargetContext, binding, facts.Ownership,
            facts.Checkpoint.ToString(), facts.RecoveryEpoch, facts.SourceHostClosed, facts.PublicationUnknown);
    }

    private static bool SameContext(SpaceContext? first, SpaceContext? second) => first is null ? second is null
        : second is not null && first.SpaceId == second.SpaceId && Equals(first.DataRoot.Identity, second.DataRoot.Identity)
            && Hash(first.DescriptorSha256, second.DescriptorSha256);
    private static bool Hash(string? first, string? second) => StringComparer.OrdinalIgnoreCase.Equals(first, second);
    private static ManagedSpaceMigrationRecoveryReceipt EmptyReceipt() => new(new(null, null, ManagedSpaceMaintenanceOwnership.Unknown,
        null, null, null, null, null, null, null, null, Array.Empty<string>()), null, null, null, null);

    private static string Code(Exception primary, bool allowCancellation)
    {
        if (primary is StageFailure own) return own.Code;
        if (primary is ManagedSpaceRelocationRecoveryException native) return native.Code;
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        Exception? current = primary;
        while (current is not null && seen.Add(current))
        {
            if (current is OperationCanceledException)
                return allowCancellation ? ManagedSpaceMigrationRecoveryErrorCode.Cancelled : ManagedSpaceMigrationRecoveryErrorCode.Failed;
            if (!SpacesFailureFacts.TryRead(current, out SpacesFailureFacts? facts) || !facts.PrimaryAttributionKnown) break;
            current = facts.PrimaryFailure;
        }
        return ManagedSpaceMigrationRecoveryErrorCode.Failed;
    }

    private sealed class StageFailure(string code, Exception? inner = null) : InvalidOperationException(code, inner)
    {
        public string Code { get; } = code;
    }
}
