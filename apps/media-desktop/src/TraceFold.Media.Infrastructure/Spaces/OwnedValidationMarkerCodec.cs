using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public enum OwnedValidationLaunchMode { Legacy, Managed }

/// <summary>Signed input data only. This is neither physical proof nor a writer capability.</summary>
public sealed record OwnedValidationMarker(Guid ScopeId, string NamespaceName, string SandboxRootLocator,
    RootIdentity SandboxRootIdentity, string Sid, OwnedValidationLaunchMode Mode, SpaceId? ManagedSpaceId);

/// <summary>
/// Pure, bounded schema-1 transport. It never reads environment variables, SID,
/// files or native state. A later explicit factory must verify the actual user,
/// sandbox identity/ancestry and every write target before granting any session.
/// </summary>
public static class OwnedValidationMarkerCodec
{
    public const string MarkerArgument = "--owned-validation-marker";
    public const string TokenEnvironmentVariable = "TRACEFOLD_DESKTOP_OWNED_VALIDATION_TOKEN";
    public const int SchemaVersion = 1;
    private const int MaximumEncodedLength = 24576;
    private static readonly string[] Fields = ["schema", "scopeId", "namespace", "sandboxRootLocator",
        "sandboxRootIdentity", "sid", "mode", "managedSpaceId", "proof"];

