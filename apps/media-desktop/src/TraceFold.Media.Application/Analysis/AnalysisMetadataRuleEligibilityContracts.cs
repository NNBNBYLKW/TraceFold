using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisMetadataRuleEligibilityCodes
{
    public const string InvalidRequest =
        "analysis.metadata-rule-eligibility.invalid_request";
    public const string InvalidPublication =
        "analysis.metadata-rule-eligibility.invalid_publication";
    public const string InvalidProcessor =
        "analysis.metadata-rule-eligibility.invalid_processor";
    public const string InvalidPayload =
        "analysis.metadata-rule-eligibility.invalid_payload";
    public const string UnknownRuleKey =
        "analysis.metadata-rule-eligibility.unknown_rule_key";
    public const string InvalidPreferences =
        "analysis.metadata-rule-eligibility.invalid_preferences";
    public const string ConflictingTargets =
        "analysis.metadata-rule-eligibility.conflicting_targets";
    public const string InvalidManualState =
        "analysis.metadata-rule-eligibility.invalid_manual_state";
    public const string NoCandidates =
        "analysis.metadata-rule-eligibility.no_candidates";
    public const string NoEnabledRules =
        "analysis.metadata-rule-eligibility.no_enabled_rules";
    public const string NoCandidateHit =
        "analysis.metadata-rule-eligibility.no_candidate_hit";
    public const string NoSelectedTarget =
        "analysis.metadata-rule-eligibility.no_selected_target";
    public const string TargetNotCurrent =
        "analysis.metadata-rule-eligibility.target_not_current";
    public const string ManualUnknown =
        "analysis.metadata-rule-eligibility.manual_unknown";
    public const string ManualStateChanged =
        "analysis.metadata-rule-eligibility.manual_state_changed";
    public const string RuleDisabled =
        "analysis.metadata-rule-eligibility.rule_disabled";
    public const string AutomaticEligibilityMet =
        "analysis.metadata-rule-eligibility.automatic_eligibility_met";
}

public enum AnalysisMetadataRuleEligibilityResultStatus
{
    Evaluated,
    Invalid
}

public enum AnalysisMetadataRuleEligibilityDecisionKind
{
    SuggestionOnly,
    AutomaticEligible
}

/// <summary>
/// Immutable caller-supplied snapshot. Enabled keys are not wildcards, and
/// selected targets retain the complete target including lifecycle.
/// </summary>
public sealed record AnalysisMetadataRulePreferenceSnapshot
{
    public AnalysisMetadataRulePreferenceSnapshot(
        IEnumerable<string>? enabledRuleKeys,
        IEnumerable<AnalysisTargetIdentity>? selectedTargets)
    {
        EnabledRuleKeys = enabledRuleKeys is null
            ? null
            : Array.AsReadOnly(enabledRuleKeys.ToArray());
        SelectedTargets = selectedTargets is null
            ? null
            : Array.AsReadOnly(selectedTargets.ToArray());
    }

    public IReadOnlyList<string>? EnabledRuleKeys { get; }

    public IReadOnlyList<AnalysisTargetIdentity>? SelectedTargets { get; }
}

public sealed record AnalysisMetadataRuleEligibilityRequest(
    AnalysisArtifactPublicationRecord Publication,
    AnalysisManualHeadResult ManualHeadResult,
    AnalysisMetadataRulePreferenceSnapshot Preferences);

public sealed record AnalysisMetadataRuleEligibilityOrigin(
    string RuleKey,
    string Explanation);

public sealed record AnalysisMetadataRuleEligibilityDecision(
    string Tag,
    AnalysisMetadataRuleEligibilityDecisionKind Kind,
    IReadOnlyList<AnalysisMetadataRuleEligibilityOrigin> Origins,
    string ReasonCode);

public sealed record AnalysisMetadataRuleEligibilityResult
{
    private AnalysisMetadataRuleEligibilityResult(
        AnalysisMetadataRuleEligibilityResultStatus status,
        AnalysisArtifactPublicationRecord? publication,
        AnalysisManualHeadResult? manualHeadResult,
        IReadOnlyList<AnalysisTargetIdentity> selectedTargets,
        AnalysisTargetIdentity? matchedTarget,
        string? manualStateFingerprint,
        IReadOnlyList<AnalysisMetadataRuleEligibilityDecision> decisions,
        string? reasonCode)
    {
        Status = status;
        Publication = publication;
        ManualHeadResult = manualHeadResult;
        SelectedTargets = selectedTargets;
        MatchedTarget = matchedTarget;
        ManualStateFingerprint = manualStateFingerprint;
        Decisions = decisions;
        ReasonCode = reasonCode;
    }

    public AnalysisMetadataRuleEligibilityResultStatus Status { get; }

    public AnalysisArtifactPublicationRecord? Publication { get; }

    public AnalysisManualHeadResult? ManualHeadResult { get; }

    /// <summary>
    /// The exact determinant-only preference snapshot, ordered by target
    /// identity. Foreign targets may be present but never become eligible for
    /// this publication.
    /// </summary>
    public IReadOnlyList<AnalysisTargetIdentity> SelectedTargets { get; }

    /// <summary>
    /// The unique same-space/same-asset target whose current input versions
    /// match the artifact intent. Its complete value, including lifecycle and
    /// optional page order, is retained for later revalidation.
    /// </summary>
    public AnalysisTargetIdentity? MatchedTarget { get; }

    /// <summary>
    /// Current Manual fingerprint when the supplied Manual result is known.
    /// Null for Unknown or invalid Manual facts.
    /// </summary>
    public string? ManualStateFingerprint { get; }

    public IReadOnlyList<AnalysisMetadataRuleEligibilityDecision> Decisions
    {
        get;
    }

    public string? ReasonCode { get; }

    public bool HasAutomaticEligibility =>
        Status == AnalysisMetadataRuleEligibilityResultStatus.Evaluated
        && Decisions.Any(decision =>
            decision.Kind
                == AnalysisMetadataRuleEligibilityDecisionKind
                    .AutomaticEligible);

    internal static AnalysisMetadataRuleEligibilityResult Invalid(
        string reasonCode) =>
        new(
            AnalysisMetadataRuleEligibilityResultStatus.Invalid,
            publication: null,
            manualHeadResult: null,
            Array.Empty<AnalysisTargetIdentity>(),
            matchedTarget: null,
            manualStateFingerprint: null,
            Array.Empty<AnalysisMetadataRuleEligibilityDecision>(),
            reasonCode);

    internal static AnalysisMetadataRuleEligibilityResult Evaluated(
        AnalysisArtifactPublicationRecord publication,
        AnalysisManualHeadResult manualHeadResult,
        IReadOnlyList<AnalysisTargetIdentity> selectedTargets,
        AnalysisTargetIdentity? matchedTarget,
        string? manualStateFingerprint,
        IReadOnlyList<AnalysisMetadataRuleEligibilityDecision> decisions,
        string? reasonCode) =>
        new(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            publication,
            manualHeadResult,
            Array.AsReadOnly(selectedTargets.ToArray()),
            matchedTarget,
            manualStateFingerprint,
            Array.AsReadOnly(decisions.ToArray()),
            reasonCode);
}
