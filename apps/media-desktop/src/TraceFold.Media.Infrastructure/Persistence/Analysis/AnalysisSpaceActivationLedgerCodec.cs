using System.Globalization;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisSpaceActivationLedgerException(
    string code,
    string detail) : Exception(detail)
{
    public string Code { get; } = code;
}

internal enum AnalysisSpaceActivationAppendStatus
{
    Appended,
    Replayed,
    Conflict
}

internal sealed class AnalysisSpaceActivationCandidate
{
    internal AnalysisSpaceActivationCandidate(
        Guid eventId,
        string userScope,
        SpaceId spaceId,
        string descriptorSha256,
        RootClaimLeaseReference leaseReference,
        DateTimeOffset canonicalUtc,
        string nonce,
        string registryRawSha256,
        long registryGeneration)
    {
        if (eventId == Guid.Empty
            || !spaceId.IsAssigned
            || leaseReference is null
            || leaseReference.SpaceId != spaceId
            || registryGeneration < 0)
        {
            throw AnalysisSpaceActivationLedgerCodec.Invalid(
                "Space activation candidate identity is invalid.");
        }
        EventId = eventId;
        UserScope =
            AnalysisSpaceActivationLedgerCodec.RequireUserScope(
                userScope);
        SpaceId = spaceId;
        DescriptorSha256 =
            AnalysisSpaceActivationLedgerCodec.RequireSha256(
                descriptorSha256,
                "activation.descriptorSha256");
        LeaseReference = leaseReference;
        CanonicalUtc =
            AnalysisSpaceActivationLedgerCodec.RequireCanonicalUtc(
                canonicalUtc,
                "activation.canonicalUtc");
        Nonce = AnalysisSpaceActivationLedgerCodec.RequireNonce(nonce);
        RegistryRawSha256 =
            AnalysisSpaceActivationLedgerCodec.RequireSha256(
                registryRawSha256,
                "activation.registryRawSha256");
        RegistryGeneration = registryGeneration;
    }

    public Guid EventId { get; }
    public string UserScope { get; }
    public SpaceId SpaceId { get; }
    public string DescriptorSha256 { get; }
    public RootClaimLeaseReference LeaseReference { get; }
    public DateTimeOffset CanonicalUtc { get; }
    public string Nonce { get; }
    public string RegistryRawSha256 { get; }
    public long RegistryGeneration { get; }
}

internal sealed class AnalysisSpaceActivationEvent
{
    private AnalysisSpaceActivationEvent(
        long sequence,
        Guid eventId,
        string userScope,
        SpaceId spaceId,
        string descriptorSha256,
        RootClaimLeaseReference leaseReference,
        DateTimeOffset canonicalUtc,
        string nonce,
        string registryRawSha256,
        long registryGeneration)
    {
        if (sequence <= 0
            || eventId == Guid.Empty
            || !spaceId.IsAssigned
            || leaseReference is null
            || leaseReference.SpaceId != spaceId
            || registryGeneration < 0)
        {
            throw AnalysisSpaceActivationLedgerCodec.Invalid(
                "Space activation event identity is invalid.");
        }
        Sequence = sequence;
        EventId = eventId;
        UserScope =
            AnalysisSpaceActivationLedgerCodec.RequireUserScope(
                userScope);
        SpaceId = spaceId;
        DescriptorSha256 =
            AnalysisSpaceActivationLedgerCodec.RequireSha256(
                descriptorSha256,
                "activation.descriptorSha256");
        LeaseReference = leaseReference;
        CanonicalUtc =
            AnalysisSpaceActivationLedgerCodec.RequireCanonicalUtc(
                canonicalUtc,
                "activation.canonicalUtc");
        Nonce = AnalysisSpaceActivationLedgerCodec.RequireNonce(nonce);
        RegistryRawSha256 =
            AnalysisSpaceActivationLedgerCodec.RequireSha256(
                registryRawSha256,
                "activation.registryRawSha256");
        RegistryGeneration = registryGeneration;
        RecordSha256 =
            AnalysisSpaceActivationLedgerCodec.ComputeEventSha256(this);
    }

