using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisPersistenceRowException(
    string code,
    string detail) : Exception(detail)
{
    public string Code { get; } = code;
}

internal static class AnalysisPersistenceRowCodec
{
    public const int CurrentSchemaVersion = 1;

    public const string InvalidSchema =
        "analysis.persistence.row.invalid_schema";
    public const string InvalidIdentity =
        "analysis.persistence.row.invalid_identity";
    public const string InvalidHash =
        "analysis.persistence.row.invalid_hash";
    public const string InvalidPayload =
        "analysis.persistence.row.invalid_payload";

    public static void RequireSchema(int schemaVersion)
    {
        if (schemaVersion != CurrentSchemaVersion)
            throw Invalid("Unsupported analysis persistence row schema.");
    }

    public static Guid RequireGuid(Guid value, string field)
    {
        if (value == Guid.Empty)
            throw Invalid($"{field} must be a non-empty GUID.");
        return value;
    }

    public static Guid? RequireOptionalGuid(Guid? value, string field)
    {
        if (value == Guid.Empty)
            throw Invalid($"{field} cannot be an empty GUID.");
        return value;
    }

    public static Guid RequireRequiredGuid(
        Guid? value,
        string field) =>
        value is Guid actual
            ? RequireGuid(actual, field)
            : throw InvalidIdentityFailure($"{field} is required.");

