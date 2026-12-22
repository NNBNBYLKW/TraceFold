using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Owns the private software publication use for one catalog import. The
/// session is retained by the import coordinator before database work starts.
/// </summary>
public sealed class SoftwareImportPublisher : ISoftwareImportPublisher
{
    private readonly JsonRootClaimCoordinator _coordinator;

    public SoftwareImportPublisher(JsonRootClaimCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        _coordinator = coordinator;
    }

    public ValueTask<ISoftwareImportPublicationSession> AcquireAsync(
        IRootClaimLease managedLease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(managedLease);
        cancellationToken.ThrowIfCancellationRequested();
        AdmittedSoftwarePublicationUse use =
            _coordinator.RetainSoftwarePublicationUse(managedLease, cancellationToken);
        return ValueTask.FromResult<ISoftwareImportPublicationSession>(
            new SoftwareImportPublicationSession(use));
    }

    public async ValueTask<ISoftwareImportPublicationSession> AcquireAsync(
        IRootClaimLease managedLease, IAsyncDisposable actualOwnedResourcesOnly,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(managedLease);
        ArgumentNullException.ThrowIfNull(actualOwnedResourcesOnly);
        cancellationToken.ThrowIfCancellationRequested();
        AdmittedSoftwarePublicationUse use =
            _coordinator.RetainSoftwarePublicationUse(managedLease, cancellationToken);
        var session = new SoftwareImportPublicationSession(use);
        try
        {
            session.AttachOwnedResourcesOnly(actualOwnedResourcesOnly,
                cancellationToken);
            return session;
        }
        catch (Exception primary)
        {
            try { await use.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                throw new AggregateException(
                    "software.import.acquire_cleanup_failed", primary, cleanup);
            }
            throw;
        }
    }