    public long Sequence { get; }
    public Guid EventId { get; }
    public string UserScope { get; }
    public SpaceId SpaceId { get; }
    public string DescriptorSha256 { get; }
    public RootClaimLeaseReference LeaseReference { get; }
    public DateTimeOffset CanonicalUtc { get; }
    public string Nonce { get; }
    public string RegistryRawSha256 { get; }
    public long RegistryGeneration { get; }
    public string RecordSha256 { get; }

    internal static AnalysisSpaceActivationEvent Create(
        long sequence,
        AnalysisSpaceActivationCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return new(
            sequence,
            candidate.EventId,
            candidate.UserScope,
            candidate.SpaceId,
            candidate.DescriptorSha256,
            candidate.LeaseReference,
            candidate.CanonicalUtc,
            candidate.Nonce,
            candidate.RegistryRawSha256,
            candidate.RegistryGeneration);
    }

    internal static AnalysisSpaceActivationEvent Restore(
        long sequence,
        Guid eventId,
        string userScope,
        SpaceId spaceId,
        string descriptorSha256,
        RootClaimLeaseReference leaseReference,
        DateTimeOffset canonicalUtc,
        string nonce,
        string registryRawSha256,
        long registryGeneration,
        string recordSha256)
    {
        var value = new AnalysisSpaceActivationEvent(
            sequence,
            eventId,
            userScope,
            spaceId,
            descriptorSha256,
            leaseReference,
            canonicalUtc,
            nonce,
            registryRawSha256,
            registryGeneration);
        if (!string.Equals(
                value.RecordSha256,
                AnalysisSpaceActivationLedgerCodec.RequireSha256(
                    recordSha256,
                    "activation.recordSha256",
                    requireCanonical: true),
                StringComparison.Ordinal))
        {
            throw AnalysisSpaceActivationLedgerCodec.InvalidHash(
                "Stored space activation event hash does not match.");
        }
        return value;
    }
}

internal sealed class AnalysisSpaceActivationLedger
{
    private AnalysisSpaceActivationLedger(
        string userScope,
        IReadOnlyList<AnalysisSpaceActivationEvent> events)
    {
        UserScope =
            AnalysisSpaceActivationLedgerCodec.RequireUserScope(
                userScope);
        if (events is null
            || events.Count
                > AnalysisSpaceActivationLedgerCodec.MaximumEvents)
        {
            throw AnalysisSpaceActivationLedgerCodec.Invalid(
                "Space activation ledger event count is invalid.");
        }

        AnalysisSpaceActivationEvent[] snapshot = events.ToArray();
        var eventIds = new HashSet<Guid>();
        var spaceIds = new HashSet<Guid>();
        for (int index = 0; index < snapshot.Length; index++)
        {
            AnalysisSpaceActivationEvent item = snapshot[index]
                ?? throw AnalysisSpaceActivationLedgerCodec.Invalid(
                    "Space activation ledger contains a null event.");
            if (!string.Equals(
                    item.UserScope,
                    UserScope,
                    StringComparison.Ordinal)
                || item.Sequence != index + 1L
                || !eventIds.Add(item.EventId)
                || !spaceIds.Add(item.SpaceId.Value))
            {
                throw AnalysisSpaceActivationLedgerCodec.Invalid(
                    "Space activation ledger sequence/scope/identity is invalid.");
            }
        }
        SchemaVersion =
            AnalysisSpaceActivationLedgerCodec.CurrentSchemaVersion;
        Events = Array.AsReadOnly(snapshot);
        LedgerSha256 =
            AnalysisSpaceActivationLedgerCodec.ComputeLedgerSha256(
                this);
    }

    public int SchemaVersion { get; }
    public string UserScope { get; }
    public IReadOnlyList<AnalysisSpaceActivationEvent> Events { get; }
    public string LedgerSha256 { get; }

    internal static AnalysisSpaceActivationLedger Create(
        string userScope,
        IEnumerable<AnalysisSpaceActivationEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return new(userScope, events.ToArray());
    }

    internal static AnalysisSpaceActivationLedger CreateEmpty(
        string userScope) =>
        new(
            userScope,
            Array.Empty<AnalysisSpaceActivationEvent>());

