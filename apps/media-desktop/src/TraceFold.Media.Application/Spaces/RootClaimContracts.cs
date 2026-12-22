using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Spaces;

public enum RootClaimRegistryState
{
    Unknown,
    Ready,
    Missing,
    Corrupt,
    UnsupportedProtocol,
    UnknownIdentity
}

public enum RootClaimOperation
{
    Unknown,
    CreateManagedSpace,
    OpenExistingSpace
}

public enum RootWriterBoundary
{
    Unknown,
    CooperatingManagedWritersOnly,
    UncontrolledLegacyWriter
}

/// <summary>
/// V1 reserves the whole dataRoot, including contained nested write roots.
/// External writable roots are unsupported. WriterBoundary is an external
/// precondition, not an OS protection proven by constructing this request.
/// CreateManagedSpace additionally requires future creator-side proof of a new
/// owned root; this model never examines directory contents or adopts unknown
/// directories. OpenExistingSpace cannot manufacture missing ownership.
/// </summary>
public sealed class RootClaimRequest
{
    public RootClaimRequest(
        SpaceContext context,
        RootClaimOperation operation,
        RootWriterBoundary writerBoundary,
        IEnumerable<RootIdentitySnapshot> writeRoots)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(writeRoots);
        RootIdentitySnapshot[] roots = writeRoots.ToArray();
        if (roots.Any(r => r is null))
        {
            throw new ArgumentException("space.write_roots", nameof(writeRoots));
        }

        Context = context;
        Operation = operation;
        WriterBoundary = writerBoundary;
        WriteRoots = Array.AsReadOnly(roots);
    }

    public SpaceContext Context { get; }
    public RootClaimOperation Operation { get; }
    public RootWriterBoundary WriterBoundary { get; }
    public ReadOnlyCollection<RootIdentitySnapshot> WriteRoots { get; }
}

/// <summary>
/// Persistent metadata only; no descriptor/name/layout copy. Survives normal
/// lease disposal. Transfer/deletion/migration need future explicit verification.
/// </summary>
public sealed record SpaceRootOwnership
{
    public SpaceRootOwnership(SpaceId spaceId, RootIdentitySnapshot root, string descriptorSha256)
    {
        if (!spaceId.IsAssigned)
        {
            throw new ArgumentException("space.id_empty", nameof(spaceId));
        }

        ArgumentNullException.ThrowIfNull(root);
        SpaceId = spaceId;
        Root = root;
        DescriptorSha256 = SpaceDescriptorContract.RequireSha256(descriptorSha256);
    }

    public SpaceId SpaceId { get; }
    public RootIdentitySnapshot Root { get; }
    public string DescriptorSha256 { get; }
}

/// <summary>Process epoch is separate from persistent ownership; no TTL/PID takeover.</summary>
public sealed record RootClaimLeaseReference
{
    public RootClaimLeaseReference(Guid claimId, Guid processEpoch, SpaceId spaceId, RootIdentity rootIdentity)
    {
        if (claimId == Guid.Empty || processEpoch == Guid.Empty || !spaceId.IsAssigned)
        {
            throw new ArgumentException("space.lease_identity");
        }

        ArgumentNullException.ThrowIfNull(rootIdentity);
        ClaimId = claimId;
        ProcessEpoch = processEpoch;
        SpaceId = spaceId;
        RootIdentity = rootIdentity;
    }

    public Guid ClaimId { get; }
    public Guid ProcessEpoch { get; }
    public SpaceId SpaceId { get; }
    public RootIdentity RootIdentity { get; }
}

/// <summary>
/// Pure model of an already-read registry, never a live registry implementation.
/// Missing/corrupt state cannot be replaced by an empty Ready snapshot on open.
/// </summary>
public sealed class RootClaimRegistrySnapshot
{
    public RootClaimRegistrySnapshot(
        RootClaimRegistryState state,
        long generation,
        IEnumerable<SpaceRootOwnership> ownerships,
        IEnumerable<RootClaimLeaseReference> liveClaims)
    {
        ArgumentNullException.ThrowIfNull(ownerships);
        ArgumentNullException.ThrowIfNull(liveClaims);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        SpaceRootOwnership[] owners = ownerships.ToArray();
        RootClaimLeaseReference[] claims = liveClaims.ToArray();
        if (owners.Any(o => o is null) || claims.Any(c => c is null))
        {
            throw new ArgumentException("space.registry_null_entry");
        }

        State = state;
        Generation = generation;
        Ownerships = Array.AsReadOnly(owners);
        LiveClaims = Array.AsReadOnly(claims);
    }

    public RootClaimRegistryState State { get; }
    public long Generation { get; }
    public ReadOnlyCollection<SpaceRootOwnership> Ownerships { get; }
    public ReadOnlyCollection<RootClaimLeaseReference> LiveClaims { get; }

    /// <summary>
    /// Model-only release of the exact claim and epoch; preserves ALL ownership.
    /// Real Dispose must apply this under the registry lock and release only its
    /// owned process-lifetime lease file. This does not prove another claim stale.
    /// </summary>
    public RootClaimRegistrySnapshot WithoutLiveClaim(RootClaimLeaseReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!LiveClaims.Contains(reference))
        {
            return this;
        }

        return new RootClaimRegistrySnapshot(
            State,
            checked(Generation + 1),
            Ownerships,
            LiveClaims.Where(c => c != reference));
    }
}

public interface IRootClaimLease : IDisposable, IAsyncDisposable
{
    SpaceContext Context { get; }
    RootClaimLeaseReference Reference { get; }
}

/// <summary>
/// Future implementation: stable current-user-scope namespace independent of
/// writer protocol version; one SHORT FileShare.None registry lock covers refresh
/// of every physical identity/ancestor chain, conflict checks, insert and atomic
/// JSON/generation update. Re-read the authoritative descriptor and hash its raw
/// bytes; caller-supplied context/evidence alone is not permission to acquire.
/// A separate process-lifetime exclusive lease file proves
/// live/stale status. No PID/TTL-only takeover, directory-handle writer lock,
/// SQLite EXCLUSIVE lock or named mutex held across await. Registry is JSON
/// metadata, not the Windows registry. Do not initialize paths/OS state here.
/// </summary>
public interface IRootClaimCoordinator
{
    ValueTask<IRootClaimLease> AcquireAsync(
        RootClaimRequest request,
        CancellationToken cancellationToken);
}
