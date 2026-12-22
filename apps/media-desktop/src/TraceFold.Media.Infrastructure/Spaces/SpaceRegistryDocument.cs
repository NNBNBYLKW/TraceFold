using System.Collections.ObjectModel;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>Metadata only. The authoritative descriptor stays at dataRoot/space.json.</summary>
public sealed class SpaceRegistryDocument
{
    public const int SchemaVersion = 2;
    public const int WriterProtocolVersion = 2;

    public SpaceRegistryDocument(
        string userScope,
        long generation,
        IEnumerable<SpaceRootRegistration> ownerships,
        IEnumerable<RootClaimLeaseReference> liveClaims)
        : this(userScope, generation, WriterCatalogState.Initialized, ownerships,
            ConvertClaims(ownerships, liveClaims))
    {
    }

    public SpaceRegistryDocument(string userScope, long generation, WriterCatalogState catalogState,
        IEnumerable<SpaceRootRegistration> ownerships, IEnumerable<WriterSessionRegistration> sessions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userScope);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        ArgumentNullException.ThrowIfNull(ownerships);
        ArgumentNullException.ThrowIfNull(sessions);
        SpaceRootRegistration[] owners = ownerships.ToArray();
        WriterSessionRegistration[] writers = sessions.ToArray();
        if (!userScope.StartsWith("S-1-", StringComparison.Ordinal)
            || catalogState is not (WriterCatalogState.NotInitialized or WriterCatalogState.Initialized)
            || owners.Any(o => o is null) || writers.Any(c => c is null)
            || owners.Length > 1024 || writers.Length > 1024
            || owners.Select(o => o.SpaceId).Distinct().Count() != owners.Length
            || owners.Select(o => o.Identity).Distinct().Count() != owners.Length
            || writers.Select(c => c.Reference.LeaseId).Distinct().Count() != writers.Length
            || writers.Where(c => c.Reference.Kind == WriterOwnerKind.Legacy)
                .Select(c => c.Reference.LegacyOwnerInstanceId).Distinct().Count()
                != writers.Count(c => c.Reference.Kind == WriterOwnerKind.Legacy)
            || writers.Where(c => c.Reference.Kind == WriterOwnerKind.Managed)
                .Select(c => c.Reference.ManagedSpaceId).Distinct().Count()
                != writers.Count(c => c.Reference.Kind == WriterOwnerKind.Managed)
            || (catalogState == WriterCatalogState.NotInitialized
                && (owners.Length != 0 || writers.Any(c => c.Reference.Kind == WriterOwnerKind.Managed)))
            || writers.Any(c => c.Reference.Kind == WriterOwnerKind.Managed
                && (c.Phase == WriterRegistrationPhase.Creating
                    ? owners.Any(o => o.SpaceId == c.Reference.ManagedSpaceId)
                    : !owners.Any(o => o.SpaceId == c.Reference.ManagedSpaceId
                        && !c.Roots[0].IsProspective && o.Identity == c.Roots[0].AnchorIdentity))))
        {
            throw new ArgumentException("space.registry_inconsistent");
        }