    internal static AnalysisSpaceActivationLedger Restore(
        string userScope,
        IReadOnlyList<AnalysisSpaceActivationEvent> events,
        string ledgerSha256)
    {
        var value = new AnalysisSpaceActivationLedger(
            userScope,
            events ?? throw AnalysisSpaceActivationLedgerCodec.Invalid(
                "Space activation ledger events are missing."));
        if (!string.Equals(
                value.LedgerSha256,
                AnalysisSpaceActivationLedgerCodec.RequireSha256(
                    ledgerSha256,
                    "activation.ledgerSha256",
                    requireCanonical: true),
                StringComparison.Ordinal))
        {
            throw AnalysisSpaceActivationLedgerCodec.InvalidHash(
                "Stored space activation ledger hash does not match.");
        }
        return value;
    }

}

internal sealed record AnalysisSpaceActivationAppendResult(
    AnalysisSpaceActivationAppendStatus Status,
    AnalysisSpaceActivationLedger Ledger,
    AnalysisSpaceActivationEvent? Event,
    string? ReasonCode);

internal static class AnalysisSpaceActivationLedgerCodec
{
    public const int CurrentSchemaVersion = 1;
    public const int MaximumEvents = 4096;
    public const int MaximumLedgerUtf8Bytes = 4 * 1024 * 1024;
    private const int MaximumUserScopeCharacters = 256;
    private const string EventDigestDomain =
        "tracefold.analysis.space-activation-event.v1";
    private const string LedgerDigestDomain =
        "tracefold.analysis.space-activation-ledger.v1";
    private static readonly UTF8Encoding Utf8 =
        new(false, true);

