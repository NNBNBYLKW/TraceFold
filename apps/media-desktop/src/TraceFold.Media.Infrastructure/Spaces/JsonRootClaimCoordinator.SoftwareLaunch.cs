using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    internal AdmittedSoftwareLaunchUse RetainSoftwareLaunchUse(IRootClaimLease actualManagedLease, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (actualManagedLease is not CreatedManagedLease parent || !parent.BelongsTo(this))
            throw new SpaceClaimException("software.launch.use.genuine_managed_parent_required");
        return parent.RetainSoftwareLaunchUse(token);
    }

    internal bool IsSoftwareLaunchUse(IRootClaimLease actualManagedLease, AdmittedSoftwareLaunchUse use) =>
        actualManagedLease is CreatedManagedLease parent && parent.BelongsTo(this) && parent.IsSoftwareLaunchUse(use);

    private SoftwareLaunchRole CaptureSoftwareLaunchRole(RootCreation own, SpaceContext expected, RootIdentity? expectedSoftware,
        List<IRootIdentityHandle> retained, Action<IDisposable, Exception> retainUnknown, CancellationToken token)
    {
        SpaceRegistryFile.Session? locked = null; SoftwareLaunchRole? result = null; Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested(); locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration owner = RequireRootCreation(locked, own);
            if (locked.Document.CatalogState != WriterCatalogState.Initialized || owner.State != WriterSessionState.Active
                || owner.Phase != WriterRegistrationPhase.Registered || owner.Roots[0].Purpose != WriterRootPurpose.General || owner.Roots[0].IsProspective)
                throw new SpaceClaimException("software.launch.use.ready_general_parent_required");
            RootIdentitySnapshot root = Resolve(expected.DataRoot.CanonicalPath, retained); SpaceContext observed = ReadContext(root);
            if (!root.AncestryVerified || root.Identity != expected.DataRoot.Identity || owner.Roots[0].AnchorIdentity != root.Identity
                || observed.SpaceId != expected.SpaceId || observed.DescriptorSha256 != expected.DescriptorSha256
                || !locked.Document.Ownerships.Any(item => item.SpaceId == expected.SpaceId && item.Identity == root.Identity
                    && item.DescriptorSha256 == observed.DescriptorSha256)) throw new SpaceClaimException("software.launch.use.root_changed");
            SpaceCreationIntent.RequireReady(observed);
            RootIdentitySnapshot software = Resolve(Path.Combine(root.CanonicalPath, SpaceDescriptorContract.SoftwareDirectory), retained);
            RequireRegularLibraryPath(software.CanonicalPath); // Low-level non-reparse predicate, not another role grant.
            RequireDirectCreatedParent(software, root.Identity, retained);
            if (!software.AncestryVerified || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(software.CanonicalPath), SpaceDescriptorContract.SoftwareDirectory)
                || expectedSoftware is not null && software.Identity != expectedSoftware) throw new SpaceClaimException("software.launch.use.software_role_changed");
            result = new(root, software);
        }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        if (locked is not null)
        {
            try { locked.Dispose(); }
            catch (Exception error) { cleanup.Add(error); try { retainUnknown(locked, error); } catch (Exception notification) { cleanup.Add(notification); } }
        }
        ThrowOwnedOperationFailures(primary, cleanup, "software.launch.use.capture_failed");
        return result ?? throw new SpaceClaimException("software.launch.use.capture_unknown");
    }

    private sealed partial class CreatedManagedLease
    {
        private readonly Dictionary<Guid, AdmittedSoftwareLaunchUse> _softwareLaunchUses = [];
        internal bool IsSoftwareLaunchUse(AdmittedSoftwareLaunchUse use)
        {
            lock (_sync) return !_ended && _lifecyclePins.Contains(use.UseId)
                && _softwareLaunchUses.TryGetValue(use.UseId, out var actual) && ReferenceEquals(actual, use);
        }
        internal AdmittedSoftwareLaunchUse RetainSoftwareLaunchUse(CancellationToken token)
        {
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_ended || !_completed || _operationFaulted || _relocationSealed || _lifecycleClosing || !_own.File.CanRead)
                    throw new SpaceClaimException("software.launch.use.ready_live_parent_required");
                if (_activeOperations == int.MaxValue) throw new SpaceClaimException("software.launch.use.capacity");
                Guid id = Guid.NewGuid(); if (_lifecyclePins.Contains(id)) throw new SpaceClaimException("software.launch.use.id_collision");
                AdmittedSoftwareLaunchUse? use = null;
                use = new(id, _own.Reference, Context, _coordinator._resolver, (expectedSoftware, guards, retainUnknown, cancellation) =>
                {
                    lock (_sync)
                    {
                        if (_ended || !_completed || _operationFaulted || _relocationSealed || _lifecycleClosing || !_own.File.CanRead
                            || !_lifecyclePins.Contains(id) || !_softwareLaunchUses.TryGetValue(id, out var held) || !ReferenceEquals(held, use))
                            throw new SpaceClaimException("software.launch.use.parent_not_live");
                        return _coordinator.CaptureSoftwareLaunchRole(_own, Context, expectedSoftware, guards, retainUnknown, cancellation);
                    }
                }, () =>
                {
                    lock (_sync) { if (_lifecyclePins.Remove(id)) _activeOperations--; _softwareLaunchUses.Remove(id); if (_lifecyclePins.Count == 0) _lifecycleDrained.TrySetResult(); }
                }, failure =>
                {
                    lock (_sync) if (_lifecyclePins.Contains(id)) _lifecycleDrained.TrySetException(new SpaceClaimException("software.launch.use.close_unknown", failure));
                });
                if (_lifecyclePins.Count == 0) _lifecycleDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _lifecyclePins.Add(id); _activeOperations++; _softwareLaunchUses.Add(id, use);
                try { use.Initialize(token); return use; }
                catch (Exception primary)
                {
                    try { use.CloseFailedCapture(); }
                    catch (Exception cleanup) { throw new SpacesFailureAggregateException(new(primary, [cleanup], SpacesFailurePhase.Unknown, "software.launch.use.capture_close_unknown")); }
                    throw;
                }
            }
        }
    }
}
