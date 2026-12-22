using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>Same coordinator only; constructor is inert. No production registration or process call occurs here.</summary>
public sealed class ManagedSoftwareLaunchHostUseFactory(JsonRootClaimCoordinator selectedCoordinator) : ISoftwareLaunchHostUseFactory
{
    private readonly JsonRootClaimCoordinator _coordinator = selectedCoordinator ?? throw new ArgumentNullException(nameof(selectedCoordinator));

    public async ValueTask<ISoftwareLaunchHostUse> AcquireAsync(IRootClaimLease actualManagedLease,
        ISoftwareLaunchOwnedResources resources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resources);
        AdmittedSoftwareLaunchUse use = _coordinator.RetainSoftwareLaunchUse(actualManagedLease, cancellationToken);
        try
        {
            use.AttachOwnedResources(resources, cancellationToken);
            return new PrivateHostUse(this, actualManagedLease, use);
        }
        catch (Exception primary)
        {
            try { await use.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new SpacesFailureAggregateException(new(primary, [cleanup], SpacesFailurePhase.Unknown, "software.launch.use.factory_close_unknown")); }
            throw;
        }
    }

    /// <summary>
    /// Mandatory first-OS-call bridge for the trusted Windows adapter. A public
    /// fake HostUse/DTO cannot enter it. Native code must use only authorization's
    /// frozen paths/argv/intent and bind all native owners to the same child.
    /// </summary>
    internal static ValueTask<TResult> RunVerifiedNativeStartAsync<TResult>(SoftwareLaunchNativeStartRequest request,
        Func<SoftwareLaunchNativeAuthorization, CancellationToken, ValueTask<TResult>> start, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(start);
        token.ThrowIfCancellationRequested();
        if (request.HostUse is not PrivateHostUse actual || !actual.UseBelongsToFactory())
            throw new SpaceClaimException("software.launch.use.private_verified_adapter_required");
        return actual.Use.RunBoundNativeStartAsync(request, start, token);
    }

    private sealed class PrivateHostUse(ManagedSoftwareLaunchHostUseFactory factory, IRootClaimLease parent,
        AdmittedSoftwareLaunchUse use) : ISoftwareLaunchHostUse
    {
        internal AdmittedSoftwareLaunchUse Use => use;
        internal bool UseBelongsToFactory() => parent is IRootClaimLease
            && factory._coordinator.IsSoftwareLaunchUse(parent, use);
        public SpaceContext Context => use.Context;
        public RootIdentitySnapshot SoftwareRoot => use.SoftwareRoot;
        public void EnsureActive(CancellationToken cancellationToken) => use.EnsureActive(cancellationToken);
        public async ValueTask<SoftwareLaunchHostStartPaths> ResolveStartPathsAsync(SoftwareLaunchPlan plan, CancellationToken cancellationToken)
        {
            SoftwareLaunchVerifiedTarget target = await use.VerifyPlanTargetAsync(plan, cancellationToken).ConfigureAwait(false);
            return new(target.ExecutablePath, target.WorkingDirectoryPath);
        }
        public ValueTask DisposeAsync() => use.DisposeAsync();
    }
}