    private sealed class SoftwareImportPublicationSession(
        AdmittedSoftwarePublicationUse use) : ISoftwareImportPublicationSession
    {
        private readonly object _sync = new();
        private IAsyncDisposable? _ownedResourcesOnly;
        private IAsyncDisposable? _staging;
        private Task? _closeTask;
        private readonly AsyncLocal<bool> _verifiedCommitScope = new();
        private bool _publishStarted;
        private bool _closing;
        private bool _disposed;
        private Exception? _closeFailure;

        public void EnsureActive()
        {
            lock (_sync) RequireActive();
            if (_verifiedCommitScope.Value) return;
            use.RequireLive(CancellationToken.None);
            lock (_sync) RequireActive();
        }

        public void AttachStaging(IAsyncDisposable actualOwnedChain)
        {
            ArgumentNullException.ThrowIfNull(actualOwnedChain);
            lock (_sync)
            {
                RequireActive();
                if (_ownedResourcesOnly is not null)
                    throw new InvalidOperationException(
                        "software.import.owned_resources_already_attached");
                if (actualOwnedChain is not SoftwareStagedPackage stage)
                    throw new InvalidOperationException(
                        "software.import.actual_staging_required");
                if (_staging is not null)
                    throw new InvalidOperationException(
                        "software.import.staging_already_attached");
                use.AttachOwnedResources(stage, CancellationToken.None);
                _ownedResourcesOnly = stage;
                _staging = stage;
            }
        }

        public void AttachStaging(
            IAsyncDisposable actualStage, IAsyncDisposable sameOwnedResourcesOnly)
        {
            ArgumentNullException.ThrowIfNull(actualStage);
            ArgumentNullException.ThrowIfNull(sameOwnedResourcesOnly);
            lock (_sync)
            {
                RequireActive();
                if (_ownedResourcesOnly is null
                    || !ReferenceEquals(_ownedResourcesOnly,
                        sameOwnedResourcesOnly))
                    throw new InvalidOperationException(
                        "software.import.owned_resources_identity_changed");
                if (actualStage is not SoftwareStagedPackage stage)
                    throw new InvalidOperationException(
                        "software.import.actual_staging_required");
                if (_staging is not null && !ReferenceEquals(_staging, stage))
                    throw new InvalidOperationException(
                        "software.import.staging_identity_changed");
                _staging = stage;
            }
        }

        internal void AttachOwnedResourcesOnly(
            IAsyncDisposable actualOwnedResourcesOnly,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(actualOwnedResourcesOnly);
            lock (_sync)
            {
                RequireActive();
                if (_ownedResourcesOnly is not null)
                    throw new InvalidOperationException(
                        "software.import.owned_resources_already_attached");
                use.AttachOwnedResources(actualOwnedResourcesOnly,
                    cancellationToken);
                _ownedResourcesOnly = actualOwnedResourcesOnly;
            }
        }

        public ValueTask<SoftwareImportReceipt> PublishAsync(
            ISoftwareStagedPackage staged,
            Func<SoftwarePublicationTargetBinding, CancellationToken, ValueTask>
                beforeMove,
            Func<SoftwarePublishedBinding, CancellationToken,
                ValueTask<SoftwareImportReceipt>> commitAfterVerified,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(staged);
            ArgumentNullException.ThrowIfNull(beforeMove);
            ArgumentNullException.ThrowIfNull(commitAfterVerified);
            lock (_sync)
            {
                RequireActive();
                if (_publishStarted)
                    throw new InvalidOperationException(
                        "software.import.publish_already_started");
                if (_staging is not SoftwareStagedPackage actual
                    || !ReferenceEquals(actual, staged))
                    throw new InvalidOperationException(
                        "software.import.staging_identity_changed");
                _publishStarted = true;
            }
            return PublishCoreAsync((SoftwareStagedPackage)staged, beforeMove,
                commitAfterVerified, cancellationToken);
        }

        private async ValueTask<SoftwareImportReceipt> PublishCoreAsync(
            SoftwareStagedPackage staged,
            Func<SoftwarePublicationTargetBinding, CancellationToken, ValueTask>
                beforeMove,
            Func<SoftwarePublishedBinding, CancellationToken,
                ValueTask<SoftwareImportReceipt>> commitAfterVerified,
            CancellationToken cancellationToken)
        {
            use.RequireLive(cancellationToken);
            SoftwarePublicationTarget target =
                use.CreateFreshContainer(cancellationToken);
            RootIdentity expectedPayloadIdentity = staged.PayloadIdentity;
            string sourcePayloadPath = staged.PayloadPath;
            SoftwarePublicationTargetBinding targetBinding =
                CreateTargetBinding(use, staged, target);
            bool moveAttempted = false;
            try
            {
                return await staged.RunWithOperationAsync(async (sourceOperation, token) =>
                {
                    await beforeMove(targetBinding, token).ConfigureAwait(false);
                    use.RequireLive(token);
                    return await use.RunVerifiedPublicationAndCommitAsync(
                        sourceOperation, expectedPayloadIdentity,
                        async (window, verificationToken) =>
                        {
                            RootIdentity prepared =
                                staged.PreparePayloadForMove();
                            if (prepared != expectedPayloadIdentity)
                                throw new SpaceClaimException(
                                    "software.publication.payload_identity_changed");
                            verificationToken.ThrowIfCancellationRequested();
                            moveAttempted = true;
                            Directory.Move(sourcePayloadPath,
                                window.Target.PayloadPath);
                            await Task.CompletedTask.ConfigureAwait(false);
                        },
                        async (window, commitToken) =>
                        {
                            SoftwarePublicationVerifiedPayload verified =
                                window.VerifiedPayload
                                ?? throw new SpaceClaimException(
                                    "software.publication.verified_payload_missing");
                            SoftwarePublishedBinding published =
                                CreatePublishedBinding(use, targetBinding, verified);
                            await staged.VerifyPublicationTargetAsync(
                                verified.PayloadRoot, commitToken).ConfigureAwait(false);
                            window.RequireLive(commitToken);
                            _verifiedCommitScope.Value = true;
                            try
                            {
                                SoftwareImportReceipt receipt =
                                    await commitAfterVerified(published, commitToken)
                                        .ConfigureAwait(false);
                                staged.MarkPublicationCommitted();
                                return receipt;
                            }
                            finally
                            {
                                _verifiedCommitScope.Value = false;
                            }
                        },
                        token).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                if (moveAttempted)
                    staged.MarkPublicationMoveUncertain();
                throw;
            }
        }

        private static SoftwarePublicationTargetBinding CreateTargetBinding(
            AdmittedSoftwarePublicationUse actualUse,
            SoftwareStagedPackage staged, SoftwarePublicationTarget target)
        {
            string containerRelative = SoftwareRelative(
                actualUse.SoftwareRoot.CanonicalPath,
                target.ContainerRoot.CanonicalPath);
            string expectedContainer = ".tracefold-software-publication-"
                + target.PublicationId.ToString("N");
            if (!StringComparer.Ordinal.Equals(containerRelative, expectedContainer)
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetDirectoryName(target.PayloadPath),
                    target.ContainerRoot.CanonicalPath)
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFileName(target.PayloadPath), "payload"))
                throw new SpaceClaimException(
                    "software.publication.target_layout_changed");
            return new(staged.OperationId, target.PublicationId,
                target.ContainerRoot.Identity, staged.PayloadIdentity,
                containerRelative, containerRelative + "/payload",
                staged.Payload.PayloadSha256, DateTimeOffset.UtcNow);
        }

        private static SoftwarePublishedBinding CreatePublishedBinding(
            AdmittedSoftwarePublicationUse actualUse,
            SoftwarePublicationTargetBinding target,
            SoftwarePublicationVerifiedPayload verified)
        {
            if (verified.PublicationId != target.PublicationId
                || verified.SourceOperationId != target.StageOperationId
                || verified.PayloadRoot.Identity != target.ExpectedPayloadIdentity)
                throw new SpaceClaimException(
                    "software.publication.verified_binding_changed");
            string softwareRelative = SoftwareRelative(
                actualUse.SoftwareRoot.CanonicalPath,
                verified.PayloadRoot.CanonicalPath);
            string expectedDataRootRelative =
                SpaceDescriptorContract.SoftwareDirectory + "/"
                + target.PlannedPayloadRelativePath;
            if (!StringComparer.Ordinal.Equals(
                    softwareRelative, target.PlannedPayloadRelativePath)
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    verified.RelativePayloadPath, expectedDataRootRelative))
                throw new SpaceClaimException(
                    "software.publication.verified_relative_path_changed");
            return new(target, verified.PayloadRoot.Identity, softwareRelative,
                DateTimeOffset.UtcNow);
        }

        private static string SoftwareRelative(string root, string path)
        {
            _ = ControlledPathGuard.RequireDescendant(root, path);
            string relative = Path.GetRelativePath(root, path)
                .Replace('\\', '/');
            if (relative is "." or ".." || relative.StartsWith("../",
                    StringComparison.Ordinal))
                throw new SpaceClaimException(
                    "software.publication.software_relative_path_invalid");
            return relative;
        }

        private void RequireActive()
        {
            if (_closing || _disposed || _closeFailure is not null)
                throw new ObjectDisposedException(
                    nameof(ISoftwareImportPublicationSession));
        }

        public ValueTask DisposeAsync()
        {
            lock (_sync)
            {
                _closing = true;
                _closeTask ??= CloseCoreAsync();
                return new ValueTask(_closeTask);
            }
        }

        private async Task CloseCoreAsync()
        {
            try
            {
                await use.DisposeAsync().ConfigureAwait(false);
                _disposed = true;
            }
            catch (Exception failure)
            {
                _closeFailure = failure;
                throw;
            }
        }
    }
}
