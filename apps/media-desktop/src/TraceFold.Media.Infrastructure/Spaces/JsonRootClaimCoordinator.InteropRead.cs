using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    internal AdmittedInteropReadHostUse RetainInteropReadHostUse(AppDataPaths sameHostPaths,
        IRootClaimLease managedLease, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (managedLease is not CreatedManagedLease actual || !actual.BelongsTo(this))
            throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable,
                new SpaceClaimException("interop.host_use.genuine_managed_parent_required"));
        return actual.RetainInteropReadHostUse(sameHostPaths, token);
    }

    private InteropReadHostBinding CaptureInteropReadBinding(RootCreation own, SpaceContext context,
        AppDataPaths paths, FileStream? existingDatabase, List<IRootIdentityHandle> retained,
        Action<FileStream> keepDatabase, Action<IDisposable, Exception> retainUnknown, CancellationToken token)
    {
        SpaceRegistryFile.Session? locked = null;
        InteropReadHostBinding? binding = null;
        Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(paths.RootDirectory) || !Path.IsPathFullyQualified(paths.DatabasePath)
                || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(paths.DatabasePath),
                    Path.Combine(Path.GetFullPath(paths.RootDirectory),
                        SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar))))
                throw new SpaceClaimException("interop.host_use.same_host_paths_required");
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration record = RequireRootCreation(locked, own);
            if (locked.Document.CatalogState != WriterCatalogState.Initialized || record.State != WriterSessionState.Active
                || record.Phase != WriterRegistrationPhase.Registered || record.Roots[0].Purpose != WriterRootPurpose.General
                || record.Roots[0].IsProspective)
                throw new SpaceClaimException("interop.host_use.ready_private_parent_required");
            RootIdentitySnapshot root = Resolve(paths.RootDirectory, retained);
            SpaceContext observed = ReadContext(root);
            if (!root.AncestryVerified || root.Identity != context.DataRoot.Identity
                || record.Roots[0].AnchorIdentity != root.Identity || observed.SpaceId != context.SpaceId
                || observed.DescriptorSha256 != context.DescriptorSha256
                || !locked.Document.Ownerships.Any(owner => owner.SpaceId == context.SpaceId
                    && owner.Identity == root.Identity && owner.DescriptorSha256 == observed.DescriptorSha256))
                throw new SpaceClaimException("interop.host_use.root_or_descriptor_changed");
            SpaceCreationIntent.RequireReady(observed);
            RootIdentitySnapshot directory = Resolve(Path.Combine(root.CanonicalPath, SpaceDescriptorContract.DatabaseDirectory), retained);
            RequireRegularLibraryPath(directory.CanonicalPath); // Existing non-reparse check, not Audio/Library authority.
            RequireDirectCreatedParent(directory, root.Identity, retained);
            if (!directory.AncestryVerified || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFileName(directory.CanonicalPath), SpaceDescriptorContract.DatabaseDirectory))
                throw new SpaceClaimException("interop.host_use.database_parent_changed");
            string databasePath = Path.Combine(root.CanonicalPath,
                SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
            FileStream database = existingDatabase ?? new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (existingDatabase is null) keepDatabase(database); // Retain before any native exact-file check can fail.
            RootIdentity databaseIdentity = Win32RootIdentityResolver.ReadExactRegularFileIdentity(database, databasePath);
            token.ThrowIfCancellationRequested();
            binding = new(context.SpaceId, record.Reference, root.Identity, observed.DescriptorSha256, databaseIdentity, databasePath);
        }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        if (locked is not null)
        {
            try { locked.Dispose(); }
            catch (Exception failure)
            {
                cleanup.Add(failure);
                try { retainUnknown(locked, failure); } catch (Exception notification) { cleanup.Add(notification); }
            }
        }
        if (primary is OperationCanceledException && cleanup.Count == 0)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        if (primary is not null || cleanup.Count != 0) throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable,
            primary ?? new SpaceClaimException("interop.host_use.validation_close_unknown"), cleanup);
        return binding ?? throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable,
            new SpaceClaimException("interop.host_use.binding_unknown"));
    }

    private sealed partial class CreatedManagedLease
    {
        private readonly Dictionary<Guid, AdmittedInteropReadHostUse> _interopReadUses = [];

        internal AdmittedInteropReadHostUse RetainInteropReadHostUse(AppDataPaths paths, CancellationToken token)
        {
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_ended || !_completed || _operationFaulted || _relocationSealed || _lifecycleClosing || !_own.File.CanRead)
                    throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable,
                        new SpaceClaimException("interop.host_use.ready_live_parent_required"));
                if (_activeOperations == int.MaxValue) throw new SpaceClaimException("interop.host_use.capacity");
                Guid id = Guid.NewGuid();
                if (_lifecyclePins.Contains(id)) throw new SpaceClaimException("interop.host_use.id_collision");
                AdmittedInteropReadHostUse? use = null;
                use = new((database, guards, keepDatabase, retainUnknown, cancellation) =>
                {
                    lock (_sync)
                    {
                        if (_ended || !_completed || _operationFaulted || _relocationSealed || !_own.File.CanRead
                            || !_lifecyclePins.Contains(id) || !_interopReadUses.TryGetValue(id, out var held)
                            || !ReferenceEquals(held, use))
                            throw new SpaceClaimException("interop.host_use.parent_not_live");
                        return _coordinator.CaptureInteropReadBinding(_own, Context, paths, database, guards,
                            keepDatabase, retainUnknown, cancellation);
                    }
                }, () =>
                {
                    lock (_sync)
                    {
                        if (_lifecyclePins.Remove(id)) _activeOperations--;
                        _interopReadUses.Remove(id);
                        if (_lifecyclePins.Count == 0) _lifecycleDrained.TrySetResult();
                    }
                }, failure =>
                {
                    lock (_sync) if (_lifecyclePins.Contains(id)) _lifecycleDrained.TrySetException(
                        new SpaceClaimException("interop.host_use.close_unknown", failure));
                });
                if (_lifecyclePins.Count == 0) _lifecycleDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _lifecyclePins.Add(id); _activeOperations++; _interopReadUses.Add(id, use);
                try { use.Initialize(token); return use; }
                catch (Exception primary)
                {
                    try { use.CloseFailedCapture(); }
                    catch (Exception cleanup) { throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable, primary, [cleanup]); }
                    throw;
                }
            }
        }
    }
}
