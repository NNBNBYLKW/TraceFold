using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Binds one launch to the exact retained managed parent and the same
/// resources-only child before any catalog, ledger, filesystem or process use.
/// Construction and discovery are inert.
/// </summary>
public sealed class CurrentHostSoftwareLaunchUseFactory(
    JsonRootClaimCoordinator coordinator) : ISoftwareLaunchHostUseFactory
{
    private readonly JsonRootClaimCoordinator _coordinator = coordinator
        ?? throw new ArgumentNullException(nameof(coordinator));

    public async ValueTask<ISoftwareLaunchHostUse> AcquireAsync(
        IRootClaimLease actualManagedLease,
        ISoftwareLaunchOwnedResources resources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actualManagedLease);
        ArgumentNullException.ThrowIfNull(resources);
        cancellationToken.ThrowIfCancellationRequested();

        AdmittedSoftwareLaunchUse? use = null;
        HostUse? hostUse = null;
        try
        {
            use = _coordinator.RetainSoftwareLaunchUse(actualManagedLease,
                cancellationToken);
            hostUse = new HostUse(use);
            use.AttachOwnedResources(resources, cancellationToken);
            ISoftwareLaunchHostUse result = hostUse;
            use = null;
            hostUse = null;
            return result;
        }
        catch (Exception primary)
        {
            Exception? cleanup = null;
            IAsyncDisposable? retained = hostUse is not null ? hostUse : use;
            if (retained is not null)
            {
                try
                {
                    await retained.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    cleanup = error;
                }
            }
            if (cleanup is not null)
                throw new SoftwareLaunchProducerException(
                    "software.launch.host_acquire_cleanup_unknown",
                    SoftwareLaunchProducerStatus.Unknown,
                    innerException: new AggregateException(primary, cleanup),
                    retainedResource: retained);
            ExceptionDispatchInfo.Capture(primary).Throw();
            throw;
        }
    }

    private sealed class HostUse(AdmittedSoftwareLaunchUse use)
        : ISoftwareLaunchHostUse
    {
        private readonly AdmittedSoftwareLaunchUse _use = use;

        public SpaceContext Context => _use.Context;
        public RootIdentitySnapshot SoftwareRoot => _use.SoftwareRoot;

        public void EnsureActive(CancellationToken cancellationToken) =>
            _use.EnsureActive(cancellationToken);

        public async ValueTask<SoftwareLaunchHostStartPaths>
            ResolveStartPathsAsync(
                SoftwareLaunchPlan plan,
                CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(plan);
            string prefix = plan.RelativePayloadPath + "/";
            if (!plan.RelativeExecutablePath.StartsWith(prefix,
                    StringComparison.Ordinal))
                throw new SoftwareLaunchException(
                    SoftwareLaunchErrorCode.InvalidManifest);
            string payloadRelativeExecutable =
                plan.RelativeExecutablePath[prefix.Length..];
            SoftwareLaunchVerifiedTarget verified =
                await _use.VerifyTargetAsync(
                    new SoftwareLaunchTargetObservation(
                        plan.RelativePayloadPath,
                        payloadRelativeExecutable,
                        plan.RelativeWorkingDirectoryPath,
                        plan.ExecutableLength,
                        plan.ExecutableSha256),
                    cancellationToken).ConfigureAwait(false);
            _use.EnsureActive(cancellationToken);
            return new(verified.ExecutablePath,
                verified.WorkingDirectoryPath);
        }

        public ValueTask DisposeAsync() => _use.DisposeAsync();
    }
}
