using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Import;

/// <summary>
/// Same-Host orchestration only. All filesystem authority stays in the genuine
/// stager/publisher; all durable transitions stay in the bound SQL store.
/// </summary>
public sealed class SoftwarePackageImportService : ISoftwarePackageImportService, IAsyncDisposable
{
    private readonly ISoftwareImportStore _store;
    private readonly ISoftwarePackageStager _stager;
    private readonly ISoftwareImportPublisher _publisher;
    private readonly IRootClaimLease _lease;
    private readonly SoftwarePreviewLimits _limits;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<SoftwareImportResources> _retained = [];
    private volatile bool _closing;

    public SoftwarePackageImportService(ISoftwareImportStore store, ISoftwarePackageStager stager,
        ISoftwareImportPublisher publisher, IRootClaimLease managedLease, SoftwarePreviewLimits? limits = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _stager = stager ?? throw new ArgumentNullException(nameof(stager));
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _lease = managedLease ?? throw new ArgumentNullException(nameof(managedLease));
        _limits = (limits ?? new()) with { };
        _limits.Validate(); // Pure values; do not inspect Context/Reference or acquire resources here.
    }

    public async Task<SoftwareImportReceipt?> GetImportAsync(Guid importOperationId, CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty) throw Invalid();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var resources = new SoftwareImportResources();
            Exception? primary = null;
            SoftwareImportReceipt? result = null;
            try
            {
                if (_closing) throw Invalid();
                resources.Session = await _publisher.AcquireAsync(_lease, resources.Children, cancellationToken) ?? throw Contract();
                resources.Session.EnsureActive();
                result = await resources.RunAsync(() => _store.GetImportAsync(importOperationId, cancellationToken));
                resources.Session.EnsureActive();
            }
            catch (Exception error)
            {
                primary = error;
                resources.RetainPrimary(error);
            }
            var cleanup = new List<Exception>();
            cleanup.AddRange(PrimaryCleanupFailures(primary));
            bool closeUnknown = false;
            try { await resources.DisposeAsync(); }
            catch (Exception error) { cleanup.Add(error); _retained.Add(resources); closeUnknown = true; }
            if (primary is not null || cleanup.Count != 0)
            {
                var failure = new SoftwareImportException(PrimaryCancelled(primary) ? SoftwareImportCode.Cancelled
                        : primary is null ? SoftwareImportCode.CleanupUnknown
                        : PrimaryChain(primary).OfType<SoftwareImportException>().FirstOrDefault()?.Code ?? SoftwareImportCode.Failed,
                    primary is null ? SoftwareImportPhase.Cleanup : SoftwareImportPhase.ReadOperation,
                    SoftwareImportCommitKnowledge.NotAttempted,
                    primary, result, cleanup, closeUnknown ? this : null);
                resources.Failure ??= failure;
                throw failure;
            }
            return result;
        }
        finally { _gate.Release(); }
    }

    public async Task<SoftwareImportReceipt> ImportAsync(SoftwarePackageImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken);
        try { return await ImportCoreAsync(request, cancellationToken); }
        finally { _gate.Release(); }
    }

    private async Task<SoftwareImportReceipt> ImportCoreAsync(SoftwarePackageImportRequest request,
        CancellationToken cancellationToken)
    {
        SoftwareImportPhase phase = SoftwareImportPhase.ReadOperation;
        SoftwareImportCommitKnowledge knowledge = SoftwareImportCommitKnowledge.NotAttempted;
        SoftwareImportReceipt? observed = null;
        SoftwareImportReceipt? committed = null;
        ISoftwareStagedPackage? staged = null;
        bool publishEntered = false;
        bool associationAttempted = false;
        Exception? primary = null;
        var cleanup = new List<Exception>();
        SoftwareImportIntent? intent = null;
        var resources = new SoftwareImportResources();
        try
        {
            if (_closing || _retained.Count != 0) throw new SoftwareImportException(SoftwareImportCode.RecoveryRequired,
                phase, knowledge);
            // Pure validation before IO. The candidate is not the actual persisted ID.
            intent = SoftwareImportIntent.Create(request, Guid.NewGuid(), _limits);
            phase = SoftwareImportPhase.AcquireUse;
            resources.Session = await _publisher.AcquireAsync(_lease, resources.Children, cancellationToken) ?? throw Contract();
            resources.Session.EnsureActive();
            phase = SoftwareImportPhase.ReadOperation;
            observed = await resources.RunAsync(() => _store.GetImportAsync(request.ImportOperationId, cancellationToken));
            resources.Session.EnsureActive();
            if (observed is not null)
            {
                RequireReceipt(observed, intent);
                if (observed.State == SoftwareImportState.Committed) committed = observed;
                else if (observed.State != SoftwareImportState.Prepared) throw new SoftwareImportException(
                    SoftwareImportCode.RecoveryRequired, phase, SoftwareImportCommitKnowledge.Confirmed, operation: observed);
            }
            if (committed is null)
            {
            cancellationToken.ThrowIfCancellationRequested();
            phase = SoftwareImportPhase.Prepare;
            knowledge = SoftwareImportCommitKnowledge.Unknown;
            PreparedImportReceipt prepared = await resources.RunAsync(() => _store.PrepareImportAsync(intent, cancellationToken));
            RequireReceipt(prepared.Operation, intent);
            if (prepared.Intent is null || prepared.Intent.Fingerprint != intent.Fingerprint
                || prepared.Intent.ImportOperationId != intent.ImportOperationId) throw Contract();
            observed = prepared.Operation;
            RequireConfirmed(prepared.CommitKnowledge);
            knowledge = SoftwareImportCommitKnowledge.Confirmed;
            resources.Session.EnsureActive();
            if (observed.State == SoftwareImportState.Committed) committed = observed;
            else
            {
            if (observed.State != SoftwareImportState.Prepared) throw new SoftwareImportException(
                SoftwareImportCode.RecoveryRequired, phase, knowledge, operation: observed);
            Guid actualPackageId = observed.PackageId;

            phase = SoftwareImportPhase.Stage;
            // This overload is mandatory. The legacy no-callback wrapper is never an import path.
            staged = await resources.RunAsync(() => _stager.StageManagedAsync(_lease, intent.Source, intent.Limits,
                async (association, actualStage, token) =>
                {
                    phase = SoftwareImportPhase.AssociateStaging;
                    resources.AttachStage(actualStage);
                    resources.Session!.EnsureActive();
                    RequireAssociation(association, intent);
                    knowledge = SoftwareImportCommitKnowledge.Unknown;
                    associationAttempted = true;
                    StagingAssociationReceipt ack = await resources.RunAsync(() => _store.RecordStagingAssociationAsync(intent.ImportOperationId,
                        association, token));
                    RequireReceipt(ack.Operation, intent, actualPackageId);
                    if (ack.Operation.State != SoftwareImportState.StagingAssociated
                        || !SameAssociation(ack.Operation.Staging, association)) throw Contract();
                    observed = ack.Operation;
                    RequireConfirmed(ack.CommitKnowledge);
                    knowledge = SoftwareImportCommitKnowledge.Confirmed;
                    phase = SoftwareImportPhase.Stage;
                }, cancellationToken).AsTask());
            if (observed?.State != SoftwareImportState.StagingAssociated || observed.Staging is null
                || staged is null || staged.OperationId != observed.Staging.OperationId
                || !resources.IsSameStage(staged)
                || staged.PayloadIdentity != observed.Staging.PayloadIdentity || staged.OperationReleased
                || staged.Payload.PayloadSha256 != intent.Payload.PayloadSha256) throw Contract();
            phase = SoftwareImportPhase.Publish;
            publishEntered = true;
            resources.Session!.EnsureActive();
            SoftwareImportReceipt published = await resources.RunAsync(() => resources.Session.PublishAsync(staged,
                async (target, token) =>
                {
                    phase = SoftwareImportPhase.BindPublicationTarget;
                    resources.Session.EnsureActive();
                    RequireTarget(target, observed!.Staging!, intent);
                    knowledge = SoftwareImportCommitKnowledge.Unknown;
                    PublicationTargetReceipt ack = await resources.RunAsync(() => _store.RecordPublicationTargetAsync(intent.ImportOperationId, target, token));
                    RequireReceipt(ack.Operation, intent, actualPackageId);
                    if (ack.Operation.State != SoftwareImportState.PublicationTargetBound
                        || ack.Operation.PublicationTarget != target
                        || !SameAssociation(ack.Operation.Staging, observed!.Staging!)) throw Contract();
                    observed = ack.Operation;
                    RequireConfirmed(ack.CommitKnowledge);
                    knowledge = SoftwareImportCommitKnowledge.Confirmed;
                    phase = SoftwareImportPhase.Publish;
                },
                async (binding, token) =>
                {
                    phase = SoftwareImportPhase.Commit;
                    resources.Session.EnsureActive();
                    if (observed!.State != SoftwareImportState.PublicationTargetBound
                        || binding.Target != observed.PublicationTarget
                        || binding.ObservedTargetPayloadIdentity != binding.Target.ExpectedPayloadIdentity
                        || binding.ObservedPayloadRelativePath != binding.Target.PlannedPayloadRelativePath) throw Contract();
                    knowledge = SoftwareImportCommitKnowledge.Unknown;
                    SoftwareImportReceipt ack = await resources.RunAsync(() => _store.CommitPublishedAsync(intent.ImportOperationId, binding, token));
                    RequireReceipt(ack, intent, actualPackageId);
                    if (ack.State != SoftwareImportState.Committed || ack.Published != binding) throw Contract();
                    committed = ack; observed = ack;
                    knowledge = SoftwareImportCommitKnowledge.Confirmed;
                    return ack;
                }, cancellationToken).AsTask());
            // The publisher cannot fabricate a result without the actual DB callback.
            if (committed is null || published != committed) throw Contract();
            }
            }
        }
        catch (Exception error)
        {
            primary = error;
            foreach (SoftwareImportException typed in PrimaryChain(error).OfType<SoftwareImportException>())
            {
                if (typed.CommitKnowledge == SoftwareImportCommitKnowledge.Confirmed
                    && typed.Operation is { State: SoftwareImportState.Committed } receipt
                    && intent is not null && receipt.ImportOperationId == intent.ImportOperationId
                    && receipt.IntentFingerprint == intent.Fingerprint)
                {
                    try { RequireReceipt(receipt, intent, observed?.PackageId); committed ??= receipt; observed = committed; }
                    catch (SoftwareImportException receiptError) { cleanup.Add(receiptError); }
                }
            }
        }

            resources.RetainPrimary(primary);
            if (primary is not null && (publishEntered || (associationAttempted
                && knowledge == SoftwareImportCommitKnowledge.Unknown)))
            {
                    // A durable association or move may exist despite lost acknowledgement.
                    // The import callback overload returns the same unclosed stage
                    // on unconfirmed callback failure; retain that exact chain.
                _retained.Add(resources);
            }
            else
            {
                if (primary is null) phase = SoftwareImportPhase.Cleanup;
                try { await resources.DisposeAsync(); }
                catch (Exception error) { cleanup.Add(error); _retained.Add(resources); }
            }
            if (primary is not null || cleanup.Count != 0)
            {
                cleanup.InsertRange(0, PrimaryCleanupFailures(primary));
                string code = PrimaryCancelled(primary) ? SoftwareImportCode.Cancelled
                    : PrimaryChain(primary).OfType<SoftwareImportException>().FirstOrDefault() is { } typed ? typed.Code
                    : primary is null ? SoftwareImportCode.CleanupUnknown : SoftwareImportCode.Failed;
                var failure = new SoftwareImportException(code, phase, committed is null ? knowledge : SoftwareImportCommitKnowledge.Confirmed,
                    primary, committed ?? observed, cleanup, _retained.Count != 0 ? this : null);
                resources.Failure ??= failure;
                throw failure;
            }
            return committed ?? throw Contract();
    }

    public async ValueTask DisposeAsync()
    {
        _closing = true;
        await _gate.WaitAsync();
        try
        {
            var failures = new List<Exception>();
            foreach (SoftwareImportResources resource in _retained.ToArray())
            {
                try { await resource.DisposeAsync(); _retained.Remove(resource); }
                catch (Exception error)
                {
                    SoftwareImportException? first = resource.Failure;
                    failures.Add(new SoftwareImportException(SoftwareImportCode.CleanupUnknown, SoftwareImportPhase.Cleanup,
                        first?.CommitKnowledge ?? SoftwareImportCommitKnowledge.Unknown, first ?? error,
                        first?.Operation, (first?.CleanupFailures ?? []).Concat([error]).ToArray(), this));
                }
            }
            if (failures.Count != 0)
            {
                SoftwareImportException first = failures.OfType<SoftwareImportException>().FirstOrDefault(failure =>
                    failure.CommitKnowledge == SoftwareImportCommitKnowledge.Confirmed
                    && failure.Operation?.State == SoftwareImportState.Committed)
                    ?? (SoftwareImportException)failures[0];
                throw new SoftwareImportException(SoftwareImportCode.CleanupUnknown, SoftwareImportPhase.Cleanup,
                    first.CommitKnowledge, first.InnerException, first.Operation, failures, this);
            }
        }
        finally { _gate.Release(); }
    }

    private static void RequireConfirmed(SoftwareImportCommitKnowledge knowledge)
    {
        if (knowledge != SoftwareImportCommitKnowledge.Confirmed) throw new SoftwareImportException(
            SoftwareImportCode.RecoveryRequired, SoftwareImportPhase.Prepare, knowledge);
    }

    private static bool PrimaryCancelled(Exception? error)
    {
        // Only unwrap a typed receipt's PRIMARY, never its cleanup exceptions or a token flag.
        return PrimaryChain(error).LastOrDefault() is OperationCanceledException;
    }

    private static IEnumerable<Exception> PrimaryChain(Exception? error)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        while (error is not null && seen.Add(error))
        {
            yield return error;
            error = error is SoftwareImportException or SoftwareStagingException ? error.InnerException : null;
        }
    }

    private static IEnumerable<Exception> PrimaryCleanupFailures(Exception? primary) => PrimaryChain(primary).SelectMany(error => error switch
    {
        SoftwareImportException import => import.CleanupFailures,
        SoftwareStagingException staging => staging.CleanupFailures,
        _ => Array.Empty<Exception>(),
    });

    private static void RequireReceipt(SoftwareImportReceipt receipt, SoftwareImportIntent intent, Guid? packageId = null)
    {
        if (receipt is null || receipt.ImportOperationId != intent.ImportOperationId || receipt.PackageId == Guid.Empty
            || receipt.IntentFingerprint != intent.Fingerprint || !Enum.IsDefined(receipt.State)) throw Conflict();
        if (packageId.HasValue && receipt.PackageId != packageId.Value) throw Contract();
        if (receipt.State == SoftwareImportState.Committed && (receipt.Package is not { } package
            || package.PackageId != receipt.PackageId || package.ImportOperationId != intent.ImportOperationId
            || package.PayloadSha256 != intent.Payload.PayloadSha256 || package.MetadataVersion < 0
            || package.LifecycleVersion <= 0 || receipt.Published is not { } published
            || receipt.PublicationTarget is not { } target || receipt.Staging is not { } stage
            || published.Target != target || target.StageOperationId != stage.OperationId
            || target.ExpectedPayloadIdentity != stage.PayloadIdentity
            || published.ObservedTargetPayloadIdentity != target.ExpectedPayloadIdentity
            || published.ObservedPayloadRelativePath != target.PlannedPayloadRelativePath
            || package.PublicationId != target.PublicationId || package.RelativePayloadPath != target.PlannedPayloadRelativePath
            || package.PayloadVersion != target.PayloadVersion || package.TotalFileBytes != intent.Payload.TotalFileBytes
            || package.FileCount != intent.Payload.FileCount || package.DirectoryCount != intent.Payload.DirectoryCount)) throw Contract();
    }

    private static void RequireAssociation(SoftwareStagingAssociation item, SoftwareImportIntent intent)
    {
        if (item is null || item.OperationId == Guid.Empty || item.OperationRoot is null || !item.OperationRoot.AncestryVerified
            || item.PayloadIdentity is null || string.IsNullOrWhiteSpace(item.PayloadPath) || item.Source is null
            || item.Payload is null || item.Source.SourceKind != intent.Source.SourceKind
            || item.Source.SourceFullPath != intent.Source.SourceFullPath || item.Source.InventorySha256 != intent.Source.InventorySha256
            || item.Source.SourceSha256 != intent.Source.SourceSha256 || item.Source.SourceLength != intent.Source.SourceLength
            || item.Payload.PayloadSha256 != intent.Payload.PayloadSha256) throw Contract();
    }

    private static bool SameAssociation(SoftwareStagingAssociation? left, SoftwareStagingAssociation right) => left is not null
        && left.OperationId == right.OperationId && left.OperationRoot.Identity == right.OperationRoot.Identity
        && left.PayloadIdentity == right.PayloadIdentity && left.PayloadPath == right.PayloadPath
        && left.Source.InventorySha256 == right.Source.InventorySha256 && left.Payload.PayloadSha256 == right.Payload.PayloadSha256;

    private static void RequireTarget(SoftwarePublicationTargetBinding target, SoftwareStagingAssociation stage,
        SoftwareImportIntent intent)
    {
        string relative = ".tracefold-software-publication-" + target.PublicationId.ToString("N");
        if (target.PublicationId == Guid.Empty || target.StageOperationId != stage.OperationId
            || target.ObservedContainerIdentity is null || target.ExpectedPayloadIdentity != stage.PayloadIdentity
            || target.ContainerRelativePath != relative || target.PlannedPayloadRelativePath != relative + "/payload"
            || target.PayloadSha256 != intent.Payload.PayloadSha256 || target.PayloadVersion != 1) throw Contract();
    }

    private static SoftwareImportException Invalid() => new(SoftwareImportCode.InvalidRequest,
        SoftwareImportPhase.ReadOperation, SoftwareImportCommitKnowledge.NotAttempted);
    private static SoftwareImportException Contract() => new(SoftwareImportCode.StoreContract,
        SoftwareImportPhase.Commit, SoftwareImportCommitKnowledge.Unknown);
    private static SoftwareImportException Conflict() => new(SoftwareImportCode.OperationConflict,
        SoftwareImportPhase.ReadOperation, SoftwareImportCommitKnowledge.NotAttempted);
}
