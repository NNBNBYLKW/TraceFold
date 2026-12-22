using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Interop;

/// <summary>Selected Host dependencies only. No constructor IO, EF dependency, default paths or fallback owner.</summary>
public sealed class CurrentHostInteropReadUseFactory : IInteropReadHostUseFactory
{
    private readonly JsonRootClaimCoordinator _coordinator;
    private readonly IRootClaimLease? _managed;
    private readonly AppDataPaths _paths;

    public CurrentHostInteropReadUseFactory(JsonRootClaimCoordinator selectedCoordinator,
        IRootClaimLease? actualManagedLease, AppDataPaths sameHostPaths)
    {
        _coordinator = selectedCoordinator ?? throw new ArgumentNullException(nameof(selectedCoordinator));
        _managed = actualManagedLease;
        _paths = sameHostPaths ?? throw new ArgumentNullException(nameof(sameHostPaths));
    }

    public ValueTask<IInteropReadHostUse> AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_managed is null) throw new InteropReadHostUseException(InteropReadHostUseCode.LegacyUnavailable,
            new SpaceClaimException("interop.host_use.genuine_managed_parent_required"));
        return new(_coordinator.RetainInteropReadHostUse(_paths, _managed, cancellationToken));
    }
}