    /// <summary>Fixture transport signing only; a valid MAC does not authorize any path.</summary>
    public static string EncodeForOwnedFixture(OwnedValidationMarker marker, string token)
    {
        Validate(marker);
        byte[] key = Token(token);
        try
        {
            string proof = Base64Url(HMACSHA256.HashData(key, Serialize(marker, null)));
            string result = Base64Url(Serialize(marker, proof));
            if (result.Length > MaximumEncodedLength) throw Invalid();
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static OwnedValidationMarker DecodeAndVerify(string encodedMarker, string token)
    {
        byte[] key = Token(token);
        try
        {
            byte[] raw = Decode(encodedMarker, MaximumEncodedLength, "space.owned_validation_invalid_marker");
            using JsonDocument document = JsonDocument.Parse(raw, new JsonDocumentOptions
                { MaxDepth = 5, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            JsonElement root = document.RootElement;
            RequireFields(root, Fields);
            if (!root.GetProperty("schema").TryGetInt32(out int schema) || schema != SchemaVersion) throw Invalid();
            string scopeText = RequiredString(root, "scopeId");
            if (!Guid.TryParseExact(scopeText, "N", out Guid scope) || scope == Guid.Empty
                || scopeText != scope.ToString("N")) throw Invalid();
            JsonElement identity = root.GetProperty("sandboxRootIdentity");
            RequireFields(identity, ["volumeSerialNumber", "fileId"]);
            if (!identity.GetProperty("volumeSerialNumber").TryGetUInt64(out ulong serial)) throw Invalid();
            string fileId = RequiredString(identity, "fileId");
            if (fileId != fileId.ToUpperInvariant()) throw Invalid();
            string modeText = RequiredString(root, "mode");
            OwnedValidationLaunchMode mode = modeText switch
            {
                "Legacy" => OwnedValidationLaunchMode.Legacy,
                "Managed" => OwnedValidationLaunchMode.Managed,
                _ => throw Invalid()
            };
            JsonElement idElement = root.GetProperty("managedSpaceId");
            SpaceId? spaceId = null;
            if (idElement.ValueKind != JsonValueKind.Null)
            {
                if (idElement.ValueKind != JsonValueKind.String
                    || !SpaceId.TryParse(idElement.GetString(), out SpaceId parsed)) throw Invalid();
                spaceId = parsed;
            }
            var marker = new OwnedValidationMarker(scope, RequiredString(root, "namespace"),
                RequiredString(root, "sandboxRootLocator"), new RootIdentity(serial, fileId),
                RequiredString(root, "sid"), mode, spaceId);
            Validate(marker);
            string proof = RequiredString(root, "proof");
            byte[] supplied = Decode(proof, 43, "space.owned_validation_invalid_marker");
            if (supplied.Length != 32 || !raw.AsSpan().SequenceEqual(Serialize(marker, proof))) throw Invalid();

            // The proof is last in the strict canonical transport. Sign the exact
            // incoming unsigned UTF-8 bytes, never a reordered/deserialized payload.
            byte[] suffix = Encoding.UTF8.GetBytes(",\"proof\":\"" + proof + "\"}");
            int unsignedPrefixLength = raw.Length - suffix.Length;
            if (unsignedPrefixLength <= 1 || !raw.AsSpan(unsignedPrefixLength).SequenceEqual(suffix)) throw Invalid();
            byte[] unsigned = new byte[unsignedPrefixLength + 1];
            raw.AsSpan(0, unsignedPrefixLength).CopyTo(unsigned);
            unsigned[^1] = (byte)'}';
            if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, unsigned), supplied))
                throw new SpaceClaimException("space.owned_validation_proof_mismatch");
            return marker;
        }
        catch (SpaceClaimException) { throw; }
        catch (Exception exception) when (exception is JsonException or ArgumentException
            or InvalidOperationException or OverflowException or FormatException)
        {
            // Never put marker/token text or a parser's input excerpts in the error.
            throw Invalid();
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void Validate(OwnedValidationMarker marker)
    {
        if (marker is null || marker.ScopeId == Guid.Empty || marker.SandboxRootIdentity is null
            || string.IsNullOrWhiteSpace(marker.NamespaceName) || marker.NamespaceName.Length > 64
            || marker.NamespaceName.Contains("..", StringComparison.Ordinal)
            || marker.NamespaceName.EndsWith('.')
            || marker.NamespaceName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
            || string.IsNullOrWhiteSpace(marker.SandboxRootLocator) || marker.SandboxRootLocator.Length > 4096
            || marker.SandboxRootLocator.Contains('\0') || !Path.IsPathFullyQualified(marker.SandboxRootLocator)
            || !CanonicalSid(marker.Sid) || !Enum.IsDefined(marker.Mode)
            || (marker.Mode == OwnedValidationLaunchMode.Legacy ? marker.ManagedSpaceId is not null
                : marker.ManagedSpaceId is not { IsAssigned: true })) throw Invalid();
        string stem = marker.NamespaceName.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && stem[3] is >= '1' and <= '9'
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))))
            throw Invalid();
    }

    private static bool CanonicalSid(string sid)
    {
        if (string.IsNullOrWhiteSpace(sid)) return false;
        string[] parts = sid.Split('-');
        if (parts.Length is < 4 or > 18 || parts[0] != "S" || parts[1] != "1") return false;
        for (int i = 2; i < parts.Length; i++)
        {
            if (!ulong.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out ulong value)
                || value.ToString(CultureInfo.InvariantCulture) != parts[i]
                || value > (i == 2 ? 0xFFFFFFFFFFFFUL : uint.MaxValue)) return false;
        }
        return true;
    }

    private static byte[] Serialize(OwnedValidationMarker marker, string? proof)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", SchemaVersion);
            writer.WriteString("scopeId", marker.ScopeId.ToString("N"));
            writer.WriteString("namespace", marker.NamespaceName);
            writer.WriteString("sandboxRootLocator", marker.SandboxRootLocator);
            writer.WriteStartObject("sandboxRootIdentity");
            writer.WriteNumber("volumeSerialNumber", marker.SandboxRootIdentity.VolumeSerialNumber);
            writer.WriteString("fileId", marker.SandboxRootIdentity.FileId);
            writer.WriteEndObject();
            writer.WriteString("sid", marker.Sid);
            writer.WriteString("mode", marker.Mode.ToString());
            if (marker.ManagedSpaceId is { } id) writer.WriteString("managedSpaceId", id.ToString());
            else writer.WriteNull("managedSpaceId");
            if (proof is not null) writer.WriteString("proof", proof);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void RequireFields(JsonElement element, string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.EnumerateObject().Select(property => property.Name).SequenceEqual(fields)) throw Invalid();
    }

    private static string RequiredString(JsonElement element, string name) =>
        element.GetProperty(name).ValueKind == JsonValueKind.String
            ? element.GetProperty(name).GetString() ?? throw Invalid() : throw Invalid();

    private static byte[] Token(string token)
    {
        byte[] bytes = Decode(token, 43, "space.owned_validation_invalid_token");
        if (bytes.Length != 32)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new SpaceClaimException("space.owned_validation_invalid_token");
        }
        return bytes;
    }

    private static byte[] Decode(string text, int maximumLength, string code)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maximumLength || text.Length % 4 == 1
            || text.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new SpaceClaimException(code);
        try
        {
            byte[] bytes = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/')
                + new string('=', (4 - text.Length % 4) % 4));
            if (Base64Url(bytes) != text) throw new SpaceClaimException(code);
            return bytes;
        }
        catch (FormatException) { throw new SpaceClaimException(code); }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static SpaceClaimException Invalid() => new("space.owned_validation_invalid_marker");
}
