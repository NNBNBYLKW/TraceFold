using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public delegate ValueTask<SpaceContext> ManagedSpaceReadyResolver(
    SpaceId spaceId,
    CancellationToken cancellationToken);

public sealed class ManagedSpaceLaunchPreparationException(
    string errorCode) : InvalidOperationException(errorCode)
{
    public string ErrorCode { get; } = errorCode;
}

public static class ManagedSpaceLaunchResolver
{
    /// <summary>
    /// Read-only ready resolution for routing. No writer lease is acquired.
    /// </summary>
    public static ValueTask<SpaceContext> ResolveAsync(
        DesktopLaunchOptions options,
        IManagedSpaceOpener opener,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(opener);
        return ResolveAsync(
            options,
            opener.ResolveRegisteredReadyAsync,
            cancellationToken);
    }

    /// <summary>
    /// Delegate-based form used by pure tests and opener adapters.
    /// </summary>
    public static async ValueTask<SpaceContext> ResolveAsync(
        DesktopLaunchOptions options,
        ManagedSpaceReadyResolver resolveReady,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(resolveReady);
        SpaceId requestedSpaceId = RequiredSpaceId(options);
        SpaceContext resolved = await resolveReady(
            requestedSpaceId,
            cancellationToken);
        if (!SameTarget(resolved, requestedSpaceId))
        {
            throw new ManagedSpaceLaunchPreparationException(
                "w1.resolver_context_mismatch");
        }

        return resolved;
    }

    internal static SpaceId RequiredSpaceId(DesktopLaunchOptions options)
    {
        if (options.ManagedSpaceId is not SpaceId requestedSpaceId)
        {
            throw new ManagedSpaceLaunchPreparationException(
                "w1.managed_space_required");
        }

        if (!requestedSpaceId.IsAssigned)
        {
            throw new ManagedSpaceLaunchPreparationException(
                "w1.space_id_unassigned");
        }

        return requestedSpaceId;
    }

    internal static bool SameTarget(
        SpaceContext context,
        SpaceId expectedSpaceId) =>
        context.SpaceId == expectedSpaceId;

    internal static bool SameTarget(
        SpaceContext left,
        SpaceContext right) =>
        left.SpaceId == right.SpaceId
        && left.DataRoot.Identity == right.DataRoot.Identity
        && StringComparer.Ordinal.Equals(
            left.DataRoot.CanonicalPath,
            right.DataRoot.CanonicalPath)
        && StringComparer.Ordinal.Equals(
            left.DescriptorSha256,
            right.DescriptorSha256);
}

public sealed class ManagedSpaceLaunchSession : IAsyncDisposable
{
    private readonly object _leaseSync = new();
    private int _disposed;
    private IRootClaimLease? _lease;

    private ManagedSpaceLaunchSession(
        IRootClaimLease lease,
        AppDataPaths paths)
    {
        _lease = lease;
        Context = lease.Context;
        Paths = paths;
    }

    public IRootClaimLease Lease
    {
        get
        {
            lock (_leaseSync)
            {
                return _lease
                    ?? throw new InvalidOperationException(
                        "w1.launch_lease_already_detached");
            }
        }
    }

    public SpaceContext Context { get; }

    public AppDataPaths Paths { get; }

    /// <summary>
    /// Acquires a cooperative writer lease for an already-resolved primary.
    /// Secondary processes must redirect without calling this method.
    /// </summary>
    public static async ValueTask<ManagedSpaceLaunchSession>
        AcquireResolvedPrimaryAsync(
            DesktopLaunchOptions options,
            SpaceContext resolved,
            IRootClaimCoordinator coordinator,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(coordinator);
        SpaceId requestedSpaceId =
            ManagedSpaceLaunchResolver.RequiredSpaceId(options);
        if (!ManagedSpaceLaunchResolver.SameTarget(
                resolved,
                requestedSpaceId))
        {
            throw new ManagedSpaceLaunchPreparationException(
                "w1.resolver_context_mismatch");
        }

        IRootClaimLease lease = await coordinator.AcquireAsync(
            new RootClaimRequest(
                resolved,
                RootClaimOperation.OpenExistingSpace,
                RootWriterBoundary.CooperatingManagedWritersOnly,
                []),
            cancellationToken);
        if (!ManagedSpaceLaunchResolver.SameTarget(
                lease.Context,
                requestedSpaceId)
            || !ManagedSpaceLaunchResolver.SameTarget(
                lease.Context,
                resolved))
        {
            await lease.DisposeAsync();
            throw new ManagedSpaceLaunchPreparationException(
                "w1.acquired_context_mismatch");
        }

        return new ManagedSpaceLaunchSession(
            lease,
            ManagedSpaceLaunchPaths.FromReadyContext(lease.Context));
    }

    public static ManagedSpaceLaunchSession AdoptAcquiredLease(
        IRootClaimLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        return new ManagedSpaceLaunchSession(
            lease,
            ManagedSpaceLaunchPaths.FromReadyContext(lease.Context));
    }

    public async ValueTask DisposeAsync()
    {
        IRootClaimLease? lease = null;
        lock (_leaseSync)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lease = _lease;
                _lease = null;
            }
        }

        if (lease is not null)
            await lease.DisposeAsync();
    }

    /// <summary>
    /// Transfers the exact private lease object to the maintenance owner.
    /// After success this session no longer releases that lease.
    /// </summary>
    public IRootClaimLease DetachLease(IRootClaimLease expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        lock (_leaseSync)
        {
            if (_disposed != 0)
            {
                throw new InvalidOperationException(
                    "w1.launch_session_already_disposed");
            }
            if (!ReferenceEquals(_lease, expected))
            {
                throw new InvalidOperationException(
                    "w1.launch_lease_detach_mismatch");
            }

            IRootClaimLease detached = _lease;
            _lease = null;
            return detached;
        }
    }
}