    public static byte[] Encode(
        AnalysisSpaceActivationLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        if (ledger.SchemaVersion != CurrentSchemaVersion)
        {
            throw Invalid(
                "Unsupported space activation ledger schema.");
        }
        if (!string.Equals(
                ledger.LedgerSha256,
                ComputeLedgerSha256(ledger),
                StringComparison.Ordinal))
        {
            throw InvalidHash(
                "Space activation ledger digest does not match.");
        }
        for (int index = 0; index < ledger.Events.Count; index++)
        {
            AnalysisSpaceActivationEvent item = ledger.Events[index];
            if (!string.Equals(
                    item.RecordSha256,
                    ComputeEventSha256(item),
                    StringComparison.Ordinal))
            {
                throw InvalidHash(
                    "Space activation event digest does not match.");
            }
        }

        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "events",
                    AnalysisCanonicalValue.FromArray(
                        ledger.Events.Select(item =>
                            EventValue(
                                item,
                                includeRecordSha256: true)))),
                Text("ledgerSha256", ledger.LedgerSha256),
                Text(
                    "schemaVersion",
                    ledger.SchemaVersion),
                Text("userScope", ledger.UserScope)
            ]));
        byte[] bytes = Utf8.GetBytes(canonical);
        if (bytes.Length > MaximumLedgerUtf8Bytes)
        {
            throw Limit(
                "Space activation ledger exceeds its UTF-8 size limit.");
        }
        return bytes;
    }

    public static AnalysisSpaceActivationLedger Decode(
        ReadOnlySpan<byte> utf8,
        string expectedUserScope)
    {
        string expectedScope = RequireUserScope(expectedUserScope);
        if (utf8.Length == 0
            || utf8.Length > MaximumLedgerUtf8Bytes)
        {
            throw Limit(
                "Space activation ledger byte length is invalid.");
        }
        string text;
        try
        {
            text = Utf8.GetString(utf8);
        }
        catch (DecoderFallbackException exception)
        {
            throw new AnalysisSpaceActivationLedgerException(
                "space.activation.invalid_utf8",
                exception.Message);
        }

        using JsonDocument document = ParseDocument(text);

        try
        {
            IReadOnlyDictionary<string, JsonElement> root =
                RequireProperties(
                    document.RootElement,
                    "ledger",
                    "events",
                    "ledgerSha256",
                    "schemaVersion",
                    "userScope");
            if (!root["schemaVersion"].TryGetInt32(
                    out int schemaVersion)
                || schemaVersion != CurrentSchemaVersion)
            {
                throw Invalid(
                    "Unsupported space activation ledger schema.");
            }
            string userScope = RequireUserScope(
                RequireString(
                    root["userScope"],
                    "ledger.userScope"));
            if (!string.Equals(
                    userScope,
                    expectedScope,
                    StringComparison.Ordinal))
            {
                throw new AnalysisSpaceActivationLedgerException(
                    "space.activation.user_scope_mismatch",
                    "Space activation ledger user scope does not match the expected caller scope.");
            }
            if (root["events"].ValueKind
                != JsonValueKind.Array)
            {
                throw Invalid(
                    "Space activation ledger events must be an array.");
            }
            JsonElement[] eventElements =
                root["events"].EnumerateArray().ToArray();
            if (eventElements.Length > MaximumEvents)
            {
                throw Limit(
                    "Space activation ledger exceeds its event limit.");
            }

            var events = new List<AnalysisSpaceActivationEvent>(
                eventElements.Length);
            for (int index = 0;
                 index < eventElements.Length;
                 index++)
            {
                events.Add(DecodeEvent(
                    eventElements[index],
                    index + 1L,
                    userScope));
            }
            AnalysisSpaceActivationLedger ledger =
                AnalysisSpaceActivationLedger.Restore(
                    expectedScope,
                    events,
                    RequireString(
                        root["ledgerSha256"],
                        "ledger.ledgerSha256"));
            if (!Encode(ledger).AsSpan().SequenceEqual(utf8))
            {
                throw Invalid(
                    "Space activation ledger is not canonical UTF-8.");
            }
            return ledger;
        }
        catch (AnalysisSpaceActivationLedgerException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AnalysisSpaceActivationLedgerException(
                "space.activation.invalid_ledger",
                exception.Message);
        }
    }

    public static AnalysisSpaceActivationAppendResult Append(
        AnalysisSpaceActivationLedger ledger,
        AnalysisSpaceActivationCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(candidate);
        if (!string.Equals(
                ledger.UserScope,
                candidate.UserScope,
                StringComparison.Ordinal))
        {
            return Conflict(
                ledger,
                "space.activation.user_scope_conflict");
        }

        AnalysisSpaceActivationEvent? byId =
            ledger.Events.FirstOrDefault(item =>
                item.EventId == candidate.EventId);
        if (byId is not null)
        {
            return ExactCandidate(byId, candidate)
                ? Replayed(ledger, byId)
                : Conflict(
                    ledger,
                    "space.activation.event_id_conflict");
        }

        AnalysisSpaceActivationEvent? existingSpace =
            ledger.Events.FirstOrDefault(item =>
                item.SpaceId == candidate.SpaceId);
        if (existingSpace is not null)
        {
            return SameDescriptor(existingSpace, candidate)
                ? Replayed(ledger, existingSpace)
                : Conflict(
                    ledger,
                    "space.activation.space_conflict");
        }
        if (ledger.Events.Count >= MaximumEvents)
        {
            throw Limit(
                "Space activation ledger reached its event limit.");
        }

        long sequence = ledger.Events.Count + 1L;
        AnalysisSpaceActivationEvent added =
            AnalysisSpaceActivationEvent.Create(
                sequence,
                candidate);
        AnalysisSpaceActivationEvent[] nextEvents =
            ledger.Events
                .Append(added)
                .ToArray();
        AnalysisSpaceActivationLedger next =
            AnalysisSpaceActivationLedger.Create(
                ledger.UserScope,
                nextEvents);
        Encode(next);
        return new(
            AnalysisSpaceActivationAppendStatus.Appended,
            next,
            added,
            ReasonCode: null);
    }

    internal static string ComputeEventSha256(
        AnalysisSpaceActivationEvent value)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            EventValue(
                value,
                includeRecordSha256: false));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{EventDigestDomain}\n{canonical}");
    }

    internal static string ComputeLedgerSha256(
        AnalysisSpaceActivationLedger value)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "events",
                    AnalysisCanonicalValue.FromArray(
                        value.Events.Select(item =>
                            EventValue(
                                item,
                                includeRecordSha256: true)))),
                Text(
                    "schemaVersion",
                    value.SchemaVersion),
                Text("userScope", value.UserScope)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{LedgerDigestDomain}\n{canonical}");
    }

    internal static string RequireUserScope(string? value)
    {
        if (value is not { Length: > 0 }
            || value.Length > MaximumUserScopeCharacters
            || value.Any(character =>
                character is < '!' or > '~'))
        {
            throw Invalid(
                "Space activation user scope is not canonical text.");
        }
        return value;
    }

    internal static string RequireNonce(string? value)
    {
        if (value is not { Length: 43 }
            || value.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not ('-' or '_')))
        {
            throw Invalid(
                "Space activation nonce is not canonical Base64URL.");
        }
        byte[] bytes;
        try
        {
            string base64 =
                value.Replace('-', '+').Replace('_', '/') + "=";
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new AnalysisSpaceActivationLedgerException(
                "space.activation.invalid_nonce",
                exception.Message);
        }
        if (bytes.Length != 32
            || !string.Equals(
                Convert.ToBase64String(bytes)
                    .TrimEnd('=')
                    .Replace('+', '-')
                    .Replace('/', '_'),
                value,
                StringComparison.Ordinal))
        {
            throw Invalid(
                "Space activation nonce is not canonical Base64URL.");
        }
        return value;
    }

    internal static string RequireSha256(
        string? value,
        string field,
        bool requireCanonical = false)
    {
        if (value is not { Length: 64 }
            || !value.All(char.IsAsciiHexDigit)
            || requireCanonical
                && value.Any(character =>
                    character is >= 'a' and <= 'f'))
        {
            throw Invalid($"{field} must be a full SHA-256.");
        }
        return value.ToUpperInvariant();
    }

    internal static DateTimeOffset RequireCanonicalUtc(
        DateTimeOffset value,
        string field)
    {
        if (value == default || value.Offset != TimeSpan.Zero)
        {
            throw Invalid($"{field} must be canonical UTC.");
        }
        return value;
    }

    internal static AnalysisSpaceActivationLedgerException Invalid(
        string detail) =>
        new("space.activation.invalid", detail);

    internal static AnalysisSpaceActivationLedgerException InvalidHash(
        string detail) =>
        new("space.activation.invalid_hash", detail);

    internal static AnalysisSpaceActivationLedgerException Limit(
        string detail) =>
        new("space.activation.limit", detail);

    private static AnalysisSpaceActivationEvent DecodeEvent(
        JsonElement element,
        long expectedSequence,
        string ledgerUserScope)
    {
        IReadOnlyDictionary<string, JsonElement> values =
            RequireProperties(
                element,
                "event",
                "canonicalUtc",
                "claimId",
                "descriptorSha256",
                "eventId",
                "nonce",
                "processEpoch",
                "recordSha256",
                "registryGeneration",
                "registryRawSha256",
                "rootFileId",
                "rootVolumeSerialHex",
                "sequence",
                "spaceId",
                "userScope");
        if (!values["sequence"].TryGetInt64(out long sequence)
            || sequence != expectedSequence)
        {
            throw Invalid(
                "Space activation event sequence is not contiguous.");
        }
        string userScope = RequireUserScope(
            RequireString(
                values["userScope"],
                "event.userScope"));
        if (!string.Equals(
                userScope,
                ledgerUserScope,
                StringComparison.Ordinal))
        {
            throw Invalid(
                "Space activation event user scope does not match its ledger.");
        }

        SpaceId spaceId = RequireSpaceId(
            RequireString(
                values["spaceId"],
                "event.spaceId"));
        RootIdentity root = RequireRootIdentity(
            RequireString(
                values["rootVolumeSerialHex"],
                "event.rootVolumeSerialHex"),
            RequireString(
                values["rootFileId"],
                "event.rootFileId"));
        var lease = new RootClaimLeaseReference(
            RequireCanonicalGuid(
                values["claimId"],
                "event.claimId"),
            RequireCanonicalGuid(
                values["processEpoch"],
                "event.processEpoch"),
            spaceId,
            root);
        return AnalysisSpaceActivationEvent.Restore(
            sequence,
            RequireCanonicalGuid(
                values["eventId"],
                "event.eventId"),
            userScope,
            spaceId,
            RequireSha256(
                RequireString(
                    values["descriptorSha256"],
                    "event.descriptorSha256"),
                "event.descriptorSha256",
                requireCanonical: true),
            lease,
            RequireCanonicalUtc(
                RequireCanonicalUtcString(
                    values["canonicalUtc"],
                    "event.canonicalUtc"),
                "event.canonicalUtc"),
            RequireNonce(
                RequireString(
                    values["nonce"],
                    "event.nonce")),
            RequireSha256(
                RequireString(
                    values["registryRawSha256"],
                    "event.registryRawSha256"),
                "event.registryRawSha256",
                requireCanonical: true),
            RequireNonNegativeLong(
                values["registryGeneration"],
                "event.registryGeneration"),
            RequireString(
                values["recordSha256"],
                "event.recordSha256"));
    }

    private static IReadOnlyDictionary<string, JsonElement>
        RequireProperties(
            JsonElement element,
            string field,
            params string[] expected)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"{field} must be a JSON object.");
        }
        var names = new HashSet<string>(
            expected,
            StringComparer.Ordinal);
        var values = new Dictionary<string, JsonElement>(
            expected.Length,
            StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name)
                || !values.TryAdd(property.Name, property.Value))
            {
                throw Invalid(
                    $"{field} contains an unknown or duplicate property.");
            }
        }
        if (values.Count != expected.Length
            || expected.Any(name => !values.ContainsKey(name)))
        {
            throw Invalid($"{field} is missing a required property.");
        }
        return values;
    }

    private static JsonDocument ParseDocument(string text)
    {
        try
        {
            return JsonDocument.Parse(
                text,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 8
                });
        }
        catch (JsonException exception)
        {
            throw new AnalysisSpaceActivationLedgerException(
                "space.activation.invalid_json",
                exception.Message);
        }
    }

    private static string RequireString(
        JsonElement element,
        string field) =>
        element.ValueKind == JsonValueKind.String
            && element.GetString() is string value
            ? value
            : throw Invalid($"{field} must be a string.");

    private static Guid RequireCanonicalGuid(
        JsonElement element,
        string field)
    {
        string text = RequireString(element, field);
        return Guid.TryParseExact(text, "D", out Guid value)
            && value != Guid.Empty
            && string.Equals(
                text,
                value.ToString("D"),
                StringComparison.Ordinal)
            ? value
            : throw Invalid($"{field} is not a canonical GUID.");
    }

    private static SpaceId RequireSpaceId(string value) =>
        SpaceId.TryParse(value, out SpaceId spaceId)
            ? spaceId
            : throw Invalid(
                "Space activation space ID is not canonical.");

    private static RootIdentity RequireRootIdentity(
        string volumeSerialHex,
        string fileId)
    {
        if (volumeSerialHex.Length != 16
            || !volumeSerialHex.All(char.IsAsciiHexDigit)
            || volumeSerialHex.Any(character =>
                character is >= 'a' and <= 'f')
            || fileId.Length != 32
            || !fileId.All(char.IsAsciiHexDigit)
            || fileId.Any(character =>
                character is >= 'a' and <= 'f')
            || !ulong.TryParse(
                volumeSerialHex,
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out ulong volumeSerial))
        {
            throw Invalid(
                "Space activation root identity is not canonical.");
        }
        try
        {
            return new RootIdentity(volumeSerial, fileId);
        }
        catch (ArgumentException exception)
        {
            throw new AnalysisSpaceActivationLedgerException(
                "space.activation.invalid_root_identity",
                exception.Message);
        }
    }

    private static DateTimeOffset RequireCanonicalUtcString(
        JsonElement element,
        string field)
    {
        string text = RequireString(element, field);
        return DateTimeOffset.TryParseExact(
                text,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTimeOffset value)
            && value.Offset == TimeSpan.Zero
            && string.Equals(
                text,
                value.ToUniversalTime().ToString(
                    "O",
                    CultureInfo.InvariantCulture),
                StringComparison.Ordinal)
            ? value
            : throw Invalid($"{field} is not canonical UTC.");
    }

    private static long RequireNonNegativeLong(
        JsonElement element,
        string field) =>
        element.TryGetInt64(out long value) && value >= 0
            ? value
            : throw Invalid($"{field} must be a non-negative integer.");

    private static AnalysisSpaceActivationAppendResult
        Conflict(
            AnalysisSpaceActivationLedger ledger,
            string reasonCode) =>
        new(
            AnalysisSpaceActivationAppendStatus.Conflict,
            ledger,
            Event: null,
            reasonCode);

    private static AnalysisSpaceActivationAppendResult
        Replayed(
            AnalysisSpaceActivationLedger ledger,
            AnalysisSpaceActivationEvent existing) =>
        new(
            AnalysisSpaceActivationAppendStatus.Replayed,
            ledger,
            existing,
            ReasonCode: null);

    private static bool ExactCandidate(
        AnalysisSpaceActivationEvent item,
        AnalysisSpaceActivationCandidate candidate) =>
        item.EventId == candidate.EventId
        && string.Equals(
            item.UserScope,
            candidate.UserScope,
            StringComparison.Ordinal)
        && item.SpaceId == candidate.SpaceId
        && string.Equals(
            item.DescriptorSha256,
            candidate.DescriptorSha256,
            StringComparison.Ordinal)
        && item.LeaseReference.ClaimId
            == candidate.LeaseReference.ClaimId
        && item.LeaseReference.ProcessEpoch
            == candidate.LeaseReference.ProcessEpoch
        && item.LeaseReference.RootIdentity
            == candidate.LeaseReference.RootIdentity
        && item.CanonicalUtc == candidate.CanonicalUtc
        && string.Equals(
            item.Nonce,
            candidate.Nonce,
            StringComparison.Ordinal)
        && string.Equals(
            item.RegistryRawSha256,
            candidate.RegistryRawSha256,
            StringComparison.Ordinal)
        && item.RegistryGeneration
            == candidate.RegistryGeneration;

    private static bool SameDescriptor(
        AnalysisSpaceActivationEvent item,
        AnalysisSpaceActivationCandidate candidate) =>
        string.Equals(
            item.DescriptorSha256,
            candidate.DescriptorSha256,
            StringComparison.Ordinal);

    private static AnalysisCanonicalValue EventValue(
        AnalysisSpaceActivationEvent value,
        bool includeRecordSha256)
    {
        var fields =
            new List<KeyValuePair<string, AnalysisCanonicalValue>>
            {
                Text(
                    "canonicalUtc",
                    Utc(value.CanonicalUtc)),
                Text("claimId", value.LeaseReference.ClaimId),
                Text("descriptorSha256", value.DescriptorSha256),
                Text("eventId", value.EventId),
                Text("nonce", value.Nonce),
                Text(
                    "processEpoch",
                    value.LeaseReference.ProcessEpoch)
            };
        if (includeRecordSha256)
        {
            fields.Add(Text(
                "recordSha256",
                value.RecordSha256));
        }
        fields.AddRange(
            [
                Text(
                    "registryGeneration",
                    value.RegistryGeneration),
                Text(
                    "registryRawSha256",
                    value.RegistryRawSha256),
                Text(
                    "rootFileId",
                    value.LeaseReference.RootIdentity.FileId),
                Text(
                    "rootVolumeSerialHex",
                    value.LeaseReference.RootIdentity.VolumeSerialNumber
                        .ToString("X16", CultureInfo.InvariantCulture)),
                Text("sequence", value.Sequence),
                Text("spaceId", value.SpaceId.Value),
                Text("userScope", value.UserScope)
            ]);
        return AnalysisCanonicalValue.FromObject(fields);
    }

    private static string Utc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(
            "O",
            CultureInfo.InvariantCulture);

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        string value) =>
        new(name, AnalysisCanonicalValue.FromString(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        Guid value) =>
        Text(name, value.ToString("D"));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long value) =>
        new(name, AnalysisCanonicalValue.FromInteger(value));
}
