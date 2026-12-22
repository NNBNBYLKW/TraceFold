using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Spaces;

/// <summary>Windows volume serial + FILE_ID_128, never a path hash or writer lock.</summary>
public sealed record RootIdentity
{
    public RootIdentity(ulong volumeSerialNumber, string fileId)
    {
        ArgumentNullException.ThrowIfNull(fileId);
        if (fileId.Length != 32 || !fileId.All(Uri.IsHexDigit)
            || fileId.All(c => c == '0'))
        {
            throw new ArgumentException("space.physical_identity", nameof(fileId));
        }

        VolumeSerialNumber = volumeSerialNumber;
        FileId = fileId.ToUpperInvariant();
    }

    public ulong VolumeSerialNumber { get; }
    public string FileId { get; }
}

/// <summary>
/// Resolver-supplied evidence, not obtained or verified by this pure model.
/// Ancestors must include the complete physical ancestor chain to the volume
/// root, after resolving aliases. An unverified chain always fails closed.
/// A future coordinator must refresh ALL existing roots under its registry lock.
/// </summary>
public sealed class RootIdentitySnapshot
{
    public RootIdentitySnapshot(
        RootIdentity identity,
        string canonicalPath,
        IEnumerable<RootIdentity> ancestorIdentities,
        bool ancestryVerified)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalPath);
        ArgumentNullException.ThrowIfNull(ancestorIdentities);
        if (!Path.IsPathFullyQualified(canonicalPath))
        {
            throw new ArgumentException("space.absolute_root_required", nameof(canonicalPath));
        }

        RootIdentity[] ancestors = ancestorIdentities.ToArray();
        if (ancestors.Any(a => a is null || a == identity)
            || ancestors.Distinct().Count() != ancestors.Length)
        {
            throw new ArgumentException("space.physical_ancestry", nameof(ancestorIdentities));
        }

        Identity = identity;
        CanonicalPath = canonicalPath;
        AncestorIdentities = Array.AsReadOnly(ancestors);
        AncestryVerified = ancestryVerified;
    }

    public RootIdentity Identity { get; }
    public string CanonicalPath { get; }
    public ReadOnlyCollection<RootIdentity> AncestorIdentities { get; }
    public bool AncestryVerified { get; }
}