    public static string RequireText(
        string? value,
        string field,
        int maximumLength = 1024)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maximumLength
            || value.Any(char.IsControl))
        {
            throw Invalid($"{field} is not valid persisted text.");
        }
        return value;
    }

    public static string RequireSha256(string? value, string field)
    {
        if (value is not { Length: 64 } || !value.All(Uri.IsHexDigit))
            throw InvalidHashFailure($"{field} must be a full SHA-256.");
        return value.ToUpperInvariant();
    }

    public static DateTimeOffset RequireUtc(
        DateTimeOffset value,
        string field)
    {
        if (value == default)
            throw Invalid($"{field} must be a real timestamp.");
        return value.ToUniversalTime();
    }

    public static DateTimeOffset? RequireOptionalUtc(
        DateTimeOffset? value,
        string field)
    {
        if (value is null)
            return null;
        if (value.Value == default)
            throw Invalid($"{field} cannot be the default timestamp.");
        return value.Value.ToUniversalTime();
    }

    public static DateTimeOffset RequireRequiredUtc(
        DateTimeOffset? value,
        string field) =>
        value is DateTimeOffset actual
            ? RequireUtc(actual, field)
            : throw Invalid($"{field} is required.");

    public static int Utf8ByteCount(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new UTF8Encoding(false, true).GetByteCount(value);
    }

    public static string Sha256Utf8(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        byte[] bytes = new UTF8Encoding(false, true).GetBytes(value);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static void RequireUtf8Hash(
        string value,
        int expectedBytes,
        string expectedSha256,
        string field)
    {
        if (expectedBytes < 0
            || Utf8ByteCount(value) != expectedBytes
            || !string.Equals(
                Sha256Utf8(value),
                RequireSha256(expectedSha256, $"{field} SHA-256"),
                StringComparison.Ordinal))
        {
            throw InvalidHashFailure(
                $"{field} byte count or SHA-256 does not match.");
        }
    }

    public static LocatorColumns EncodeLocator(AnalysisLocator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        return locator switch
        {
            AnalysisWholeAssetLocator => new(
                AnalysisLocatorKind.WholeAsset,
                string.Empty),
            AnalysisPageRegionLocator page => new(
                AnalysisLocatorKind.PageRegion,
                string.Join(
                    '|',
                    page.PageId.ToString("N"),
                    Int(page.Left),
                    Int(page.Top),
                    Int(page.Width),
                    Int(page.Height))),
            AnalysisAudioRangeLocator audio => new(
                AnalysisLocatorKind.AudioRange,
                string.Join(
                    '|',
                    audio.TrackId.ToString("N"),
                    Long(audio.StartMilliseconds),
                    Long(audio.EndMilliseconds))),
            AnalysisFaceRegionLocator face => new(
                AnalysisLocatorKind.FaceRegion,
                string.Join(
                    '|',
                    face.PageId.ToString("N"),
                    Int(face.FaceOrdinal),
                    Int(face.Left),
                    Int(face.Top),
                    Int(face.Width),
                    Int(face.Height))),
            _ => throw Invalid(
                "Unsupported analysis locator type.")
        };
    }

    public static AnalysisLocator DecodeLocator(
        AnalysisLocatorKind kind,
        string? data)
    {
        if (!Enum.IsDefined(kind))
            throw Invalid("Stored analysis locator kind is invalid.");
        string value = data ?? string.Empty;
        string[] parts = value.Split('|');
        return kind switch
        {
            AnalysisLocatorKind.WholeAsset when parts is [""] =>
                AnalysisWholeAssetLocator.Instance,
            AnalysisLocatorKind.PageRegion when parts.Length == 5 =>
                new AnalysisPageRegionLocator(
                    ParseGuid(parts[0], "pageId"),
                    ParseInt(parts[1], "left"),
                    ParseInt(parts[2], "top"),
                    ParseInt(parts[3], "width"),
                    ParseInt(parts[4], "height")),
            AnalysisLocatorKind.AudioRange when parts.Length == 3 =>
                new AnalysisAudioRangeLocator(
                    ParseGuid(parts[0], "trackId"),
                    ParseLong(parts[1], "startMilliseconds"),
                    ParseLong(parts[2], "endMilliseconds")),
            AnalysisLocatorKind.FaceRegion when parts.Length == 6 =>
                new AnalysisFaceRegionLocator(
                    ParseGuid(parts[0], "pageId"),
                    ParseInt(parts[1], "faceOrdinal"),
                    ParseInt(parts[2], "left"),
                    ParseInt(parts[3], "top"),
                    ParseInt(parts[4], "width"),
                    ParseInt(parts[5], "height")),
            _ => throw Invalid(
                "Stored analysis locator payload is malformed.")
        };
    }

    public static string EncodeCapabilities(
        IEnumerable<AnalysisCapability> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        AnalysisCapability[] values = capabilities
            .Distinct()
            .OrderBy(value => value)
            .ToArray();
        if (values.Length == 0
            || values.Any(value => !Enum.IsDefined(value)))
        {
            throw Invalid("Stored analysis capabilities are invalid.");
        }
        return string.Join(',', values.Select(value => value.ToString()));
    }

    public static IReadOnlyList<AnalysisCapability> DecodeCapabilities(
        string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw Invalid("Stored analysis capabilities cannot be empty.");
        string[] parts = value.Split(',');
        var parsed = new List<AnalysisCapability>(parts.Length);
        foreach (string part in parts)
        {
            if (!Enum.TryParse(part, ignoreCase: false, out AnalysisCapability item)
                || !Enum.IsDefined(item)
                || item.ToString() != part)
            {
                throw Invalid("Stored analysis capability is invalid.");
            }
            parsed.Add(item);
        }
        AnalysisCapability[] ordered = parsed
            .Distinct()
            .OrderBy(item => item)
            .ToArray();
        if (ordered.Length != parsed.Count
            || !parsed.SequenceEqual(ordered))
        {
            throw Invalid(
                "Stored analysis capabilities are not canonical and unique.");
        }
        return Array.AsReadOnly(ordered);
    }

    public static string EncodeGuids(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Guid[] values = ids.ToArray();
        if (values.Any(value => value == Guid.Empty)
            || values.Distinct().Count() != values.Length
            || !values.SequenceEqual(values.OrderBy(value => value)))
        {
            throw Invalid("Stored analysis ID list is not canonical.");
        }
        return string.Join(',', values.Select(value => value.ToString("N")));
    }

    public static IReadOnlyList<Guid> DecodeGuids(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return Array.Empty<Guid>();
        string[] parts = value.Split(',');
        var parsed = new List<Guid>(parts.Length);
        foreach (string part in parts)
        {
            parsed.Add(ParseGuid(part, "artifactParentId"));
        }
        if (parsed.Distinct().Count() != parsed.Count
            || !parsed.SequenceEqual(parsed.OrderBy(value => value)))
        {
            throw Invalid("Stored analysis ID list is not canonical.");
        }
        return Array.AsReadOnly(parsed.ToArray());
    }

    public static AnalysisPersistenceRowException Invalid(string detail) =>
        new(InvalidPayload, detail);

    public static AnalysisPersistenceRowException InvalidHashFailure(
        string detail) =>
        new(InvalidHash, detail);

    public static AnalysisPersistenceRowException InvalidIdentityFailure(
        string detail) =>
        new(InvalidIdentity, detail);

    private static string Int(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string Long(long value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static int ParseInt(string value, string field) =>
        int.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int parsed)
            ? parsed
            : throw Invalid($"{field} is not a stored integer.");

    private static long ParseLong(string value, string field) =>
        long.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out long parsed)
            ? parsed
            : throw Invalid($"{field} is not a stored integer.");

    private static Guid ParseGuid(string value, string field) =>
        Guid.TryParseExact(value, "N", out Guid parsed)
            ? RequireGuid(parsed, field)
            : throw Invalid($"{field} is not a stored GUID.");
}

internal readonly record struct LocatorColumns(
    AnalysisLocatorKind Kind,
    string Data);
