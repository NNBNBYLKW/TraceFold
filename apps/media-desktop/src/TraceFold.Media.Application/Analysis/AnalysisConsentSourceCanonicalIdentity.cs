using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

/// <summary>
/// Stable canonical identities for a durable source scope and the two explicit
/// source operations. Confirmation-time metadata expectations are part of the
/// operation effect, but are deliberately absent from the durable scope.
/// </summary>
public static class AnalysisConsentSourceCanonicalIdentity
{
    public const string ScopeSchemaIdentity =
        "tracefold.analysis.consent-scope.v1";
    public const string ConfirmationSchemaIdentity =
        "tracefold.analysis.consent-confirmation-effect.v1";
    public const string WithdrawalSchemaIdentity =
        "tracefold.analysis.consent-withdrawal-effect.v1";

    public static string ComputeScopeFingerprint(
        AnalysisConsentScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "capabilities",
                    CapabilitiesValue(scope.Capabilities)),
                new("entries", EntriesValue(scope.Entries)),
                new(
                    "schemaVersion",
                    AnalysisCanonicalValue.FromInteger(
                        AnalysisConsentScope.CurrentSchemaVersion)),
                new("source", SourceKeyValue(scope.Source)),
                new("timePolicy", TimePolicyValue(scope.TimePolicy))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{ScopeSchemaIdentity}\n{canonical}");
    }

    public static string ComputeConfirmationEffectFingerprint(
        AnalysisConsentConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "capabilities",
                    CapabilitiesValue(request.Capabilities)),
                new(
                    "expectedAuthorizationRevision",
                    AnalysisCanonicalValue.FromInteger(
                        request.ExpectedAuthorizationRevision)),
                new(
                    "expectedGeneration",
                    GenerationValue(request.ExpectedGeneration)),
                new(
                    "operationId",
                    AnalysisCanonicalValue.FromString(
                        request.OperationId.ToString("N"))),
                new(
                    "selections",
                    SelectionExpectationsValue(request.Selections)),
                new("source", SourceKeyValue(request.Source)),
                new("timePolicy", TimePolicyValue(request.TimePolicy))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{ConfirmationSchemaIdentity}\n{canonical}");
    }

    public static string ComputeWithdrawalEffectFingerprint(
        AnalysisConsentWithdrawalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "expectedAuthorizationRevision",
                    AnalysisCanonicalValue.FromInteger(
                        request.ExpectedAuthorizationRevision)),
                new(
                    "expectedGroupFingerprint",
                    AnalysisCanonicalValue.FromString(
                        request.ExpectedGroupFingerprint)),
                new(
                    "expectedGroupSchemaVersion",
                    AnalysisCanonicalValue.FromInteger(
                        request.ExpectedGroupSchemaVersion)),
                new(
                    "operationId",
                    AnalysisCanonicalValue.FromString(
                        request.OperationId.ToString("N"))),
                new("source", SourceKeyValue(request.Source)),
                new(
                    "withdrawalId",
                    AnalysisCanonicalValue.FromString(
                        request.WithdrawalId.ToString("N")))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{WithdrawalSchemaIdentity}\n{canonical}");
    }

    private static AnalysisCanonicalValue SourceKeyValue(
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

    private static AnalysisCanonicalValue TimePolicyValue(
        AnalysisConsentTimePolicy policy) =>
        AnalysisCanonicalValue.FromObject(
        [
            new(
                "expiresAtUtcTicks",
                AnalysisCanonicalValue.FromInteger(
                    policy.ExpiresAtUtc.UtcDateTime.Ticks)),
            new(
                "startsAtUtcTicks",
                AnalysisCanonicalValue.FromInteger(
                    policy.StartsAtUtc.UtcDateTime.Ticks))
        ]);

    private static AnalysisCanonicalValue CapabilitiesValue(
        IReadOnlyList<AnalysisCapability> capabilities) =>
        AnalysisCanonicalValue.FromArray(
            capabilities
                .OrderBy(value => value)
                .Select(value => AnalysisCanonicalValue.FromString(
                    value.ToString())));

    private static AnalysisCanonicalValue EntriesValue(
        IReadOnlyList<AnalysisConsentScopeEntry> entries) =>
        AnalysisCanonicalValue.FromArray(
            entries
                .OrderBy(entry => entry.AssetId)
                .Select(entry => AnalysisCanonicalValue.FromObject(
                [
                    new(
                        "assetId",
                        AnalysisCanonicalValue.FromString(
                            entry.AssetId.ToString("N"))),
                    new(
                        "locator",
                        AnalysisIntentCanonicalIdentity.LocatorValue(
                            entry.Locator))
                ])));

    private static AnalysisCanonicalValue SelectionExpectationsValue(
        IReadOnlyList<AnalysisConsentSelectionExpectation> selections) =>
        AnalysisCanonicalValue.FromArray(
            selections
                .OrderBy(selection => selection.AssetId)
                .Select(selection =>
                    AnalysisCanonicalValue.FromObject(
                    [
                        new(
                            "assetId",
                            AnalysisCanonicalValue.FromString(
                                selection.AssetId.ToString("N"))),
                        new(
                            "expectedMetadataVersion",
                            AnalysisCanonicalValue.FromInteger(
                                selection.ExpectedMetadataVersion)),
                        new(
                            "locator",
                            AnalysisIntentCanonicalIdentity.LocatorValue(
                                selection.Locator))
                    ])));
}
