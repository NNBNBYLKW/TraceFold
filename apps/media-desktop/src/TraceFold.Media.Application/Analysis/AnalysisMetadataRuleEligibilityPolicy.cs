using System.Text.Json;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

/// <summary>
/// Deterministic, in-memory evaluation of already-published metadata-rule
/// candidates. It does not read storage, acquire authority or apply tags.
/// </summary>
public static class AnalysisMetadataRuleEligibilityPolicy
{
    /// <summary>
    /// Exact rule keys emitted by AnalysisMetadataRuleProcessor. These values
    /// must be updated with that processor rather than accepting caller-defined
    /// or wildcard keys.
    /// </summary>
    public static IReadOnlyList<string> KnownRuleKeys { get; } =
        Array.AsReadOnly(
        [
            "metadata.album.vocabulary",
            "metadata.author.vocabulary",
            "metadata.dimensions.orientation",
            "metadata.duration.bucket",
            "metadata.extension.category",
            "metadata.source-date.year"
        ]);

    private static readonly HashSet<string> KnownRuleKeySet =
        KnownRuleKeys.ToHashSet(StringComparer.Ordinal);

    public static AnalysisMetadataRuleEligibilityResult Evaluate(
        AnalysisMetadataRuleEligibilityRequest request)
    {
        if (request is null
            || request.Publication is null
            || request.ManualHeadResult is null
            || request.Preferences is null)
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.InvalidRequest);
        }

        AnalysisArtifact artifact = request.Publication.Artifact;
        if (artifact is null
            || artifact.State != AnalysisArtifactState.Fresh
            || request.Publication.CreatorJobId != artifact.JobId
            || request.Publication.Key.Fingerprint
                != AnalysisArtifactPublicationKey
                    .From(artifact)
                    .Fingerprint)
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.InvalidPublication);
        }

        if (artifact.Kind != AnalysisArtifactKind.MetadataTagCandidates
            || artifact.SchemaKey != AnalysisMetadataRulePayload.SchemaKey
            || artifact.SchemaVersion
                != AnalysisMetadataRulePayload.SchemaVersion)
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.InvalidPayload);
        }

        if (artifact.Intent.Processor
                != AnalysisMetadataRuleProcessor.ProcessorIdentity
            || artifact.Intent.Processor.Capability
                != AnalysisCapability.MetadataRuleCandidates)
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.InvalidProcessor);
        }

        if (!TryReadCandidates(
                artifact.CanonicalPayloadJson,
                artifact.PayloadSha256,
                out IReadOnlyList<AnalysisMetadataTagCandidate> candidates))
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.InvalidPayload);
        }

        if (candidates.Any(candidate =>
                !KnownRuleKeySet.Contains(candidate.RuleKey)))
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.UnknownRuleKey);
        }
        if (candidates
            .GroupBy(
                candidate => (candidate.Tag, candidate.RuleKey))
            .Any(group => group
                .Select(candidate => candidate.Explanation)
                .Distinct(StringComparer.Ordinal)
                .Skip(1)
                .Any()))
        {
            return Invalid(
                AnalysisMetadataRuleEligibilityCodes.InvalidPayload);
        }

        if (!TryReadPreferences(
                request.Preferences,
                out IReadOnlySet<string> enabledRuleKeys,
                out IReadOnlyList<AnalysisTargetIdentity> selectedTargets,
                out string preferenceFailure))
        {
            return Invalid(preferenceFailure);
        }

        if (!TryReadManualState(
                request.ManualHeadResult,
                artifact.Intent,
                out string? currentManualStateFingerprint,
                out bool manualStateUnknown,
                out string manualFailure))
        {
            return Invalid(manualFailure);
        }

        bool hasSelectedTargetForArtifact = selectedTargets.Any(target =>
            target.SpaceId == artifact.Intent.SpaceId
            && target.AssetId == artifact.Intent.AssetId);
        AnalysisTargetIdentity? matchedTarget =
            selectedTargets
                .Where(target =>
                    target.SpaceId == artifact.Intent.SpaceId
                    && target.AssetId == artifact.Intent.AssetId)
                .SingleOrDefault(
                    target => artifact.Intent.MatchesCurrentInput(target));
        bool manualStateMatches = currentManualStateFingerprint is not null
            && string.Equals(
                request.Publication.ManualStateFingerprint,
                currentManualStateFingerprint,
                StringComparison.OrdinalIgnoreCase);

        AnalysisMetadataRuleEligibilityDecision[] decisions =
            BuildDecisions(
                candidates,
                enabledRuleKeys,
                hasSelectedTargetForArtifact,
                matchedTarget is not null,
                manualStateUnknown,
                manualStateMatches);
        string? resultReason = ResultReason(
            decisions,
            enabledRuleKeys,
            candidates,
            hasSelectedTargetForArtifact,
            matchedTarget is not null,
            manualStateUnknown,
            manualStateMatches);
        return AnalysisMetadataRuleEligibilityResult.Evaluated(
            request.Publication,
            request.ManualHeadResult,
            selectedTargets,
            matchedTarget,
            currentManualStateFingerprint,
            decisions,
            resultReason);
    }

    private static bool TryReadCandidates(
        string payload,
        string payloadSha256,
        out IReadOnlyList<AnalysisMetadataTagCandidate> candidates)
    {
        candidates = Array.Empty<AnalysisMetadataTagCandidate>();
        if (!AnalysisCanonicalJsonPolicy.IsCanonical(payload)
            || !string.Equals(
                payloadSha256,
                AnalysisCanonicalJson.ComputeSha256(payload),
                StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            JsonProperty[] rootProperties =
                root.EnumerateObject().ToArray();
            if (root.ValueKind != JsonValueKind.Object
                || rootProperties.Length != 1
                || rootProperties[0].Name != "candidates"
                || rootProperties[0].Value.ValueKind
                    != JsonValueKind.Array)
            {
                return false;
            }

            var parsed = new List<AnalysisMetadataTagCandidate>();
            foreach (JsonElement item
                     in rootProperties[0].Value.EnumerateArray())
            {
                JsonProperty[] itemProperties =
                    item.EnumerateObject().ToArray();
                if (item.ValueKind != JsonValueKind.Object
                    || itemProperties.Length != 3
                    || !TryReadString(
                        itemProperties,
                        "explanation",
                        out string explanation)
                    || !TryReadString(
                        itemProperties,
                        "ruleKey",
                        out string ruleKey)
                    || !TryReadString(
                        itemProperties,
                        "tag",
                        out string tag))
                {
                    return false;
                }
                parsed.Add(
                    new AnalysisMetadataTagCandidate(
                        tag,
                        ruleKey,
                        explanation));
            }

            string canonical =
                AnalysisMetadataRulePayload.Serialize(parsed);
            if (!string.Equals(
                    payload,
                    canonical,
                    StringComparison.Ordinal))
            {
                return false;
            }
            candidates = Array.AsReadOnly(parsed.ToArray());
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException
            or AnalysisContractException
            or ArgumentException
            or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadString(
        IEnumerable<JsonProperty> properties,
        string name,
        out string value)
    {
        JsonElement[] matches = properties
            .Where(property => property.Name == name)
            .Select(property => property.Value)
            .ToArray();
        if (matches.Length != 1
            || matches[0].ValueKind != JsonValueKind.String)
        {
            value = string.Empty;
            return false;
        }
        value = matches[0].GetString() ?? string.Empty;
        return true;
    }

    private static bool TryReadPreferences(
        AnalysisMetadataRulePreferenceSnapshot preferences,
        out IReadOnlySet<string> enabledRuleKeys,
        out IReadOnlyList<AnalysisTargetIdentity> selectedTargets,
        out string failure)
    {
        enabledRuleKeys = new HashSet<string>(StringComparer.Ordinal);
        selectedTargets = Array.Empty<AnalysisTargetIdentity>();
        failure = AnalysisMetadataRuleEligibilityCodes.InvalidPreferences;
        if (preferences.EnabledRuleKeys is null
            || preferences.SelectedTargets is null)
        {
            return false;
        }

        var enabled = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? ruleKey in preferences.EnabledRuleKeys)
        {
            if (string.IsNullOrWhiteSpace(ruleKey))
            {
                return false;
            }
            string normalizedRuleKey = ruleKey.Trim();
            if (normalizedRuleKey != ruleKey
                || normalizedRuleKey.Length > 128
                || normalizedRuleKey.Any(char.IsControl)
                || !enabled.Add(ruleKey))
            {
                return false;
            }
            if (!KnownRuleKeySet.Contains(ruleKey))
            {
                failure =
                    AnalysisMetadataRuleEligibilityCodes.UnknownRuleKey;
                return false;
            }
        }

        var exactTargets = new HashSet<AnalysisTargetIdentity>();
        foreach (AnalysisTargetIdentity? target in
                 preferences.SelectedTargets)
        {
            if (target is null)
            {
                return false;
            }
            exactTargets.Add(target);
        }

        AnalysisTargetIdentity[] targets = exactTargets
            .OrderBy(target => target.SpaceId)
            .ThenBy(target => target.AssetId)
            .ThenBy(
                target => target.SourceSha256,
                StringComparer.Ordinal)
            .ThenBy(target => target.MetadataVersion)
            .ThenBy(target => target.PageOrderVersion)
            .ThenBy(target => target.LifecycleVersion)
            .ToArray();
        if (targets
            .GroupBy(target => (target.SpaceId, target.AssetId))
            .Any(group => group.Skip(1).Any()))
        {
            failure =
                AnalysisMetadataRuleEligibilityCodes.ConflictingTargets;
            return false;
        }

        enabledRuleKeys = enabled;
        selectedTargets = Array.AsReadOnly(targets.ToArray());
        failure = string.Empty;
        return true;
    }

    private static bool TryReadManualState(
        AnalysisManualHeadResult result,
        AnalysisIntentIdentity intent,
        out string? currentManualStateFingerprint,
        out bool unknown,
        out string failure)
    {
        currentManualStateFingerprint = null;
        unknown = false;
        failure =
            AnalysisMetadataRuleEligibilityCodes.InvalidManualState;
        var scope = new AnalysisManualScope(
            intent.SpaceId,
            intent.AssetId,
            AnalysisArtifactKind.MetadataTagCandidates,
            intent.Locator);
        switch (result.Status)
        {
            case AnalysisJobReadStatus.Found:
                if (result.Head is null || result.Head.Scope != scope)
                {
                    return false;
                }
                break;
            case AnalysisJobReadStatus.NotFound:
                if (result.Head is not null)
                {
                    return false;
                }
                break;
            case AnalysisJobReadStatus.Unknown:
                if (result.Head is not null)
                {
                    return false;
                }
                unknown = true;
                failure = string.Empty;
                return true;
            default:
                return false;
        }

        currentManualStateFingerprint =
            AnalysisManualStateFingerprint.Compute(scope, result.Head);
        failure = string.Empty;
        return true;
    }

    private static AnalysisMetadataRuleEligibilityDecision[] BuildDecisions(
        IReadOnlyList<AnalysisMetadataTagCandidate> candidates,
        IReadOnlySet<string> enabledRuleKeys,
        bool hasSelectedTargetForArtifact,
        bool targetMatches,
        bool manualStateUnknown,
        bool manualStateMatches) =>
        candidates
            .GroupBy(candidate => candidate.Tag, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                AnalysisMetadataRuleEligibilityOrigin[] origins = group
                    .OrderBy(
                        candidate => candidate.RuleKey,
                        StringComparer.Ordinal)
                    .ThenBy(
                        candidate => candidate.Explanation,
                        StringComparer.Ordinal)
                    .Select(candidate =>
                        new AnalysisMetadataRuleEligibilityOrigin(
                            candidate.RuleKey,
                            candidate.Explanation))
                    .ToArray();
                bool hasEnabledOrigin = origins.Any(origin =>
                    enabledRuleKeys.Contains(origin.RuleKey));
                bool automatic = hasEnabledOrigin
                    && targetMatches
                    && manualStateMatches;
                string reasonCode = automatic
                    ? AnalysisMetadataRuleEligibilityCodes
                        .AutomaticEligibilityMet
                    : !hasEnabledOrigin
                        ? AnalysisMetadataRuleEligibilityCodes.RuleDisabled
                        : !hasSelectedTargetForArtifact
                            ? AnalysisMetadataRuleEligibilityCodes
                                .NoSelectedTarget
                            : !targetMatches
                                ? AnalysisMetadataRuleEligibilityCodes
                                    .TargetNotCurrent
                                : manualStateUnknown
                                    ? AnalysisMetadataRuleEligibilityCodes
                                        .ManualUnknown
                                    : AnalysisMetadataRuleEligibilityCodes
                                        .ManualStateChanged;
                return new AnalysisMetadataRuleEligibilityDecision(
                    group.Key,
                    automatic
                        ? AnalysisMetadataRuleEligibilityDecisionKind
                            .AutomaticEligible
                        : AnalysisMetadataRuleEligibilityDecisionKind
                            .SuggestionOnly,
                    Array.AsReadOnly(origins),
                    reasonCode);
            })
            .ToArray();

    private static string? ResultReason(
        IReadOnlyList<AnalysisMetadataRuleEligibilityDecision> decisions,
        IReadOnlySet<string> enabledRuleKeys,
        IReadOnlyList<AnalysisMetadataTagCandidate> candidates,
        bool hasSelectedTargetForArtifact,
        bool targetMatches,
        bool manualStateUnknown,
        bool manualStateMatches)
    {
        if (candidates.Count == 0)
        {
            return AnalysisMetadataRuleEligibilityCodes.NoCandidates;
        }
        if (enabledRuleKeys.Count == 0)
        {
            return AnalysisMetadataRuleEligibilityCodes.NoEnabledRules;
        }
        if (!candidates.Any(candidate =>
                enabledRuleKeys.Contains(candidate.RuleKey)))
        {
            return AnalysisMetadataRuleEligibilityCodes.NoCandidateHit;
        }
        if (!hasSelectedTargetForArtifact)
        {
            return AnalysisMetadataRuleEligibilityCodes.NoSelectedTarget;
        }
        if (!targetMatches)
        {
            return AnalysisMetadataRuleEligibilityCodes.TargetNotCurrent;
        }
        if (manualStateUnknown)
        {
            return AnalysisMetadataRuleEligibilityCodes.ManualUnknown;
        }
        if (!manualStateMatches)
        {
            return AnalysisMetadataRuleEligibilityCodes.ManualStateChanged;
        }
        return decisions.Any(decision =>
            decision.Kind
                == AnalysisMetadataRuleEligibilityDecisionKind
                    .AutomaticEligible)
            ? null
            : AnalysisMetadataRuleEligibilityCodes.RuleDisabled;
    }

    private static AnalysisMetadataRuleEligibilityResult Invalid(
        string reasonCode) =>
        AnalysisMetadataRuleEligibilityResult.Invalid(reasonCode);
}