        UserScope = userScope;
        Generation = generation;
        CatalogState = catalogState;
        Ownerships = Array.AsReadOnly(owners);
        WriterSessions = Array.AsReadOnly(writers);
        // Compatibility projection only: NOT a second persisted claim authority.
        LiveClaims = Array.AsReadOnly(writers.Where(c => c.Reference.Kind == WriterOwnerKind.Managed
            && c.Phase != WriterRegistrationPhase.Creating).Select(c => new RootClaimLeaseReference(
                c.Reference.LeaseId, c.Reference.ProcessEpoch, c.Reference.ManagedSpaceId!.Value,
                c.Roots[0].AnchorIdentity)).ToArray());
    }

    public string UserScope { get; }
    public long Generation { get; }
    public WriterCatalogState CatalogState { get; }
    public ReadOnlyCollection<SpaceRootRegistration> Ownerships { get; }
    public ReadOnlyCollection<WriterSessionRegistration> WriterSessions { get; }
    public ReadOnlyCollection<RootClaimLeaseReference> LiveClaims { get; }

    public SpaceRegistryDocument WithLiveClaims(IEnumerable<RootClaimLeaseReference> claims)
    {
        WriterSessionRegistration[] converted = ConvertClaims(Ownerships, claims).ToArray();
        return WithWriterSessions(WriterSessions.Where(s => s.Reference.Kind == WriterOwnerKind.Legacy
            || s.Phase == WriterRegistrationPhase.Creating).Concat(converted.Select(next =>
                WriterSessions.SingleOrDefault(old => old.Reference == next.Reference) ?? next)));
    }

    public SpaceRegistryDocument WithWriterSessions(IEnumerable<WriterSessionRegistration> sessions) =>
        new(UserScope, checked(Generation + 1), CatalogState, Ownerships, sessions);

    private static IEnumerable<WriterSessionRegistration> ConvertClaims(
        IEnumerable<SpaceRootRegistration> ownerships, IEnumerable<RootClaimLeaseReference> claims)
    {
        ArgumentNullException.ThrowIfNull(ownerships);
        ArgumentNullException.ThrowIfNull(claims);
        SpaceRootRegistration[] owners = ownerships.ToArray();
        foreach (RootClaimLeaseReference claim in claims)
        {
            if (claim is null) throw new ArgumentException("space.registry_null_claim");
            SpaceRootRegistration owner = owners.SingleOrDefault(o => o.SpaceId == claim.SpaceId && o.Identity == claim.RootIdentity)
                ?? throw new ArgumentException("space.registry_claim_without_owner");
            yield return new WriterSessionRegistration(WriterSessionReference.ForManaged(claim.SpaceId,
                claim.ProcessEpoch, claim.ClaimId), WriterSessionState.Active, WriterRegistrationPhase.Registered,
                1, 1, [new WriterRootRegistration(owner.CanonicalPath, owner.Identity, [])]);
        }
    }
}

public sealed record SpaceRootRegistration
{
    public SpaceRootRegistration(SpaceId spaceId, string canonicalPath, RootIdentity identity, string descriptorSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalPath);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(descriptorSha256);
        if (!spaceId.IsAssigned || !Path.IsPathFullyQualified(canonicalPath)
            || descriptorSha256.Length != 64 || !descriptorSha256.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("space.registry_ownership");
        }

        SpaceId = spaceId;
        CanonicalPath = canonicalPath;
        Identity = identity;
        DescriptorSha256 = descriptorSha256.ToUpperInvariant();
    }

    public SpaceId SpaceId { get; }
    public string CanonicalPath { get; }
    public RootIdentity Identity { get; }
    public string DescriptorSha256 { get; }
}

public sealed class SpaceClaimException : InvalidOperationException
{
    public SpaceClaimException(string code) : base(code) => Code = code;
    public SpaceClaimException(string code, Exception innerException) : base(code, innerException) => Code = code;
    public string Code { get; }
}

/// <summary>
/// Explicit stable current-user namespace shared by ALL participating versions.
/// No default user path or filesystem access. Selecting/bootstrap of that common
/// namespace belongs to future startup work; arbitrary per-version directories
/// cannot provide cross-version exclusion. Scope is checked against the current
/// Windows user's SID when an actual operation is explicitly invoked.
/// </summary>
public sealed class SpaceRegistryLocation
{
    public SpaceRegistryLocation(string namespaceDirectory, string userScope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(namespaceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(userScope);
        if (!Path.IsPathFullyQualified(namespaceDirectory)
            || !userScope.StartsWith("S-1-", StringComparison.Ordinal))
        {
            throw new ArgumentException("space.registry_location");
        }

        NamespaceDirectory = namespaceDirectory;
        UserScope = userScope;
    }

    public string NamespaceDirectory { get; }
    public string UserScope { get; }
}

public interface IRootIdentityHandle : IDisposable
{
    RootIdentitySnapshot Snapshot { get; }
}

public interface ISpaceRootIdentityResolver
{
    IRootIdentityHandle Resolve(string directoryPath);
}
