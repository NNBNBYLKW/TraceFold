using System.Text;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisConsentSourceHeadPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid SpaceId { get; set; }

    public required string SourceKind { get; set; }

    public required string SourceId { get; set; }

    public long AuthorizationRevision { get; set; }

    public required string State { get; set; }

    public long SourceRevision { get; set; }

    public long RestoreGeneration { get; set; }

    public long RevocationGeneration { get; set; }

    public Guid ApprovalOperationId { get; set; }

    public required string ApprovalGroupFingerprint { get; set; }

    public int ApprovalGroupSchemaVersion { get; set; }

    public Guid? WithdrawalId { get; set; }

    public string? ScopeEntries { get; set; }

    public string? ScopeCapabilities { get; set; }

    public DateTimeOffset? ScopeStartsAtUtc { get; set; }

    public DateTimeOffset? ScopeExpiresAtUtc { get; set; }

    public DateTimeOffset ChangedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed class AnalysisConsentSourceOperationPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid OperationId { get; set; }

    public Guid SpaceId { get; set; }

    public required string SourceKind { get; set; }

    public required string SourceId { get; set; }

    public required string OperationKind { get; set; }

    public required string EffectFingerprint { get; set; }

    public long PriorAuthorizationRevision { get; set; }

    public long ResultAuthorizationRevision { get; set; }

    public long SourceRevision { get; set; }

    public long RestoreGeneration { get; set; }

    public long RevocationGeneration { get; set; }

    public Guid? WithdrawalId { get; set; }

    public string? ScopeEntries { get; set; }

    public string? ScopeCapabilities { get; set; }

    public DateTimeOffset? ScopeStartsAtUtc { get; set; }

    public DateTimeOffset? ScopeExpiresAtUtc { get; set; }

    public required string GroupFingerprint { get; set; }

    public int GroupSchemaVersion { get; set; }

    public DateTimeOffset RecordedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal static class AnalysisConsentSourcePersistenceRowCodec
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static AnalysisConsentSourceHeadPersistenceRow EncodeHead(
        AnalysisConsentSourceHead head)
    {
        ArgumentNullException.ThrowIfNull(head);
        ScopeColumns scope = head.ApprovedScope is null
            ? ScopeColumns.None
            : EncodeScope(head.ApprovedScope);
        return new AnalysisConsentSourceHeadPersistenceRow
        {
            SpaceId = head.Source.SpaceId,
            SourceKind = StorageKind(head.Source.Kind),
            SourceId = head.Source.SourceId,
            AuthorizationRevision = head.AuthorizationRevision,
            State = StorageState(head.State),
            SourceRevision = head.Generation.SourceRevision,
            RestoreGeneration = head.Generation.RestoreGeneration,
            RevocationGeneration = head.Generation.RevocationGeneration,
            ApprovalOperationId = head.ApprovalOperationId
                ?? throw AnalysisPersistenceRowCodec.Invalid(
                    "Consent head approval operation is required."),
            ApprovalGroupFingerprint =
                head.ApprovalGroupFingerprint
                    ?? throw AnalysisPersistenceRowCodec.Invalid(
                        "Consent head approval group is required."),
            ApprovalGroupSchemaVersion =
                head.ApprovalGroupSchemaVersion
                    ?? throw AnalysisPersistenceRowCodec.Invalid(
                        "Consent head approval schema is required."),
            WithdrawalId = head.WithdrawalId,
            ScopeEntries = scope.Entries,
            ScopeCapabilities = scope.Capabilities,
            ScopeStartsAtUtc = scope.StartsAtUtc,
            ScopeExpiresAtUtc = scope.ExpiresAtUtc,
            ChangedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    head.ChangedAtUtc,
                    "consentHead.ChangedAtUtc"),
            RecordSha256 = ComputeHeadSha256(head)
        };
    }

    public static AnalysisConsentSourceHead DecodeHead(
        AnalysisConsentSourceHeadPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
            AnalysisConsentSourceKey source =
                AnalysisConsentSourceKey.Create(
                    AnalysisPersistenceRowCodec.RequireGuid(
                        row.SpaceId,
                        "consentHead.SpaceId"),
                    ParseSourceKind(row.SourceKind),
                    AnalysisPersistenceRowCodec.RequireText(
                        row.SourceId,
                        "consentHead.SourceId",
                        256));
            var generation = new AnalysisGrantSourceGeneration(
                source.SpaceId,
                row.SourceRevision,
                row.RestoreGeneration,
                row.RevocationGeneration);
            AnalysisConsentHeadState state =
                ParseHeadState(row.State);
            Guid approvalOperationId =
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.ApprovalOperationId,
                    "consentHead.ApprovalOperationId");
            string approvalGroupFingerprint =
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.ApprovalGroupFingerprint,
                    "consentHead.ApprovalGroupFingerprint");
            int approvalGroupSchemaVersion =
                row.ApprovalGroupSchemaVersion > 0
                ? row.ApprovalGroupSchemaVersion
                : throw AnalysisPersistenceRowCodec.Invalid(
                    "Consent head approval group schema is invalid.");
            DateTimeOffset changedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    row.ChangedAtUtc,
                    "consentHead.ChangedAtUtc");
            AnalysisConsentSourceHead head =
                state == AnalysisConsentHeadState.Active
                ? AnalysisConsentSourceHead.Active(
                    DecodeScope(row, source),
                    row.AuthorizationRevision,
                    approvalOperationId,
                    generation,
                    changedAtUtc)
                : AnalysisConsentSourceHead.Revoked(
                    source,
                    row.AuthorizationRevision,
                    AnalysisPersistenceRowCodec.RequireRequiredGuid(
                        row.WithdrawalId,
                        "consentHead.WithdrawalId"),
                    approvalOperationId,
                    approvalGroupFingerprint,
                    approvalGroupSchemaVersion,
                    generation,
                    changedAtUtc);
            if (state == AnalysisConsentHeadState.Revoked
                && HasScope(row))
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Revoked consent head cannot retain an approved scope.");
            }
            if (state == AnalysisConsentHeadState.Active
                && row.WithdrawalId is not null)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Active consent head cannot have a withdrawal ID.");
            }
            if (!string.Equals(
                    head.ApprovalGroupFingerprint,
                    approvalGroupFingerprint,
                    StringComparison.Ordinal)
                || head.ApprovalGroupSchemaVersion
                    != approvalGroupSchemaVersion)
            {
                throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                    "Consent head approval group does not match its scope.");
            }
            if (!string.Equals(
                    ComputeHeadSha256(head),
                    AnalysisPersistenceRowCodec.RequireSha256(
                        row.RecordSha256,
                        "consentHead.RecordSha256"),
                    StringComparison.Ordinal))
            {
                throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                    "Consent head record hash does not match.");
            }
            return head;
        }
        catch (AnalysisPersistenceRowException)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is AnalysisContractException
                or ArgumentException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                $"Consent head row is invalid: {exception.Message}");
        }
    }

    public static AnalysisConsentSourceOperationPersistenceRow EncodeOperation(
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ScopeColumns scope = receipt.ApprovedScope is null
            ? ScopeColumns.None
            : EncodeScope(receipt.ApprovedScope);
        return new AnalysisConsentSourceOperationPersistenceRow
        {
            OperationId = receipt.OperationId,
            SpaceId = receipt.Source.SpaceId,
            SourceKind = StorageKind(receipt.Source.Kind),
            SourceId = receipt.Source.SourceId,
            OperationKind = StorageOperationKind(receipt.Kind),
            EffectFingerprint = receipt.EffectFingerprint,
            PriorAuthorizationRevision =
                receipt.PriorAuthorizationRevision,
            ResultAuthorizationRevision =
                receipt.ResultAuthorizationRevision,
            SourceRevision = receipt.Generation.SourceRevision,
            RestoreGeneration = receipt.Generation.RestoreGeneration,
            RevocationGeneration =
                receipt.Generation.RevocationGeneration,
            WithdrawalId = receipt.WithdrawalId,
            ScopeEntries = scope.Entries,
            ScopeCapabilities = scope.Capabilities,
            ScopeStartsAtUtc = scope.StartsAtUtc,
            ScopeExpiresAtUtc = scope.ExpiresAtUtc,
            GroupFingerprint = receipt.GroupFingerprint,
            GroupSchemaVersion = receipt.GroupSchemaVersion,
            RecordedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    receipt.RecordedAtUtc,
                    "consentOperation.RecordedAtUtc"),
            RecordSha256 = ComputeOperationSha256(receipt)
        };
    }

    public static AnalysisConsentOperationReceipt DecodeOperation(
        AnalysisConsentSourceOperationPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
            AnalysisConsentSourceKey source =
                AnalysisConsentSourceKey.Create(
                    AnalysisPersistenceRowCodec.RequireGuid(
                        row.SpaceId,
                        "consentOperation.SpaceId"),
                    ParseSourceKind(row.SourceKind),
                    AnalysisPersistenceRowCodec.RequireText(
                        row.SourceId,
                        "consentOperation.SourceId",
                        256));
            var generation = new AnalysisGrantSourceGeneration(
                source.SpaceId,
                row.SourceRevision,
                row.RestoreGeneration,
                row.RevocationGeneration);
            AnalysisConsentOperationKind kind =
                ParseOperationKind(row.OperationKind);
            string groupFingerprint =
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.GroupFingerprint,
                    "consentOperation.GroupFingerprint");
            int groupSchemaVersion =
                row.GroupSchemaVersion > 0
                ? row.GroupSchemaVersion
                : throw AnalysisPersistenceRowCodec.Invalid(
                    "Consent operation group schema is invalid.");
            DateTimeOffset recordedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    row.RecordedAtUtc,
                    "consentOperation.RecordedAtUtc");
            AnalysisConsentOperationReceipt receipt =
                kind == AnalysisConsentOperationKind.Confirm
                ? AnalysisConsentOperationReceipt.Confirmed(
                    AnalysisPersistenceRowCodec.RequireGuid(
                        row.OperationId,
                        "consentOperation.OperationId"),
                    AnalysisPersistenceRowCodec.RequireSha256(
                        row.EffectFingerprint,
                        "consentOperation.EffectFingerprint"),
                    row.PriorAuthorizationRevision,
                    DecodeScope(row, source),
                    generation,
                    recordedAtUtc)
                : AnalysisConsentOperationReceipt.Revoked(
                    AnalysisPersistenceRowCodec.RequireGuid(
                        row.OperationId,
                        "consentOperation.OperationId"),
                    AnalysisPersistenceRowCodec.RequireSha256(
                        row.EffectFingerprint,
                        "consentOperation.EffectFingerprint"),
                    row.PriorAuthorizationRevision,
                    source,
                    AnalysisPersistenceRowCodec.RequireRequiredGuid(
                        row.WithdrawalId,
                        "consentOperation.WithdrawalId"),
                    groupFingerprint,
                    groupSchemaVersion,
                    generation,
                    recordedAtUtc);
            if (kind == AnalysisConsentOperationKind.Revoke
                && HasScope(row))
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Source revocation receipt cannot retain a scope.");
            }
            if (kind == AnalysisConsentOperationKind.Confirm
                && row.WithdrawalId is not null)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Confirmation receipt cannot have a withdrawal ID.");
            }
            if (row.ResultAuthorizationRevision
                != receipt.ResultAuthorizationRevision)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Consent operation result revision does not match its "
                    + "reconstructed receipt.");
            }
            if (!string.Equals(
                    receipt.GroupFingerprint,
                    groupFingerprint,
                    StringComparison.Ordinal)
                || receipt.GroupSchemaVersion != groupSchemaVersion)
            {
                throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                    "Consent operation group identity does not match.");
            }
            if (!string.Equals(
                    ComputeOperationSha256(receipt),
                    AnalysisPersistenceRowCodec.RequireSha256(
                        row.RecordSha256,
                        "consentOperation.RecordSha256"),
                    StringComparison.Ordinal))
            {
                throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                    "Consent operation record hash does not match.");
            }
            return receipt;
        }
        catch (AnalysisPersistenceRowException)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is AnalysisContractException
                or ArgumentException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                $"Consent operation row is invalid: {exception.Message}");
        }
    }

    private static AnalysisConsentScope DecodeScope(
        AnalysisConsentSourceHeadPersistenceRow row,
        AnalysisConsentSourceKey source) =>
        DecodeScope(
            row.ScopeEntries,
            row.ScopeCapabilities,
            row.ScopeStartsAtUtc,
            row.ScopeExpiresAtUtc,
            source);

    private static AnalysisConsentScope DecodeScope(
        AnalysisConsentSourceOperationPersistenceRow row,
        AnalysisConsentSourceKey source) =>
        DecodeScope(
            row.ScopeEntries,
            row.ScopeCapabilities,
            row.ScopeStartsAtUtc,
            row.ScopeExpiresAtUtc,
            source);

    private static AnalysisConsentScope DecodeScope(
        string? entries,
        string? capabilities,
        DateTimeOffset? startsAtUtc,
        DateTimeOffset? expiresAtUtc,
        AnalysisConsentSourceKey source)
    {
        if (entries is null
            || capabilities is null
            || startsAtUtc is null
            || expiresAtUtc is null)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Active approval scope is incomplete.");
        }
        string[] lines = entries.Split('\n');
        if (lines.Length == 0 || lines.Any(string.IsNullOrEmpty))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Approved consent scope entries are empty or malformed.");
        }

        var scopeEntries = new List<AnalysisConsentScopeEntry>(
            lines.Length);
        Guid? previousAssetId = null;
        foreach (string line in lines)
        {
            string[] parts = line.Split('|');
            if (parts.Length != 3)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Approved consent scope entry is malformed.");
            }
            if (!Guid.TryParseExact(parts[0], "N", out Guid assetId))
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Approved consent scope asset ID is malformed.");
            }
            assetId = AnalysisPersistenceRowCodec.RequireGuid(
                assetId,
                "consentScope.assetId");
            if (previousAssetId is Guid prior
                && assetId.CompareTo(prior) <= 0)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Approved consent scope entries are not uniquely ordered.");
            }
            previousAssetId = assetId;
            AnalysisLocatorKind locatorKind =
                ParseLocatorKind(parts[1]);
            string locatorData = DecodeLocatorData(parts[2]);
            AnalysisLocator locator =
                AnalysisPersistenceRowCodec.DecodeLocator(
                    locatorKind,
                    locatorData);
            scopeEntries.Add(
                new AnalysisConsentScopeEntry(assetId, locator));
        }

        AnalysisConsentScope scope = AnalysisConsentScope.Create(
            source,
            scopeEntries,
            AnalysisPersistenceRowCodec.DecodeCapabilities(capabilities),
            new AnalysisConsentTimePolicy(
                AnalysisPersistenceRowCodec.RequireRequiredUtc(
                    startsAtUtc,
                    "consentScope.StartsAtUtc"),
                AnalysisPersistenceRowCodec.RequireRequiredUtc(
                    expiresAtUtc,
                    "consentScope.ExpiresAtUtc")));
        if (!string.Equals(
                EncodeScope(scope).Entries,
                entries,
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Approved consent scope is not in canonical form.");
        }
        return scope;
    }

    private static ScopeColumns EncodeScope(
        AnalysisConsentScope scope)
    {
        // Canonical scope_entries form: one LF-delimited row per entry,
        // ordered by asset ID, as assetId|locatorKind|Base64(UTF-8 data).
        if (scope.Entries.Count == 0)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Approved consent scope cannot be empty.");
        }
        return new(
            string.Join(
                '\n',
                scope.Entries.Select(entry =>
                {
                    LocatorColumns locator =
                        AnalysisPersistenceRowCodec.EncodeLocator(
                            entry.Locator);
                    return string.Join(
                        '|',
                        entry.AssetId.ToString("N"),
                        StorageLocatorKind(locator.Kind),
                        EncodeLocatorData(locator.Data));
                })),
            AnalysisPersistenceRowCodec.EncodeCapabilities(
                scope.Capabilities),
            AnalysisPersistenceRowCodec.RequireUtc(
                scope.TimePolicy.StartsAtUtc,
                "consentScope.StartsAtUtc"),
            AnalysisPersistenceRowCodec.RequireUtc(
                scope.TimePolicy.ExpiresAtUtc,
                "consentScope.ExpiresAtUtc"));
    }

    private static string ComputeHeadSha256(
        AnalysisConsentSourceHead head)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "approvalGroupFingerprint",
                    Text(head.ApprovalGroupFingerprint)),
                new(
                    "approvalGroupSchemaVersion",
                    Integer(head.ApprovalGroupSchemaVersion)),
                new(
                    "approvalOperationId",
                    Text(head.ApprovalOperationId)),
                new(
                    "authorizationRevision",
                    AnalysisCanonicalValue.FromInteger(
                        head.AuthorizationRevision)),
                new(
                    "changedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        head.ChangedAtUtc.UtcDateTime.Ticks)),
                new(
                    "generation",
                    GenerationValue(head.Generation)),
                new(
                    "schemaVersion",
                    AnalysisCanonicalValue.FromInteger(
                        AnalysisPersistenceRowCodec.CurrentSchemaVersion)),
                new(
                    "scopeFingerprint",
                    head.ApprovedScope is null
                        ? AnalysisCanonicalValue.Null
                        : AnalysisCanonicalValue.FromString(
                            AnalysisConsentSourceCanonicalIdentity
                                .ComputeScopeFingerprint(
                                    head.ApprovedScope))),
                new("source", SourceValue(head.Source)),
                new(
                    "state",
                    AnalysisCanonicalValue.FromString(
                        head.State.ToString())),
                new("withdrawalId", Text(head.WithdrawalId))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.consent-source-head-row.v1\n{canonical}");
    }

    private static string ComputeOperationSha256(
        AnalysisConsentOperationReceipt receipt)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "effectFingerprint",
                    AnalysisCanonicalValue.FromString(
                        receipt.EffectFingerprint)),
                new(
                    "generation",
                    GenerationValue(receipt.Generation)),
                new(
                    "groupFingerprint",
                    AnalysisCanonicalValue.FromString(
                        receipt.GroupFingerprint)),
                new(
                    "groupSchemaVersion",
                    AnalysisCanonicalValue.FromInteger(
                        receipt.GroupSchemaVersion)),
                new(
                    "kind",
                    AnalysisCanonicalValue.FromString(
                        receipt.Kind.ToString())),
                new(
                    "operationId",
                    AnalysisCanonicalValue.FromString(
                        receipt.OperationId.ToString("N"))),
                new(
                    "priorAuthorizationRevision",
                    AnalysisCanonicalValue.FromInteger(
                        receipt.PriorAuthorizationRevision)),
                new(
                    "recordedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        receipt.RecordedAtUtc.UtcDateTime.Ticks)),
                new(
                    "resultAuthorizationRevision",
                    AnalysisCanonicalValue.FromInteger(
                        receipt.ResultAuthorizationRevision)),
                new(
                    "schemaVersion",
                    AnalysisCanonicalValue.FromInteger(
                        AnalysisPersistenceRowCodec.CurrentSchemaVersion)),
                new(
                    "scopeFingerprint",
                    receipt.ApprovedScope is null
                        ? AnalysisCanonicalValue.Null
                        : AnalysisCanonicalValue.FromString(
                            AnalysisConsentSourceCanonicalIdentity
                                .ComputeScopeFingerprint(
                                    receipt.ApprovedScope))),
                new("source", SourceValue(receipt.Source)),
                new("withdrawalId", Text(receipt.WithdrawalId))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.consent-source-operation-row.v1\n{canonical}");
    }

    private static AnalysisCanonicalValue SourceValue(
        AnalysisConsentSourceKey source) =>
        AnalysisCanonicalValue.FromObject(
        [
            new(
                "kind",
                AnalysisCanonicalValue.FromString(
                    source.Kind.ToString())),
            new(
                "sourceId",
                AnalysisCanonicalValue.FromString(source.SourceId)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    source.SpaceId.ToString("N")))
        ]);

    private static AnalysisCanonicalValue GenerationValue(
        AnalysisGrantSourceGeneration generation) =>
        AnalysisCanonicalValue.FromObject(
        [
            new(
                "restoreGeneration",
                AnalysisCanonicalValue.FromInteger(
                    generation.RestoreGeneration)),
            new(
                "revocationGeneration",
                AnalysisCanonicalValue.FromInteger(
                    generation.RevocationGeneration)),
            new(
                "sourceRevision",
                AnalysisCanonicalValue.FromInteger(
                    generation.SourceRevision)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    generation.SpaceId.ToString("N")))
        ]);

    private static AnalysisCanonicalValue Text(string? value) =>
        value is null
            ? AnalysisCanonicalValue.Null
            : AnalysisCanonicalValue.FromString(value);

    private static AnalysisCanonicalValue Text(Guid? value) =>
        Text(value?.ToString("N"));

    private static AnalysisCanonicalValue Integer(int? value) =>
        value is int actual
            ? AnalysisCanonicalValue.FromInteger(actual)
            : AnalysisCanonicalValue.Null;

    private static string EncodeLocatorData(string value) =>
        Convert.ToBase64String(StrictUtf8.GetBytes(value));

    private static string DecodeLocatorData(string value)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            if (!string.Equals(
                    Convert.ToBase64String(bytes),
                    value,
                    StringComparison.Ordinal))
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Approved consent scope locator data is not canonical.");
            }
            return StrictUtf8.GetString(bytes);
        }
        catch (FormatException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Approved consent scope locator data is malformed.");
        }
    }

    private static bool HasScope(
        AnalysisConsentSourceHeadPersistenceRow row) =>
        row.ScopeEntries is not null
        || row.ScopeCapabilities is not null
        || row.ScopeStartsAtUtc is not null
        || row.ScopeExpiresAtUtc is not null;

    private static bool HasScope(
        AnalysisConsentSourceOperationPersistenceRow row) =>
        row.ScopeEntries is not null
        || row.ScopeCapabilities is not null
        || row.ScopeStartsAtUtc is not null
        || row.ScopeExpiresAtUtc is not null;

    private static AnalysisGrantSourceKind ParseSourceKind(
        string? value) =>
        Enum.TryParse(value, ignoreCase: true, out AnalysisGrantSourceKind kind)
        && Enum.IsDefined(kind)
        && string.Equals(
            StorageKind(kind),
            value,
            StringComparison.Ordinal)
            ? kind
            : throw AnalysisPersistenceRowCodec.Invalid(
                "Consent source kind is invalid.");

    private static AnalysisConsentHeadState ParseHeadState(
        string? value) =>
        Enum.TryParse(value, ignoreCase: true, out AnalysisConsentHeadState state)
        && Enum.IsDefined(state)
        && string.Equals(
            StorageState(state),
            value,
            StringComparison.Ordinal)
            ? state
            : throw AnalysisPersistenceRowCodec.Invalid(
                "Consent head state is invalid.");

    private static AnalysisConsentOperationKind ParseOperationKind(
        string? value) =>
        Enum.TryParse(
            value,
            ignoreCase: true,
            out AnalysisConsentOperationKind kind)
        && Enum.IsDefined(kind)
        && string.Equals(
            StorageOperationKind(kind),
            value,
            StringComparison.Ordinal)
            ? kind
            : throw AnalysisPersistenceRowCodec.Invalid(
                "Consent operation kind is invalid.");

    private static AnalysisLocatorKind ParseLocatorKind(
        string? value) =>
        Enum.TryParse(value, ignoreCase: true, out AnalysisLocatorKind kind)
        && Enum.IsDefined(kind)
        && string.Equals(
            StorageLocatorKind(kind),
            value,
            StringComparison.Ordinal)
            ? kind
            : throw AnalysisPersistenceRowCodec.Invalid(
                "Consent locator kind is invalid.");

    private static string StorageKind(
        AnalysisGrantSourceKind kind) =>
        kind.ToString().ToLowerInvariant();

    private static string StorageState(
        AnalysisConsentHeadState state) =>
        state.ToString().ToLowerInvariant();

    private static string StorageOperationKind(
        AnalysisConsentOperationKind kind) =>
        kind.ToString().ToLowerInvariant();

    private static string StorageLocatorKind(
        AnalysisLocatorKind kind) =>
        kind.ToString().ToLowerInvariant();

    private readonly record struct ScopeColumns(
        string? Entries,
        string? Capabilities,
        DateTimeOffset? StartsAtUtc,
        DateTimeOffset? ExpiresAtUtc)
    {
        public static ScopeColumns None { get; } =
            new(null, null, null, null);
    }
}
