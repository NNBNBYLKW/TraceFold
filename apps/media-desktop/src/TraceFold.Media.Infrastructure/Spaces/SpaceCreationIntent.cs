using System.Globalization;
using System.Text;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Per-space initialization journal, not a descriptor/ownership authority.
/// Registration never implies ready. Missing/corrupt/incomplete state prevents
/// ordinary OpenExistingSpace, including after initializer disposal or crash.
/// Only the exact still-live initializer lease may publish ready. No DB/copy
/// validation, recovery takeover, deletion or descriptor duplication here.
/// </summary>
internal static class SpaceCreationIntent
{
    internal const string FileName = "space.initialization";
    private const string Header = "tracefold-space-initialization:1";

    public static void CreateIncomplete(RootIdentitySnapshot root, RootClaimLeaseReference reference,
        string descriptorHash, ICollection<string> knownOwnedPaths)
    {
        string path = Path.Combine(root.CanonicalPath, FileName);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        knownOwnedPaths.Add(path);
        stream.Write(Encode("incomplete", reference, descriptorHash));
        stream.Flush(flushToDisk: true);
    }

    public static void RequireReady(SpaceContext context)
    {
        if (Read(context).State != "ready")
        {
            throw new SpaceInitializationException("space.initialization_incomplete");
        }
    }

    public static void MarkReady(SpaceContext context, RootClaimLeaseReference reference)
    {
        Journal current = Read(context);
        if (current.Reference != reference)
        {
            throw new SpaceInitializationException("space.initializer_reference_mismatch");
        }

        if (current.State == "ready")
        {
            return;
        }

        string target = Path.Combine(context.DataRoot.CanonicalPath, FileName);
        // Exact current live initializer and resolved root checked by caller
        // under registry lock. On failure, typed publication facts distinguish
        // old/incomplete, new/ready, missing and unknown actual journal bytes.
        SpaceMetadataPublication.Publish(target, current.RawBytes,
            Encode("ready", reference, context.DescriptorSha256));
    }

    // Observation only. Recovery still requires the private held namespace,
    // current ownership, physical root and verified databases before MarkReady.
    internal static RootClaimLeaseReference ReadInitializerReference(SpaceContext context) => Read(context).Reference;

    internal static RootClaimLeaseReference ReadReadyReference(
        RootIdentity rootIdentity,
        SpaceId spaceId,
        string descriptorHash,
        ReadOnlyMemory<byte> bytes) =>
        Parse(
            rootIdentity,
            spaceId,
            descriptorHash,
            bytes,
            requireReady: true)
            .Reference;

    internal static byte[] CreateReadyBytes(
        RootClaimLeaseReference reference,
        string descriptorHash) =>
        Encode("ready", reference, descriptorHash);

    private static byte[] Encode(string state, RootClaimLeaseReference reference, string hash) =>
        Encoding.ASCII.GetBytes(string.Join('\n', Header, state, reference.SpaceId.ToString(),
            reference.RootIdentity.VolumeSerialNumber.ToString("X16", CultureInfo.InvariantCulture),
            reference.RootIdentity.FileId, hash, reference.ClaimId.ToString("D"),
            reference.ProcessEpoch.ToString("D"), ""));

    private static Journal Read(SpaceContext context)
    {
        try
        {
            byte[] bytes = SpaceRegistryFile.ReadFile(Path.Combine(context.DataRoot.CanonicalPath, FileName), 4096);
            return Parse(
                context.DataRoot.Identity,
                context.SpaceId,
                context.DescriptorSha256,
                bytes,
                requireReady: false);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException
            or FormatException or SpaceClaimException or UnauthorizedAccessException)
        {
            throw new SpaceInitializationException("space.initialization_unknown", exception);
        }
    }

    private static Journal Parse(
        RootIdentity rootIdentity,
        SpaceId spaceId,
        string descriptorHash,
        ReadOnlyMemory<byte> bytes,
        bool requireReady)
    {
        try
        {
            string[] fields = new UTF8Encoding(false, true)
                .GetString(bytes.Span)
                .Split('\n');
            if (fields.Length != 9 || fields[0] != Header || fields[1] is not ("incomplete" or "ready")
                || fields[8] != "" || !SpaceId.TryParse(fields[2], out SpaceId id)
                || fields[3].Length != 16
                || !ulong.TryParse(fields[3], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong serial)
                || !TryGuid(fields[6], out Guid claim) || !TryGuid(fields[7], out Guid epoch))
            {
                throw new SpaceInitializationException("space.initialization_unknown");
            }

            var identity = new RootIdentity(serial, fields[4]);
            if (id != spaceId || identity != rootIdentity
                || fields[5] != descriptorHash
                || requireReady && fields[1] != "ready")
            {
                throw new SpaceInitializationException("space.initialization_identity_or_hash_conflict");
            }

            return new Journal(
                fields[1],
                new RootClaimLeaseReference(
                    claim,
                    epoch,
                    id,
                    identity),
                bytes.ToArray());
        }
        catch (Exception exception) when (exception is IOException or ArgumentException
            or FormatException or SpaceClaimException or UnauthorizedAccessException)
        {
            throw new SpaceInitializationException("space.initialization_unknown", exception);
        }
    }

    private static bool TryGuid(string text, out Guid value) =>
        Guid.TryParseExact(text, "D", out value) && value != Guid.Empty && text == value.ToString("D");

    private sealed record Journal(string State, RootClaimLeaseReference Reference, byte[] RawBytes);
}
