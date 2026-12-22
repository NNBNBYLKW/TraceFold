using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    internal AdmittedSoftwarePublicationUse RetainSoftwarePublicationUse(IRootClaimLease managedLease,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (managedLease is not CreatedManagedLease actual || !actual.BelongsTo(this))
            throw new SpaceClaimException("software.publication.genuine_managed_parent_required");
        return actual.RetainSoftwarePublicationUse(cancellationToken);
    }

    internal ValueTask RetryUncertainSoftwarePublicationClosesAsync(IRootClaimLease managedLease, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (managedLease is not CreatedManagedLease actual || !actual.BelongsTo(this))
            throw new SpaceClaimException("software.publication.genuine_managed_parent_required");
        return actual.RetrySoftwarePublicationClosesAsync(token);
    }

    private SoftwarePublicationRole CaptureSoftwarePublicationRole(RootCreation own, SpaceContext context,
        RootIdentity? expectedSoftware, List<IRootIdentityHandle> retained,
        Action<IDisposable, Exception> retainUnknown, CancellationToken token)
    {
        SpaceRegistryFile.Session? locked = null;
        SoftwarePublicationRole? result = null;
        Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration record = RequireRootCreation(locked, own);
            if (record.State != WriterSessionState.Active || record.Phase != WriterRegistrationPhase.Registered
                || record.Roots[0].Purpose != WriterRootPurpose.General || record.Roots[0].IsProspective)
                throw new SpaceClaimException("software.publication.ready_parent_required");
            RootIdentitySnapshot root = Resolve(context.DataRoot.CanonicalPath, retained);
            SpaceContext observed = ReadContext(root);
            if (locked.Document.CatalogState != WriterCatalogState.Initialized || !root.AncestryVerified
                || root.Identity != context.DataRoot.Identity || record.Roots[0].AnchorIdentity != root.Identity
                || observed.SpaceId != context.SpaceId || observed.DescriptorSha256 != context.DescriptorSha256
                || !locked.Document.Ownerships.Any(owner => owner.SpaceId == context.SpaceId
                    && owner.Identity == root.Identity && owner.DescriptorSha256 == observed.DescriptorSha256))
                throw new SpaceClaimException("software.publication.parent_identity_changed");
            SpaceCreationIntent.RequireReady(observed);
            RootIdentitySnapshot software = Resolve(Path.Combine(root.CanonicalPath, SpaceDescriptorContract.SoftwareDirectory), retained);
            RequireRegularLibraryPath(software.CanonicalPath); // Physical/non-reparse check only; no Library grant is borrowed.
            RequireDirectCreatedParent(software, root.Identity, retained);
            if (!software.AncestryVerified
                || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(software.CanonicalPath), SpaceDescriptorContract.SoftwareDirectory)
                || expectedSoftware is not null && software.Identity != expectedSoftware)
                throw new SpaceClaimException("software.publication.software_role_changed");
            token.ThrowIfCancellationRequested();
            result = new(root, software);
        }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        if (locked is not null) CloseSoftwareValidationResource(locked, cleanup, retainUnknown);
        ThrowOwnedOperationFailures(primary, cleanup, "software.publication.capture_failed", SpacesFailurePhase.OperationReservation);
        return result ?? throw new SpaceClaimException("software.publication.role_unknown");
    }

    private SoftwarePublicationSource ValidateSoftwarePublicationSource(RootCreation own, SpaceContext context,
        CreatedWorkRoot source, Action<IDisposable, Exception> retainUnknown, CancellationToken token)
    {
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        SoftwarePublicationSource? result = null;
        Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration owner = RequireRootCreation(locked, own);
            WriterRootRegistration? reference = owner.Roots.SingleOrDefault(root => root.OperationId == source.OperationId
                && root.Purpose == WriterRootPurpose.ManagedTemporaryWork);
            if (reference is null || reference.IsProspective || reference.AnchorIdentity != source.Root.Identity)
                throw new SpaceClaimException("software.publication.source_claim_changed");
            RootIdentitySnapshot actual = Resolve(source.Root.CanonicalPath, temporary);
            if (actual.Identity != source.Root.Identity) throw new SpaceClaimException("software.publication.source_root_changed");
            ValidateManagedWorkRoot(reference, WriterRootReservation.Existing(actual)
                .WithOperationPurpose(reference.Purpose, reference.OperationId), context, temporary);
            result = new(source.OperationId, actual);
        }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle guard in temporary) CloseSoftwareValidationResource(guard, cleanup, retainUnknown);
        if (locked is not null) CloseSoftwareValidationResource(locked, cleanup, retainUnknown);
        ThrowOwnedOperationFailures(primary, cleanup, "software.publication.source_validation_failed");
        return result ?? throw new SpaceClaimException("software.publication.source_unknown");
    }

    private static void CloseSoftwareValidationResource(IDisposable actualResource, List<Exception> failures,
        Action<IDisposable, Exception> retainUnknown)
    {
        try
        {
            actualResource.Dispose();
            if (actualResource is ISoftwarePublicationCloseAcknowledgement { SoftwarePublicationCloseConfirmed: false })
                throw new SpaceClaimException("software.publication.validation_close_unconfirmed");
        }
        catch (Exception original)
        {
            failures.Add(original);
            try { retainUnknown(actualResource, original); }
            catch (Exception notification) { failures.Add(notification); }
        }
    }

    private sealed partial class CreatedManagedLease
    {
        private readonly Dictionary<Guid, AdmittedSoftwarePublicationUse> _softwarePublicationUses = [];

        internal AdmittedSoftwarePublicationUse RetainSoftwarePublicationUse(CancellationToken token)
        {
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_ended || !_completed || _operationFaulted || _relocationSealed || _lifecycleClosing || !_own.File.CanRead)
                    throw new SpaceClaimException("software.publication.ready_live_parent_required");
                if (_activeOperations == int.MaxValue) throw new SpaceClaimException("software.publication.use_capacity");
                Guid id = Guid.NewGuid();
                if (_lifecyclePins.Contains(id)) throw new SpaceClaimException("software.publication.id_collision");
                AdmittedSoftwarePublicationUse? use = null;
                use = new(id, _own.Reference, _coordinator._resolver,
                    (expected, guards, retainUnknown, cancellation) =>
                    {
                        lock (_sync)
                        {
                            if (_ended || !_completed || _operationFaulted || _relocationSealed || !_own.File.CanRead
                                || !_lifecyclePins.Contains(id) || !_softwarePublicationUses.TryGetValue(id, out var held)
                                || !ReferenceEquals(held, use))
                                throw new SpaceClaimException("software.publication.parent_not_live");
                            return _coordinator.CaptureSoftwarePublicationRole(_own, Context, expected, guards, retainUnknown, cancellation);
                        }
                    },
                    (operation, retainUnknown, cancellation) =>
                    {
                        lock (_sync)
                        {
                            if (_ended || !_completed || _operationFaulted || _relocationSealed || !_own.File.CanRead
                                || !_lifecyclePins.Contains(id) || !_softwarePublicationUses.TryGetValue(id, out var held)
                                || !ReferenceEquals(held, use) || operation is not OperationUse actual)
                                throw new SpaceClaimException("software.publication.same_parent_temporary_source_required");
                            return _coordinator.ValidateSoftwarePublicationSource(_own, Context,
                                actual.RequireSoftwareSource(this), retainUnknown, cancellation);
                        }
                    },
                    () =>
                    {
                        lock (_sync)
                        {
                            if (_lifecyclePins.Remove(id)) _activeOperations--;
                            _softwarePublicationUses.Remove(id);
                            if (_lifecyclePins.Count == 0) _lifecycleDrained.TrySetResult();
                        }
                    },
                    failure =>
                    {
                        lock (_sync) if (_lifecyclePins.Contains(id)) _lifecycleDrained.TrySetException(
                            new SpaceClaimException("software.publication.close_unknown", failure));
                    });
                if (_lifecyclePins.Count == 0) _lifecycleDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _lifecyclePins.Add(id); _activeOperations++;
                _softwarePublicationUses.Add(id, use);
                try { use.Initialize(token); return use; }
                catch (Exception primary)
                {
                    try { use.CloseFailedInitialization(); }
                    catch (Exception cleanup) { throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary,
                        [cleanup], SpacesFailurePhase.OperationReservation, "software.publication.capture_close_unknown")); }
                    throw;
                }
            }
        }

        internal async ValueTask RetrySoftwarePublicationClosesAsync(CancellationToken token)
        {
            AdmittedSoftwarePublicationUse[] pending;
            lock (_sync) pending = _softwarePublicationUses.Values.Where(use => use.CloseFailed).ToArray();
            var failures = new List<Exception>();
            foreach (AdmittedSoftwarePublicationUse use in pending)
            {
                token.ThrowIfCancellationRequested();
                try { await use.RetryCloseAsync(token).ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
            }
            ThrowOwnedOperationFailures(null, failures, "software.publication.retry_close_unknown", SpacesFailurePhase.SessionRelease);
        }
    }
}
