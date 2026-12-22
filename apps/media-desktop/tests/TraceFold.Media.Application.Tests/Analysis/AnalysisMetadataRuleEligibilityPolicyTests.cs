using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using Xunit;

namespace TraceFold.Media.Application.Tests.Analysis;

/// <summary>
/// Pure in-memory tests for metadata-rule eligibility. No database, file,
/// process, host, model, authority or product-UI path is opened.
/// </summary>
public sealed class AnalysisMetadataRuleEligibilityPolicyTests
{
    private const string AlbumRule = "metadata.album.vocabulary";
    private const string AuthorRule = "metadata.author.vocabulary";
    private const string ExtensionRule = "metadata.extension.category";
    private const string SourceDateRule = "metadata.source-date.year";

    private static readonly Guid SpaceId =
        Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherSpaceId =
        Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid AssetId =
        Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherAssetId =
        Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid ArtifactId =
        Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid JobId =
        Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid ManualRevisionId =
        Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset GeneratedAtUtc =
        new(2026, 11, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly string SourceSha =
        new('A', 64);
    private static readonly string OtherSourceSha =
        new('B', 64);
    private static readonly string ParameterFingerprint =
        new('C', 64);

    [Fact]
    public void Matching_enabled_rule_produces_one_automatic_decision()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisManualHeadResult manual = AbsentManual();
        string fingerprint = EmptyManualFingerprint(target);
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)),
            manualFingerprint: fingerprint);

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            manual,
            [ExtensionRule],
            [target]);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        Assert.True(result.HasAutomaticEligibility);
        AnalysisMetadataRuleEligibilityDecision decision =
            Assert.Single(result.Decisions);
        Assert.Equal("image", decision.Tag);
        Assert.Equal(
            AnalysisMetadataRuleEligibilityDecisionKind.AutomaticEligible,
            decision.Kind);
        Assert.Equal(
            AnalysisMetadataRuleEligibilityCodes.AutomaticEligibilityMet,
            decision.ReasonCode);
        Assert.Equal(
            [new AnalysisMetadataRuleEligibilityOrigin(
                ExtensionRule,
                ExtensionExplanation)],
            decision.Origins);
        Assert.Same(publication, result.Publication);
        Assert.Same(manual, result.ManualHeadResult);
        Assert.Equal(fingerprint, result.ManualStateFingerprint);
        Assert.Equal(target, result.MatchedTarget);
    }

    [Fact]
    public void Known_rule_not_enabled_produces_suggestion_only()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)));

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManual(),
            enabledRuleKeys: [],
            selectedTargets: [target]);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        Assert.False(result.HasAutomaticEligibility);
        AnalysisMetadataRuleEligibilityDecision decision =
            Assert.Single(result.Decisions);
        Assert.Equal(
            AnalysisMetadataRuleEligibilityDecisionKind.SuggestionOnly,
            decision.Kind);
        Assert.Equal(
            AnalysisMetadataRuleEligibilityCodes.RuleDisabled,
            decision.ReasonCode);
        Assert.Equal([target], result.SelectedTargets);
    }

    [Theory]
    [InlineData("no-candidates")]
    [InlineData("empty-selection")]
    [InlineData("enabled-rule-without-a-candidate")]
    public void Normal_nonmatching_states_remain_evaluated_and_nonautomatic(
        string caseName)
    {
        AnalysisTargetIdentity target = Target();
        string payload = caseName == "no-candidates"
            ? Payload()
            : Payload(
                Candidate("image", ExtensionRule, ExtensionExplanation));
        string[] enabled = caseName == "enabled-rule-without-a-candidate"
            ? [AuthorRule]
            : [ExtensionRule];
        AnalysisTargetIdentity[] selected = caseName == "empty-selection"
            ? []
            : [target];
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            payload);

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManual(),
            enabled,
            selected);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        Assert.False(result.HasAutomaticEligibility);
        Assert.DoesNotContain(
            result.Decisions,
            decision => decision.Kind
                == AnalysisMetadataRuleEligibilityDecisionKind
                    .AutomaticEligible);
        Assert.All(
            result.Decisions,
            decision => Assert.Equal(
                AnalysisMetadataRuleEligibilityDecisionKind.SuggestionOnly,
                decision.Kind));
    }

    [Theory]
    [InlineData(AnalysisArtifactState.Stale)]
    [InlineData(AnalysisArtifactState.Invalidated)]
    public void Stale_or_invalidated_publication_is_rejected(
        AnalysisArtifactState state)
    {
        AnalysisTargetIdentity target = Target();
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)),
            terminalState: state);

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManual(),
            [ExtensionRule],
            [target]);

        AssertInvalidWithoutPartialResult(result);
    }

    [Theory]
    [InlineData("foreign-space")]
    [InlineData("foreign-asset")]
    [InlineData("stale-source")]
    [InlineData("stale-metadata")]
    public void Artifact_input_mismatches_cannot_match_a_selected_target(
        string caseName)
    {
        AnalysisTargetIdentity artifactTarget = Target();
        AnalysisTargetIdentity selected = caseName switch
        {
            "foreign-space" => Target(spaceId: OtherSpaceId),
            "foreign-asset" => Target(assetId: OtherAssetId),
            "stale-source" => Target(sourceSha256: OtherSourceSha),
            "stale-metadata" => Target(metadataVersion: 8),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName))
        };
        AnalysisArtifactPublicationRecord publication = Publication(
            artifactTarget,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)));

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            ManualFor(selected, present: false),
            [ExtensionRule],
            [selected]);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        Assert.False(result.HasAutomaticEligibility);
        Assert.Null(result.MatchedTarget);
        Assert.DoesNotContain(
            result.Decisions,
            decision => decision.Kind
                == AnalysisMetadataRuleEligibilityDecisionKind
                    .AutomaticEligible);
    }

    [Fact]
    public void Foreign_and_local_targets_use_only_the_exact_local_snapshot()
    {
        AnalysisTargetIdentity local = Target();
        AnalysisTargetIdentity foreign = Target(
            spaceId: OtherSpaceId,
            assetId: OtherAssetId);
        AnalysisArtifactPublicationRecord publication = Publication(
            local,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)));

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManualFor(local),
            [ExtensionRule],
            [foreign, local]);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        Assert.True(result.HasAutomaticEligibility);
        Assert.Equal(local, result.MatchedTarget);
        AnalysisMetadataRuleEligibilityDecision decision =
            Assert.Single(result.Decisions);
        Assert.Equal(
            AnalysisMetadataRuleEligibilityDecisionKind.AutomaticEligible,
            decision.Kind);
    }

    [Fact]
    public void Lifecycle_only_change_is_a_current_match_and_preserves_the_full_target()
    {
        AnalysisTargetIdentity artifactTarget = Target(
            pageOrderVersion: 2,
            lifecycleVersion: 5);
        AnalysisTargetIdentity current = Target(
            pageOrderVersion: 9,
            lifecycleVersion: 12);
        AnalysisArtifactPublicationRecord publication = Publication(
            artifactTarget,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)));

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManualFor(current),
            [ExtensionRule],
            [current]);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        Assert.True(result.HasAutomaticEligibility);
        Assert.Equal(current, result.MatchedTarget);
        Assert.Equal(12, result.MatchedTarget!.LifecycleVersion);
        Assert.Equal(9, result.MatchedTarget.PageOrderVersion);
    }

    [Theory]
    [InlineData("lifecycle")]
    [InlineData("page-order")]
    public void Conflicting_current_snapshots_for_the_same_target_are_rejected(
        string dimension)
    {
        AnalysisTargetIdentity artifactTarget = Target();
        AnalysisTargetIdentity first = dimension == "lifecycle"
            ? Target(lifecycleVersion: 6)
            : Target(pageOrderVersion: 3);
        AnalysisTargetIdentity second = dimension == "lifecycle"
            ? Target(lifecycleVersion: 7)
            : Target(pageOrderVersion: 4);
        AnalysisArtifactPublicationRecord publication = Publication(
            artifactTarget,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)));

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManualFor(first),
            [ExtensionRule],
            [first, second]);

        AssertInvalidWithoutPartialResult(result);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("duplicate-enabled")]
    [InlineData("null-enabled-list")]
    [InlineData("null-target-list")]
    [InlineData("null-target-entry")]
    public void Malformed_or_unknown_preferences_reject_the_whole_request(
        string caseName)
    {
        AnalysisTargetIdentity target = Target();
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)));
        string[]? enabled = caseName switch
        {
            "unknown" => [ExtensionRule, "metadata.unknown"],
            "duplicate-enabled" => [ExtensionRule, ExtensionRule],
            "null-enabled-list" => null,
            _ => [ExtensionRule]
        };
        AnalysisTargetIdentity[]? selected = caseName switch
        {
            "null-target-list" => null,
            "null-target-entry" => [null!],
            _ => [target]
        };
        var preferences =
            new AnalysisMetadataRulePreferenceSnapshot(enabled, selected);

        AnalysisMetadataRuleEligibilityResult result =
            AnalysisMetadataRuleEligibilityPolicy.Evaluate(
                new AnalysisMetadataRuleEligibilityRequest(
                    publication,
                    AbsentManualFor(target),
                    preferences));

        AssertInvalidWithoutPartialResult(result);
        if (caseName == "unknown")
        {
            Assert.Equal(
                AnalysisMetadataRuleEligibilityCodes.UnknownRuleKey,
                result.ReasonCode);
        }
    }

    [Theory]
    [InlineData("found-match", true)]
    [InlineData("not-found-match", true)]
    [InlineData("found-null", false)]
    [InlineData("not-found-head", false)]
    [InlineData("unknown", false)]
    [InlineData("foreign-scope", false)]
    [InlineData("fingerprint-drift", false)]
    public void Manual_state_matrix_only_allows_matching_found_or_absent_state(
        string caseName,
        bool expectedAutomatic)
    {
        AnalysisTargetIdentity target = Target();
        AnalysisManualHead current = ManualHead(target);
        string currentFingerprint = ManualFingerprint(target, current);
        string emptyFingerprint = EmptyManualFingerprint(target);
        AnalysisManualHeadResult manual = caseName switch
        {
            "found-match" => Found(current),
            "not-found-match" => AbsentManualFor(target),
            "found-null" => new(
                AnalysisJobReadStatus.Found,
                Head: null,
                ReasonCode: null),
            "not-found-head" => new(
                AnalysisJobReadStatus.NotFound,
                current,
                ReasonCode: null),
            "unknown" => new(
                AnalysisJobReadStatus.Unknown,
                Head: null,
                ReasonCode: "manual.test.unknown"),
            "foreign-scope" => Found(ManualHead(
                Target(spaceId: OtherSpaceId))),
            "fingerprint-drift" => Found(current),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName))
        };
        string publicationFingerprint =
            caseName is "found-match" or "not-found-head"
                or "foreign-scope"
                ? currentFingerprint
                : emptyFingerprint;
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)),
            manualFingerprint: publicationFingerprint);

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            manual,
            [ExtensionRule],
            [target]);

        Assert.Equal(expectedAutomatic, result.HasAutomaticEligibility);
        if (expectedAutomatic)
        {
            Assert.Equal(
                AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
                result.Status);
            Assert.Contains(
                result.Decisions,
                decision => decision.Kind
                    == AnalysisMetadataRuleEligibilityDecisionKind
                        .AutomaticEligible);
        }
        else if (caseName is "unknown" or "fingerprint-drift")
        {
            Assert.Equal(
                AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
                result.Status);
            AnalysisMetadataRuleEligibilityDecision decision =
                Assert.Single(result.Decisions);
            Assert.Equal(
                AnalysisMetadataRuleEligibilityDecisionKind.SuggestionOnly,
                decision.Kind);
            Assert.Equal(
                caseName == "unknown"
                    ? AnalysisMetadataRuleEligibilityCodes.ManualUnknown
                    : AnalysisMetadataRuleEligibilityCodes
                        .ManualStateChanged,
                result.ReasonCode);
        }
        else
        {
            AssertInvalidWithoutPartialResult(result);
        }
    }

    [Theory]
    [InlineData("schema-version")]
    [InlineData("schema-key")]
    [InlineData("processor")]
    [InlineData("kind")]
    public void Schema_processor_or_kind_mismatch_rejects_the_whole_artifact(
        string caseName)
    {
        AnalysisTargetIdentity target = Target();
        string payload = Payload(
            Candidate("image", ExtensionRule, ExtensionExplanation));
        AnalysisArtifactPublicationRecord publication = caseName switch
        {
            "schema-version" => Publication(
                target,
                payload,
                schemaVersion:
                    AnalysisMetadataRulePayload.SchemaVersion + 1),
            "schema-key" => Publication(
                target,
                payload,
                schemaKey: "tracefold.analysis.metadata-rule-candidates.v2"),
            "processor" => Publication(
                target,
                payload,
                processor: OtherMetadataRuleProcessor()),
            "kind" => Publication(
                target,
                payload,
                processor: OcrProcessor(),
                kind: AnalysisArtifactKind.OcrText),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName))
        };

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManualFor(target),
            [ExtensionRule],
            [target]);

        AssertInvalidWithoutPartialResult(result);
    }

    [Theory]
    [InlineData("duplicate-entry")]
    [InlineData("reversed-array")]
    [InlineData("extra-root-field")]
    [InlineData("extra-candidate-field")]
    [InlineData("same-origin-different-explanation")]
    [InlineData("unknown-candidate-with-valid")]
    public void Canonical_payload_with_invalid_processor_shape_is_rejected(
        string caseName)
    {
        AnalysisTargetIdentity target = Target();
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            InvalidSemanticPayload(caseName));

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManualFor(target),
            [AuthorRule, ExtensionRule],
            [target]);

        AssertInvalidWithoutPartialResult(result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Same_tag_valid_origins_are_combined_into_one_decision(
        bool oneOriginEnabled)
    {
        AnalysisTargetIdentity target = Target();
        string payload = Payload(
            Candidate("image", AuthorRule, AuthorExplanation),
            Candidate("image", ExtensionRule, ExtensionExplanation));
        string[] enabled = oneOriginEnabled
            ? [ExtensionRule]
            : [];
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            payload);

        AnalysisMetadataRuleEligibilityResult result = Evaluate(
            publication,
            AbsentManualFor(target),
            enabled,
            [target]);

        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Evaluated,
            result.Status);
        AnalysisMetadataRuleEligibilityDecision decision =
            Assert.Single(result.Decisions);
        Assert.Equal("image", decision.Tag);
        Assert.Equal(
            oneOriginEnabled
                ? AnalysisMetadataRuleEligibilityDecisionKind
                    .AutomaticEligible
                : AnalysisMetadataRuleEligibilityDecisionKind
                    .SuggestionOnly,
            decision.Kind);
        Assert.Equal(
            [
                new AnalysisMetadataRuleEligibilityOrigin(
                    AuthorRule,
                    AuthorExplanation),
                new AnalysisMetadataRuleEligibilityOrigin(
                    ExtensionRule,
                    ExtensionExplanation)
            ],
            decision.Origins);
        Assert.Equal(oneOriginEnabled, result.HasAutomaticEligibility);
    }

    [Fact]
    public void Decision_order_is_stable_under_input_reordering()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisTargetIdentity foreign = Target(assetId: OtherAssetId);
        string payload = Payload(
            Candidate("Alpha", AuthorRule, AuthorExplanation),
            Candidate("zulu", ExtensionRule, ExtensionExplanation));
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            payload);

        AnalysisMetadataRuleEligibilityResult first = Evaluate(
            publication,
            AbsentManualFor(target),
            [ExtensionRule, AuthorRule],
            [foreign, target]);
        AnalysisMetadataRuleEligibilityResult second = Evaluate(
            publication,
            AbsentManualFor(target),
            [AuthorRule, ExtensionRule],
            [target, foreign]);

        Assert.Equal(first.Status, second.Status);
        Assert.Equal(
            first.Decisions.Select(decision => decision.Tag),
            second.Decisions.Select(decision => decision.Tag));
        Assert.Equal(
            ["Alpha", "zulu"],
            second.Decisions.Select(decision => decision.Tag));
        Assert.Equal([target, foreign], first.SelectedTargets);
        Assert.Equal([target, foreign], second.SelectedTargets);
        foreach (AnalysisMetadataRuleEligibilityDecision firstDecision
                 in first.Decisions)
        {
            AnalysisMetadataRuleEligibilityDecision secondDecision =
                Assert.Single(
                    second.Decisions,
                    decision => decision.Tag == firstDecision.Tag);
            Assert.Equal(firstDecision.Kind, secondDecision.Kind);
            Assert.Equal(
                firstDecision.Origins,
                secondDecision.Origins);
        }
    }

    [Fact]
    public void Output_is_immutable_and_retains_exact_provenance()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisManualHeadResult manual = AbsentManualFor(target);
        string fingerprint = EmptyManualFingerprint(target);
        AnalysisArtifactPublicationRecord publication = Publication(
            target,
            Payload(Candidate("image", ExtensionRule, ExtensionExplanation)),
            manualFingerprint: fingerprint);
        string[] enabledRuleKeys = [ExtensionRule];
        AnalysisTargetIdentity[] selectedTargets = [target];
        var preferences = new AnalysisMetadataRulePreferenceSnapshot(
            enabledRuleKeys,
            selectedTargets);
        enabledRuleKeys[0] = AuthorRule;
        selectedTargets[0] = Target(assetId: OtherAssetId);
        AnalysisMetadataRuleEligibilityResult result =
            AnalysisMetadataRuleEligibilityPolicy.Evaluate(
                new AnalysisMetadataRuleEligibilityRequest(
                    publication,
                    manual,
                    preferences));

        Assert.Same(publication, result.Publication);
        Assert.Same(manual, result.ManualHeadResult);
        Assert.Equal(target, result.MatchedTarget);
        Assert.Equal(fingerprint, result.ManualStateFingerprint);
        Assert.Equal([ExtensionRule], preferences.EnabledRuleKeys!);
        Assert.Equal([target], preferences.SelectedTargets!);
        Assert.Same(
            publication.Artifact,
            result.Publication!.Artifact);
        Assert.Equal(
            AnalysisMetadataRuleProcessor.ProcessorIdentity,
            result.Publication.Artifact.Intent.Processor);
        Assert.Equal(
            AnalysisMetadataRulePayload.SchemaKey,
            result.Publication.Artifact.SchemaKey);
        Assert.Equal(
            AnalysisMetadataRulePayload.SchemaVersion,
            result.Publication.Artifact.SchemaVersion);

        var decisions =
            Assert.IsAssignableFrom<IList<AnalysisMetadataRuleEligibilityDecision>>(
                result.Decisions);
        Assert.Throws<NotSupportedException>(() =>
            decisions[0] =
                new AnalysisMetadataRuleEligibilityDecision(
                    "changed",
                    AnalysisMetadataRuleEligibilityDecisionKind
                        .AutomaticEligible,
                    [],
                    AnalysisMetadataRuleEligibilityCodes
                        .AutomaticEligibilityMet));
        var targets =
            Assert.IsAssignableFrom<IList<AnalysisTargetIdentity>>(
                result.SelectedTargets);
        Assert.Throws<NotSupportedException>(() =>
            targets[0] = Target(assetId: OtherAssetId));
        AnalysisMetadataRuleEligibilityDecision decision =
            Assert.Single(result.Decisions);
        var origins =
            Assert.IsAssignableFrom<IList<AnalysisMetadataRuleEligibilityOrigin>>(
                decision.Origins);
        Assert.Throws<NotSupportedException>(() =>
            origins[0] =
                new AnalysisMetadataRuleEligibilityOrigin(
                    AuthorRule,
                    AuthorExplanation));
    }

    private static AnalysisMetadataRuleEligibilityResult Evaluate(
        AnalysisArtifactPublicationRecord publication,
        AnalysisManualHeadResult manual,
        IReadOnlyList<string> enabledRuleKeys,
        IReadOnlyList<AnalysisTargetIdentity> selectedTargets) =>
        AnalysisMetadataRuleEligibilityPolicy.Evaluate(
            new AnalysisMetadataRuleEligibilityRequest(
                publication,
                manual,
                new AnalysisMetadataRulePreferenceSnapshot(
                    enabledRuleKeys,
                    selectedTargets)));

    private static AnalysisTargetIdentity Target(
        Guid? spaceId = null,
        Guid? assetId = null,
        string? sourceSha256 = null,
        long metadataVersion = 3,
        long? pageOrderVersion = 2,
        long lifecycleVersion = 5) =>
        AnalysisTargetIdentity.Create(
            spaceId ?? SpaceId,
            assetId ?? AssetId,
            sourceSha256 ?? SourceSha,
            metadataVersion,
            pageOrderVersion,
            lifecycleVersion);

    private static AnalysisArtifactPublicationRecord Publication(
        AnalysisTargetIdentity target,
        string canonicalPayloadJson,
        AnalysisProcessorIdentity? processor = null,
        int schemaVersion = AnalysisMetadataRulePayload.SchemaVersion,
        string schemaKey = AnalysisMetadataRulePayload.SchemaKey,
        AnalysisArtifactKind kind =
            AnalysisArtifactKind.MetadataTagCandidates,
        AnalysisArtifactState? terminalState = null,
        string? manualFingerprint = null)
    {
        AnalysisProcessorIdentity selectedProcessor =
            processor ?? AnalysisMetadataRuleProcessor.ProcessorIdentity;
        AnalysisIntentIdentity intent = AnalysisIntentIdentity.Create(
            target,
            selectedProcessor,
            AnalysisWholeAssetLocator.Instance,
            ParameterFingerprint);
        var draft = new AnalysisArtifactDraft(
            schemaVersion,
            schemaKey,
            kind,
            canonicalPayloadJson,
            parentArtifactIds: []);
        AnalysisArtifact artifact = AnalysisArtifact.Create(
            ArtifactId,
            JobId,
            intent,
            draft,
            GeneratedAtUtc);
        if (terminalState == AnalysisArtifactState.Stale)
        {
            artifact = artifact.MarkStale(
                "test.stale",
                GeneratedAtUtc.AddSeconds(1));
        }
        else if (terminalState == AnalysisArtifactState.Invalidated)
        {
            artifact = artifact.Invalidate(
                "test.invalidated",
                GeneratedAtUtc.AddSeconds(1));
        }
        else if (terminalState is not null)
        {
            throw new ArgumentOutOfRangeException(nameof(terminalState));
        }
        return new AnalysisArtifactPublicationRecord(
            artifact,
            manualFingerprint ?? EmptyManualFingerprint(target),
            GeneratedAtUtc.AddSeconds(2));
    }

    private static AnalysisProcessorIdentity OtherMetadataRuleProcessor() =>
        AnalysisProcessorIdentity.Create(
            processorKey: "analysis.metadata-rules.other",
            processorVersion: "1",
            AnalysisCapability.MetadataRuleCandidates,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.MetadataVersion);

    private static AnalysisProcessorIdentity OcrProcessor() =>
        AnalysisProcessorIdentity.Create(
            processorKey: "analysis.ocr",
            processorVersion: "1",
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);

    private static AnalysisManualHeadResult AbsentManual() =>
        AbsentManualFor(Target());

    private static AnalysisManualHeadResult AbsentManualFor(
        AnalysisTargetIdentity target) =>
        new(
            AnalysisJobReadStatus.NotFound,
            Head: null,
            ReasonCode: null);

    private static AnalysisManualHeadResult Found(AnalysisManualHead head) =>
        new(
            AnalysisJobReadStatus.Found,
            head,
            ReasonCode: null);

    private static AnalysisManualHead ManualHead(
        AnalysisTargetIdentity target) =>
        new(
            ManualScope(target),
            revision: 4,
            ManualRevisionId);

    private static AnalysisManualHeadResult ManualFor(
        AnalysisTargetIdentity target,
        bool present) =>
        present
            ? Found(ManualHead(target))
            : AbsentManualFor(target);

    private static AnalysisManualScope ManualScope(
        AnalysisTargetIdentity target) =>
        new(
            target.SpaceId,
            target.AssetId,
            AnalysisArtifactKind.MetadataTagCandidates,
            AnalysisWholeAssetLocator.Instance);

    private static string ManualFingerprint(
        AnalysisTargetIdentity target,
        AnalysisManualHead head) =>
        AnalysisManualStateFingerprint.Compute(
            ManualScope(target),
            head);

    private static string EmptyManualFingerprint(
        AnalysisTargetIdentity target) =>
        AnalysisManualStateFingerprint.Compute(
            ManualScope(target),
            head: null);

    private static string Payload(
        params CandidateFixture[] candidates) =>
        AnalysisMetadataRulePayload.Serialize(
            candidates.Select(candidate =>
                new AnalysisMetadataTagCandidate(
                    candidate.Tag,
                    candidate.RuleKey,
                    candidate.Explanation)));

    private static CandidateFixture Candidate(
        string tag,
        string ruleKey,
        string explanation) =>
        new(tag, ruleKey, explanation);

    private static string InvalidSemanticPayload(string caseName)
    {
        CandidateFixture valid = Candidate(
            "image",
            ExtensionRule,
            ExtensionExplanation);
        return caseName switch
        {
            "duplicate-entry" =>
                CanonicalPayload(
                    CandidateJson(valid),
                    CandidateJson(valid)),
            "reversed-array" =>
                CanonicalPayload(
                    CandidateJson(Candidate(
                        "zulu",
                        SourceDateRule,
                        SourceDateExplanation)),
                    CandidateJson(Candidate(
                        "Alpha",
                        AuthorRule,
                        AuthorExplanation))),
            "extra-root-field" =>
                $"{{\"candidates\":[{CandidateJson(valid)}],\"version\":1}}",
            "extra-candidate-field" =>
                CanonicalPayload(
                    CandidateJson(valid, includeConfidence: true)),
            "same-origin-different-explanation" =>
                CanonicalPayload(
                    CandidateJson(Candidate(
                        "image",
                        ExtensionRule,
                        "Explanation A.")),
                    CandidateJson(Candidate(
                        "image",
                        ExtensionRule,
                        "Explanation B.")),
                    CandidateJson(Candidate(
                        "zulu",
                        SourceDateRule,
                        SourceDateExplanation))),
            "unknown-candidate-with-valid" =>
                CanonicalPayload(
                    CandidateJson(Candidate(
                        "aardvark",
                        "metadata.unknown",
                        "Unknown rule.")),
                    CandidateJson(valid)),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName))
        };
    }

    private static string CanonicalPayload(
        params string[] candidateJson) =>
        $"{{\"candidates\":[{string.Join(',', candidateJson)}]}}";

    private static string CandidateJson(
        CandidateFixture candidate,
        bool includeConfidence = false)
    {
        string confidence = includeConfidence
            ? "\"confidence\":1,"
            : string.Empty;
        string json = $"{{\"explanation\":\"{candidate.Explanation}\","
            + $"\"ruleKey\":\"{candidate.RuleKey}\","
            + $"\"tag\":\"{candidate.Tag}\"}}";
        return json.Insert(1, confidence);
    }

    private static void AssertInvalidWithoutPartialResult(
        AnalysisMetadataRuleEligibilityResult result)
    {
        Assert.Equal(
            AnalysisMetadataRuleEligibilityResultStatus.Invalid,
            result.Status);
        Assert.False(result.HasAutomaticEligibility);
        Assert.Null(result.Publication);
        Assert.Null(result.ManualHeadResult);
        Assert.Null(result.MatchedTarget);
        Assert.Null(result.ManualStateFingerprint);
        Assert.Empty(result.SelectedTargets);
        Assert.Empty(result.Decisions);
        Assert.False(string.IsNullOrWhiteSpace(result.ReasonCode));
    }

    private const string ExtensionExplanation =
        "The explicit file extension matches this media category.";
    private const string AuthorExplanation =
        "The explicit author matches the allowed vocabulary.";
    private const string SourceDateExplanation =
        "The explicit source date supplies this year.";

    private readonly record struct CandidateFixture(
        string Tag,
        string RuleKey,
        string Explanation);
}
