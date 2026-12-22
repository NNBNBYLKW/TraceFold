using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    public ValueTask<OfflineSpaceRootCheckResult> CheckOfflineRootAsync(
        SpaceId spaceId,
        string candidateRoot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateRoot);
        if (!spaceId.IsAssigned)
        {
            return Result(
                OfflineSpaceRootCheckState.Unknown,
                "space.offline_root.space_id_invalid");
        }
        if (!Path.IsPathFullyQualified(candidateRoot)
            || candidateRoot.Contains('\0'))
        {
            return Result(
                OfflineSpaceRootCheckState.Unknown,
                "space.offline_root.absolute_candidate_required");
        }

        CatalogRead initial = CaptureCatalog(cancellationToken);
        if (initial.Document is null || initial.Namespace is null)
        {
            return Result(
                OfflineSpaceRootCheckState.Unknown,
                initial.Reason);
        }
        SpaceRootRegistration? registration =
            initial.Document.Ownerships.SingleOrDefault(
                owner => owner.SpaceId == spaceId);
        if (registration is null)
        {
            return Result(
                OfflineSpaceRootCheckState.Unknown,
                "space.offline_root.registration_missing");
        }

        IRootIdentityHandle? first = null;
        IRootIdentityHandle? second = null;
        var stage = "candidate_root";
        var identityMatched = false;
        try
        {
            first = _resolver.Resolve(candidateRoot);
            RootIdentitySnapshot firstRoot = first.Snapshot;
            if (!firstRoot.AncestryVerified)
            {
                return Result(
                    OfflineSpaceRootCheckState.Unknown,
                    "space.offline_root.physical_identity_unknown",
                    firstRoot.CanonicalPath);
            }

            cancellationToken.ThrowIfCancellationRequested();
            stage = "candidate_reobserve";
            second = _resolver.Resolve(candidateRoot);
            RootIdentitySnapshot secondRoot = second.Snapshot;
            if (!secondRoot.AncestryVerified
                || secondRoot.Identity != firstRoot.Identity
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    secondRoot.CanonicalPath,
                    firstRoot.CanonicalPath))
            {
                return Result(
                    OfflineSpaceRootCheckState.Unknown,
                    "space.offline_root.candidate_changed",
                    secondRoot.CanonicalPath);
            }

            if (firstRoot.Identity != registration.Identity)
            {
                OfflineSpaceRootCheckResult? catalogFailure =
                    ObserveFinalCatalogFailure(
                        initial,
                        registration,
                        spaceId,
                        secondRoot.CanonicalPath,
                        cancellationToken);
                if (catalogFailure is not null)
                {
                    return new(catalogFailure);
                }
                return Result(
                    OfflineSpaceRootCheckState.Mismatch,
                    "space.offline_root.physical_identity_mismatch",
                    secondRoot.CanonicalPath,
                    physicalIdentityMatches: false,
                    descriptorMatches: null);
            }

            identityMatched = true;
            cancellationToken.ThrowIfCancellationRequested();
            stage = "descriptor";
            SpaceContext firstContext = ReadContext(firstRoot);
            stage = "descriptor_reobserve";
            SpaceContext secondContext = ReadContext(secondRoot);
            if (secondContext.Descriptor != firstContext.Descriptor
                || !HashEquals(
                    secondContext.DescriptorSha256,
                    firstContext.DescriptorSha256))
            {
                return Result(
                    OfflineSpaceRootCheckState.Unknown,
                    "space.offline_root.descriptor_changed",
                    secondRoot.CanonicalPath,
                    physicalIdentityMatches: true);
            }

            bool descriptorMatches =
                secondContext.SpaceId == registration.SpaceId
                && HashEquals(
                    secondContext.DescriptorSha256,
                    registration.DescriptorSha256);
            OfflineSpaceRootCheckResult? finalCatalogFailure =
                ObserveFinalCatalogFailure(
                    initial,
                    registration,
                    spaceId,
                    secondRoot.CanonicalPath,
                    cancellationToken);
            if (finalCatalogFailure is not null)
            {
                return new(finalCatalogFailure);
            }
            return descriptorMatches
                ? Result(
                    OfflineSpaceRootCheckState.Matched,
                    "space.offline_root.matched",
                    secondRoot.CanonicalPath,
                    physicalIdentityMatches: true,
                    descriptorMatches: true)
                : Result(
                    OfflineSpaceRootCheckState.Mismatch,
                    "space.offline_root.descriptor_mismatch",
                    secondRoot.CanonicalPath,
                    physicalIdentityMatches: true,
                    descriptorMatches: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (identityMatched
                && (stage is "descriptor" or "descriptor_reobserve")
                && (exception is InvalidDataException
                    or SpaceClaimException
                    or IOException
                    or UnauthorizedAccessException))
        {
            return Result(
                OfflineSpaceRootCheckState.Unknown,
                "space.offline_root.descriptor_unavailable_or_unknown",
                first?.Snapshot.CanonicalPath,
                physicalIdentityMatches: true,
                descriptorMatches: null);
        }
        catch (Exception exception)
            when (exception is IOException
                or UnauthorizedAccessException
                or SpaceClaimException
                or InvalidDataException
                or ArgumentException
                or PlatformNotSupportedException
                or System.ComponentModel.Win32Exception
                or System.Security.SecurityException
                or DllNotFoundException
                or EntryPointNotFoundException)
        {
            return Result(
                OfflineSpaceRootCheckState.Unknown,
                ReasonCode(exception),
                first?.Snapshot.CanonicalPath,
                physicalIdentityMatches: identityMatched
                    ? true
                    : null);
        }
        finally
        {
            second?.Dispose();
            first?.Dispose();
        }
    }

    private OfflineSpaceRootCheckResult?
        ObserveFinalCatalogFailure(
            CatalogRead initial,
            SpaceRootRegistration registration,
            SpaceId spaceId,
            string observedCanonicalRoot,
            CancellationToken cancellationToken)
    {
        CatalogRead current = CaptureCatalog(cancellationToken);
        if (current.State != SpaceCatalogNamespaceState.Healthy
            || current.Document is null
            || current.Namespace is null)
        {
            return new(
                OfflineSpaceRootCheckState.Unknown,
                current.Reason,
                observedCanonicalRoot,
                null,
                null);
        }
        SpaceRootRegistration? currentRegistration =
            current.Document.Ownerships.SingleOrDefault(
                owner => owner.SpaceId == spaceId);
        if (current.Document.Generation
                != initial.Document!.Generation
            || !StringComparer.Ordinal.Equals(
                current.Hash,
                initial.Hash)
            || current.Namespace.Identity != initial.Namespace!.Identity
            || !StringComparer.Ordinal.Equals(
                current.Namespace.CanonicalPath,
                initial.Namespace.CanonicalPath)
            || currentRegistration != registration)
        {
            return new(
                OfflineSpaceRootCheckState.Unknown,
                "space.offline_root.catalog_changed",
                observedCanonicalRoot,
                null,
                null);
        }
        return null;
    }

    private static string ReasonCode(Exception exception) =>
        exception switch
        {
            SpaceClaimException claim => claim.Code,
            _ => "space.offline_root.unavailable_or_unknown"
        };

    private static bool HashEquals(string first, string second) =>
        StringComparer.OrdinalIgnoreCase.Equals(first, second);

    private static ValueTask<OfflineSpaceRootCheckResult> Result(
        OfflineSpaceRootCheckState state,
        string reasonCode,
        string? observedCanonicalRoot = null,
        bool? physicalIdentityMatches = null,
        bool? descriptorMatches = null) =>
        new(new OfflineSpaceRootCheckResult(
            state,
            reasonCode,
            observedCanonicalRoot,
            physicalIdentityMatches,
            descriptorMatches));
}
