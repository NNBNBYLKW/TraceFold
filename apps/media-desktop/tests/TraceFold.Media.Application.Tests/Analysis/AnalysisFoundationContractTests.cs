using System.Text.Json;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using Xunit;

namespace TraceFold.Media.Application.Tests.Analysis;

/// <summary>
/// Pure domain/application contracts. These tests do not read content, request a
/// grant, access SQLite, create a worker or run a model.
/// </summary>
public sealed class AnalysisFoundationContractTests
{
    private static readonly Guid PageId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid TrackId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid SpaceId =
        Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid AssetId =
        Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid JobId =
        Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid OwnerId =
        Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid OwnershipToken =
        Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);
    private const string SourceSha =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ChangedSourceSha =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string ParametersSha =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    [Fact]
    public void Whole_asset_is_a_distinct_singleton_locator()
    {
        AnalysisWholeAssetLocator locator =
            AnalysisWholeAssetLocator.Instance;

        Assert.Same(
            locator,
            AnalysisWholeAssetLocator.Instance);
        Assert.Equal(
            AnalysisLocatorKind.WholeAsset,
            locator.Kind);
    }

    [Fact]
    public void Page_region_captures_stable_page_and_pixel_geometry()
    {
        var locator = new AnalysisPageRegionLocator(
            PageId,
            left: 10,
            top: 20,
            width: 30,
            height: 40);

        Assert.Equal(AnalysisLocatorKind.PageRegion, locator.Kind);
        Assert.Equal(PageId, locator.PageId);
        Assert.Equal(10, locator.Left);
        Assert.Equal(20, locator.Top);
        Assert.Equal(30, locator.Width);
        Assert.Equal(40, locator.Height);
        Assert.NotEqual(Guid.Empty, locator.PageId);
    }

    [Fact]
    public void Page_region_accepts_an_independently_checked_half_open_max_boundary()
    {
        var locator = new AnalysisPageRegionLocator(
            PageId,
            left: int.MaxValue - 1,
            top: int.MaxValue - 1,
            width: 1,
            height: 1);

        Assert.Equal(
            int.MaxValue,
            (long)locator.Left + locator.Width);
        Assert.Equal(
            int.MaxValue,
            (long)locator.Top + locator.Height);
    }

    [Fact]
    public void Page_region_rejects_empty_identity_invalid_geometry_and_overflow()
    {
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                Guid.Empty, 0, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                PageId, -1, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                PageId, 0, -1, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                PageId, 0, 0, 0, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                PageId, 0, 0, 1, 0));
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                PageId, int.MaxValue, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisPageRegionLocator(
                PageId, 0, int.MaxValue, 1, 1));
    }

    [Fact]
    public void Page_and_face_regions_remain_distinct_at_the_same_page_and_geometry()
    {
        var page = new AnalysisPageRegionLocator(
            PageId, 5, 6, 7, 8);
        var face = new AnalysisFaceRegionLocator(
            PageId, 0, 5, 6, 7, 8);

        Assert.Equal(PageId, page.PageId);
        Assert.Equal(PageId, face.PageId);
        Assert.NotEqual<AnalysisLocator>(page, face);
        Assert.NotEqual(page.Kind, face.Kind);
        Assert.Equal(0, face.FaceOrdinal);
    }

    [Fact]
    public void Audio_range_captures_stable_track_and_half_open_milliseconds()
    {
        var locator = new AnalysisAudioRangeLocator(
            TrackId,
            startMilliseconds: 0,
            endMilliseconds: 1);

        Assert.Equal(AnalysisLocatorKind.AudioRange, locator.Kind);
        Assert.Equal(TrackId, locator.TrackId);
        Assert.Equal(0, locator.StartMilliseconds);
        Assert.Equal(1, locator.EndMilliseconds);
        Assert.True(
            locator.EndMilliseconds
            > locator.StartMilliseconds);
    }

    [Fact]
    public void Audio_range_rejects_empty_track_negative_start_and_non_advancing_end()
    {
        AssertInvalidLocator(() =>
            _ = new AnalysisAudioRangeLocator(
                Guid.Empty, 0, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisAudioRangeLocator(
                TrackId, -1, 0));
        AssertInvalidLocator(() =>
            _ = new AnalysisAudioRangeLocator(
                TrackId, 5, 5));
        AssertInvalidLocator(() =>
            _ = new AnalysisAudioRangeLocator(
                TrackId, 6, 5));
    }

    [Fact]
    public void Face_region_captures_page_ordinal_and_pixel_geometry()
    {
        var locator = new AnalysisFaceRegionLocator(
            PageId,
            faceOrdinal: 2,
            left: 11,
            top: 12,
            width: 13,
            height: 14);

        Assert.Equal(AnalysisLocatorKind.FaceRegion, locator.Kind);
        Assert.Equal(PageId, locator.PageId);
        Assert.Equal(2, locator.FaceOrdinal);
        Assert.Equal(11, locator.Left);
        Assert.Equal(12, locator.Top);
        Assert.Equal(13, locator.Width);
        Assert.Equal(14, locator.Height);
    }

    [Fact]
    public void Face_region_rejects_empty_identity_negative_ordinal_and_invalid_geometry()
    {
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                Guid.Empty, 0, 0, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, -1, 0, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, 0, -1, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, 0, 0, -1, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, 0, 0, 0, 0, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, 0, 0, 0, 1, 0));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, 0, int.MaxValue, 0, 1, 1));
        AssertInvalidLocator(() =>
            _ = new AnalysisFaceRegionLocator(
                PageId, 0, 0, int.MaxValue, 1, 1));
    }

    [Fact]
    public void Target_identity_rejects_missing_ids_invalid_sha_and_nonpositive_versions()
    {
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                Guid.Empty,
                AssetId,
                SourceSha,
                0,
                1,
                1));
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                SpaceId,
                Guid.Empty,
                SourceSha,
                0,
                1,
                1));
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                SpaceId,
                AssetId,
                "",
                0,
                1,
                1));
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                SpaceId,
                AssetId,
                new string('G', 64),
                0,
                1,
                1));
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                SpaceId,
                AssetId,
                SourceSha,
                -1,
                1,
                1));
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                SpaceId,
                AssetId,
                SourceSha,
                0,
                0,
                1));
        AssertInvalidIdentity(() => _ =
            AnalysisTargetIdentity.Create(
                SpaceId,
                AssetId,
                SourceSha,
                0,
                1,
                0));
    }

    [Fact]
    public void Target_identity_normalizes_fingerprint_and_keeps_versions_distinct()
    {
        AnalysisTargetIdentity target = Target(
            sourceSha: SourceSha.ToLowerInvariant(),
            metadataVersion: 7,
            pageOrderVersion: 3,
            lifecycleVersion: 2);

        Assert.Equal(SpaceId, target.SpaceId);
        Assert.Equal(AssetId, target.AssetId);
        Assert.Equal(SourceSha, target.SourceSha256);
        Assert.Equal(7, target.MetadataVersion);
        Assert.True(target.PageOrderVersion.HasValue);
        Assert.Equal(3L, target.PageOrderVersion.Value);
        Assert.Equal(2, target.LifecycleVersion);
    }

    [Fact]
    public void Processor_identity_requires_content_and_known_dependency_bits()
    {
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "processor",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.None));
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "processor",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256
                    | (AnalysisInputDependency)(1 << 7)));
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256));
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "processor",
                "",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256));
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "processor",
                "1",
                (AnalysisCapability)99,
                AnalysisInputDependency.ContentSha256));
    }

    [Fact]
    public void Metadata_rule_processor_must_declare_metadata_dependency()
    {
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "metadata-rule",
                "1",
                AnalysisCapability.MetadataRuleCandidates,
                AnalysisInputDependency.ContentSha256));

        AnalysisProcessorIdentity processor =
            AnalysisProcessorIdentity.Create(
                "metadata-rule",
                "1",
                AnalysisCapability.MetadataRuleCandidates,
                AnalysisInputDependency.ContentSha256
                    | AnalysisInputDependency.MetadataVersion);
        Assert.True(processor.InputDependencies.HasFlag(
            AnalysisInputDependency.MetadataVersion));
    }

    [Fact]
    public void Processor_model_key_and_version_must_be_paired_and_valid()
    {
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "ocr",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                modelKey: "model"));
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "ocr",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                modelVersion: "1"));
        AssertInvalidIdentity(() =>
            _ = AnalysisProcessorIdentity.Create(
                "ocr",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                modelKey: "\t",
                modelVersion: "1"));

        AnalysisProcessorIdentity processor =
            AnalysisProcessorIdentity.Create(
                "ocr",
                "1",
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                modelKey: "local-ocr",
                modelVersion: "2026.1");
        Assert.True(processor.UsesModel);
        Assert.Equal("local-ocr", processor.ModelKey);
        Assert.Equal("2026.1", processor.ModelVersion);
    }

    [Fact]
    public void Content_only_processor_ignores_unrelated_versions()
    {
        AnalysisTargetIdentity first = Target(
            metadataVersion: 2,
            pageOrderVersion: null,
            lifecycleVersion: 4);
        AnalysisTargetIdentity changed = Target(
            metadataVersion: 9,
            pageOrderVersion: 8,
            lifecycleVersion: 7);
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity firstIntent = Intent(
            first,
            processor);
        AnalysisIntentIdentity changedIntent = Intent(
            changed,
            processor);

        Assert.Null(firstIntent.InputVersions.MetadataVersion);
        Assert.Null(firstIntent.InputVersions.PageOrderVersion);
        Assert.Equal(firstIntent, changedIntent);
        Assert.True(firstIntent.MatchesCurrentInput(changed));
    }

    [Fact]
    public void Metadata_rule_tracks_metadata_change_but_not_unrelated_page_order()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.MetadataRuleCandidates,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.MetadataVersion);
        AnalysisIntentIdentity baseline = Intent(Target(
            metadataVersion: 2,
            pageOrderVersion: 3), processor);
        AnalysisIntentIdentity pageChanged = Intent(Target(
            metadataVersion: 2,
            pageOrderVersion: 4), processor);
        AnalysisIntentIdentity metadataChanged = Intent(Target(
            metadataVersion: 3,
            pageOrderVersion: 3), processor);

        Assert.Equal(baseline, pageChanged);
        Assert.NotEqual(baseline, metadataChanged);
        Assert.Null(baseline.InputVersions.PageOrderVersion);
        Assert.Equal<long?>(
            2L,
            baseline.InputVersions.MetadataVersion);
    }

    [Fact]
    public void Explicit_page_order_dependency_changes_key_only_for_page_order()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.PageOrderVersion);
        AnalysisIntentIdentity baseline = Intent(Target(
            metadataVersion: 2,
            pageOrderVersion: 3), processor);
        AnalysisIntentIdentity metadataChanged = Intent(Target(
            metadataVersion: 4,
            pageOrderVersion: 3), processor);
        AnalysisIntentIdentity pageChanged = Intent(Target(
            metadataVersion: 2,
            pageOrderVersion: 5), processor);

        Assert.Equal(baseline, metadataChanged);
        Assert.NotEqual(baseline, pageChanged);
        Assert.Null(baseline.InputVersions.MetadataVersion);
        Assert.Equal<long?>(
            3L,
            baseline.InputVersions.PageOrderVersion);
    }

    [Theory]
    [InlineData(AnalysisCapability.Ocr)]
    [InlineData(AnalysisCapability.FaceClustering)]
    public void Per_page_content_only_capability_does_not_imply_page_order(
        AnalysisCapability capability)
    {
        AnalysisProcessorIdentity processor = Processor(
            capability,
            AnalysisInputDependency.ContentSha256);
        var locator = new AnalysisPageRegionLocator(
            PageId, 0, 0, 1, 1);
        AnalysisTargetIdentity baselineTarget =
            Target(pageOrderVersion: null);
        AnalysisTargetIdentity reorderedTarget =
            Target(pageOrderVersion: 3);
        AnalysisIntentIdentity baseline = Intent(
            baselineTarget,
            processor,
            locator);
        AnalysisIntentIdentity reordered = Intent(
            reorderedTarget,
            processor,
            locator);
        AnalysisArtifact artifact = AnalysisArtifact.Create(
            Guid.NewGuid(),
            JobId,
            baseline,
            new AnalysisArtifactDraft(
                1,
                "schema",
                capability == AnalysisCapability.Ocr
                    ? AnalysisArtifactKind.OcrText
                    : AnalysisArtifactKind.FaceClusters,
                "{}",
                []),
            ObservedAt.AddMinutes(1));

        Assert.False(processor.InputDependencies.HasFlag(
            AnalysisInputDependency.PageOrderVersion));
        Assert.Equal(baseline, reordered);
        Assert.True(artifact.Intent.MatchesCurrentInput(
            reorderedTarget));
        Assert.Equal(AnalysisArtifactState.Fresh, artifact.State);
    }

    [Fact]
    public void Unobserved_page_order_is_allowed_only_without_that_dependency()
    {
        AnalysisTargetIdentity unobserved = Target(
            pageOrderVersion: null);
        AnalysisProcessorIdentity contentOnly = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity intent = Intent(
            unobserved,
            contentOnly);
        Assert.Null(unobserved.PageOrderVersion);
        Assert.Null(intent.InputVersions.PageOrderVersion);

        AnalysisIntentIdentity metadataRuleIntent = Intent(
            unobserved,
            Processor(
                AnalysisCapability.MetadataRuleCandidates,
                AnalysisInputDependency.ContentSha256
                    | AnalysisInputDependency.MetadataVersion));
        Assert.Null(metadataRuleIntent.InputVersions.PageOrderVersion);

        AnalysisProcessorIdentity orderSensitive = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.PageOrderVersion);
        AssertInvalidIdentity(() =>
            _ = AnalysisIntentIdentity.Create(
                unobserved,
                orderSensitive,
                AnalysisWholeAssetLocator.Instance,
                ParametersSha));
    }

    [Fact]
    public void Intent_parameter_hash_and_locator_identity_change_the_key()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity baseline = Intent(
            target,
            processor,
            AnalysisWholeAssetLocator.Instance,
            ParametersSha.ToLowerInvariant());
        AnalysisIntentIdentity changedParameters = Intent(
            target,
            processor,
            AnalysisWholeAssetLocator.Instance,
            new string('D', 64));
        AnalysisIntentIdentity changedLocator = Intent(
            target,
            processor,
            new AnalysisPageRegionLocator(
                PageId, 0, 0, 1, 1));

        Assert.Equal(ParametersSha, baseline.ParameterFingerprint);
        Assert.NotEqual(baseline, changedParameters);
        Assert.NotEqual(baseline, changedLocator);
    }

    [Fact]
    public void Intent_matches_only_the_same_scope_content_and_declared_versions()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Transcription,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity intent = Intent(
            Target(lifecycleVersion: 1),
            processor);

        Assert.True(intent.MatchesCurrentInput(
            Target(
                metadataVersion: 99,
                pageOrderVersion: 99,
                lifecycleVersion: 2)));
        Assert.False(intent.MatchesCurrentInput(
            Target(sourceSha: ChangedSourceSha)));
        Assert.False(intent.MatchesCurrentInput(
            Target(spaceId: Guid.NewGuid())));
        Assert.False(intent.MatchesCurrentInput(
            Target(assetId: Guid.NewGuid())));
    }

    [Fact]
    public void Intent_rejects_null_inputs_and_invalid_parameter_fingerprint()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);

        AssertInvalidIdentity(() =>
            _ = AnalysisIntentIdentity.Create(
                null!,
                processor,
                AnalysisWholeAssetLocator.Instance,
                ParametersSha));
        AssertInvalidIdentity(() =>
            _ = AnalysisIntentIdentity.Create(
                target,
                null!,
                AnalysisWholeAssetLocator.Instance,
                ParametersSha));
        AssertInvalidIdentity(() =>
            _ = AnalysisIntentIdentity.Create(
                target,
                processor,
                null!,
                ParametersSha));
        AssertInvalidIdentity(() =>
            _ = AnalysisIntentIdentity.Create(
                target,
                processor,
                AnalysisWholeAssetLocator.Instance,
                "not-a-fingerprint"));
    }

    [Fact]
    public void Canonical_json_sorts_objects_but_preserves_array_order()
    {
        AnalysisCanonicalValue objectA = AnalysisCanonicalValue.FromObject(
        [
            new("b", AnalysisCanonicalValue.FromInteger(2)),
            new("a", AnalysisCanonicalValue.FromInteger(1))
        ]);
        AnalysisCanonicalValue objectB = AnalysisCanonicalValue.FromObject(
        [
            new("a", AnalysisCanonicalValue.FromInteger(1)),
            new("b", AnalysisCanonicalValue.FromInteger(2))
        ]);
        AnalysisCanonicalValue arrayA = AnalysisCanonicalValue.FromArray(
        [
            AnalysisCanonicalValue.FromInteger(1),
            AnalysisCanonicalValue.FromInteger(2)
        ]);
        AnalysisCanonicalValue arrayB = AnalysisCanonicalValue.FromArray(
        [
            AnalysisCanonicalValue.FromInteger(2),
            AnalysisCanonicalValue.FromInteger(1)
        ]);

        Assert.Equal(
            AnalysisCanonicalJson.Serialize(objectA),
            AnalysisCanonicalJson.Serialize(objectB));
        Assert.Equal(
            "{\"a\":1,\"b\":2}",
            AnalysisCanonicalJson.Serialize(objectA));
        Assert.NotEqual(
            AnalysisCanonicalJson.Serialize(arrayA),
            AnalysisCanonicalJson.Serialize(arrayB));
    }

    [Fact]
    public void Canonical_json_rejects_duplicate_invalid_and_null_members()
    {
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromObject(
            [
                new("same", AnalysisCanonicalValue.FromInteger(1)),
                new("same", AnalysisCanonicalValue.FromInteger(2))
            ]));
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromObject(
            [
                new("", AnalysisCanonicalValue.FromInteger(1))
            ]));
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromObject(
            [
                new("null", null!)
            ]));
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromArray(
            [
                null!
            ]));
    }

    [Fact]
    public void Canonical_json_rejects_malformed_unicode_and_accepts_astral_text()
    {
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromString("\uD800"));
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromString("\uDC00"));
        Assert.Throws<ArgumentException>(() =>
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "\uD800",
                    AnalysisCanonicalValue.FromInteger(1))
            ]));

        const string astral = "cafe\u0301 \U0001F642";
        string serialized = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromString(astral));
        Assert.NotEmpty(serialized);
        Assert.Equal(
            serialized,
            AnalysisCanonicalJson.Serialize(
                AnalysisCanonicalValue.FromString(astral)));
    }

    [Fact]
    public void Parameter_fingerprint_is_order_stable_and_value_sensitive()
    {
        KeyValuePair<string, AnalysisCanonicalValue>[] first =
        [
            new("b", AnalysisCanonicalValue.FromString("two")),
            new("a", AnalysisCanonicalValue.FromInteger(1))
        ];
        KeyValuePair<string, AnalysisCanonicalValue>[] reordered =
        [
            new("a", AnalysisCanonicalValue.FromInteger(1)),
            new("b", AnalysisCanonicalValue.FromString("two"))
        ];
        KeyValuePair<string, AnalysisCanonicalValue>[] changed =
        [
            new("a", AnalysisCanonicalValue.FromInteger(2)),
            new("b", AnalysisCanonicalValue.FromString("two"))
        ];

        string firstFingerprint =
            AnalysisCanonicalJson.ComputeParameterFingerprint(first);
        string reorderedFingerprint =
            AnalysisCanonicalJson.ComputeParameterFingerprint(reordered);
        string changedFingerprint =
            AnalysisCanonicalJson.ComputeParameterFingerprint(changed);

        Assert.Matches("^[0-9A-F]{64}$", firstFingerprint);
        Assert.Equal(firstFingerprint, reorderedFingerprint);
        Assert.NotEqual(firstFingerprint, changedFingerprint);
    }

    [Fact]
    public void Canonical_policy_accepts_only_the_restricted_compact_profile()
    {
        const string valid =
            "{\"a\":1,\"b\":[true,null,\"text\"]}";

        Assert.True(AnalysisCanonicalJsonPolicy.IsCanonical(
            valid));
        Assert.Equal(
            valid,
            AnalysisCanonicalJsonPolicy.RequireCanonical(
                valid,
                AnalysisContractCode.InvalidArtifact));
        foreach (string invalid in new[]
        {
            "",
            " ",
            "{ \"a\":1}",
            "{\"b\":1,\"a\":2}",
            "{\"a\":1,\"a\":2}",
            "{\"a\":1.5}",
            "{\"a\":1e0}",
            "{\"a\":1,}",
            "{\"a\":1}//comment"
        })
        {
            Assert.False(
                AnalysisCanonicalJsonPolicy.IsCanonical(
                    invalid),
                invalid);
            AssertInvalidCode(
                AnalysisContractCode.InvalidArtifact,
                () => _ =
                    AnalysisCanonicalJsonPolicy.RequireCanonical(
                        invalid,
                        AnalysisContractCode.InvalidArtifact));
        }
    }

    [Fact]
    public void Artifact_and_manual_text_must_already_be_canonical()
    {
        string canonical =
            "{\"tag\":\"image\"}";
        AnalysisArtifactDraft draft = MetadataDraft(canonical);
        Assert.Equal(
            canonical,
            draft.CanonicalPayloadJson);
        AnalysisManualRevision manual = ManualRevision(
            revision: 1,
            excludesMachineResult: false);
        Assert.Equal(
            canonical,
            manual.CanonicalValueJson);

        foreach (string invalid in new[]
        {
            "{ \"tag\":\"image\"}",
            "{\"tag\": \"image\"}",
            "{\"tag\":\"image\",\"tag\":\"video\"}",
            "{\"tag\":1.5}"
        })
        {
            AssertInvalidArtifact(() =>
                _ = MetadataDraft(invalid));
            AssertInvalidManual(() =>
                _ = ManualRevisionWithValue(
                    invalid,
                    revisionId: Guid.NewGuid(),
                    supersedesRevisionId: null));
        }
    }

    [Fact]
    public void Manual_revision_cannot_supersede_itself()
    {
        Guid revisionId = Guid.NewGuid();

        AssertInvalidManual(() =>
            _ = ManualRevisionWithValue(
                "{\"tag\":\"image\"}",
                revisionId,
                supersedesRevisionId: revisionId));
    }

    [Fact]
    public void Grant_creation_sorts_unique_capabilities_and_validates_bounds()
    {
        DateTimeOffset issued = new(
            2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        AnalysisGrant grant = Grant(
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1),
            capabilities:
            [
                AnalysisCapability.Transcription,
                AnalysisCapability.Ocr,
                AnalysisCapability.Ocr
            ]);

        Assert.Equal(
            [AnalysisCapability.Ocr, AnalysisCapability.Transcription],
            grant.Capabilities);
        AssertInvalidGrant(() => _ = Grant(
            grantId: Guid.Empty,
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1)));
        AssertInvalidGrant(() => _ = Grant(
            capabilities: [],
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1)));
        AssertInvalidGrant(() => _ = Grant(
            issuedAtUtc: issued,
            expiresAtUtc: issued));
        AssertInvalidGrant(() => _ = Grant(
            issuedAtUtc: default(DateTimeOffset),
            expiresAtUtc: issued.AddHours(1)));
    }

    [Fact]
    public void Grant_validation_reports_current_source_revocation_scope_and_capability_state()
    {
        DateTimeOffset issued = new(
            2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        AnalysisTargetIdentity target = Target();
        AnalysisLocator locator =
            AnalysisWholeAssetLocator.Instance;
        AnalysisGrant grant = Grant(
            target: target,
            locator: locator,
            capabilities: [AnalysisCapability.Ocr],
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1),
            sourceRevision: 5,
            revocationGeneration: 2);
        AnalysisGrantValidationRequest request = GrantRequest(
            grant,
            AnalysisCapability.Ocr,
            issued.AddMinutes(10));

        Assert.Equal(
            AnalysisGrantValidationStatus.NotFound,
            AnalysisGrantValidationRules.Evaluate(
                null,
                request,
                new(5, 2)).Status);
        Assert.Equal(
            AnalysisGrantValidationStatus.SourceChanged,
            AnalysisGrantValidationRules.Evaluate(
                grant,
                request,
                new(6, 2)).Status);
        Assert.Equal(
            AnalysisGrantValidationStatus.Revoked,
            AnalysisGrantValidationRules.Evaluate(
                grant,
                request,
                new(5, 3)).Status);
        Assert.Equal(
            AnalysisGrantValidationStatus.Expired,
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    AnalysisCapability.Ocr,
                    issued.AddHours(1)),
                new(5, 2)).Status);
        Assert.Equal(
            AnalysisGrantValidationStatus.ScopeMismatch,
            AnalysisGrantValidationRules.Evaluate(
                grant,
                new(
                    grant.GrantId,
                    Target(assetId: Guid.NewGuid()),
                    locator,
                    AnalysisCapability.Ocr,
                    issued.AddMinutes(10)),
                new(5, 2)).Status);
        Assert.Equal(
            AnalysisGrantValidationStatus.CapabilityMissing,
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    AnalysisCapability.Transcription,
                    issued.AddMinutes(10)),
                new(5, 2)).Status);
        AnalysisGrantValidationResult valid =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                request,
                new(5, 2));
        Assert.True(valid.IsValid);
        Assert.Same(grant, valid.ValidatedGrant);
    }

    [Fact]
    public void Grant_not_yet_valid_and_unknown_current_source_fail_closed()
    {
        DateTimeOffset issued = new(
            2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        AnalysisGrant grant = Grant(
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1));

        AnalysisGrantValidationResult notYet =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    AnalysisCapability.Ocr,
                    issued.AddTicks(-1)),
                new(5, 2));
        AnalysisGrantValidationResult unknown =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    AnalysisCapability.Ocr,
                    issued.AddMinutes(1)),
                null);

        Assert.Equal(
            AnalysisGrantValidationStatus.Unknown,
            notYet.Status);
        Assert.Equal<long?>(
            5L,
            notYet.CurrentSourceRevision);
        Assert.Equal<long?>(
            2L,
            notYet.CurrentRevocationGeneration);
        Assert.Equal(
            issued.AddTicks(-1),
            notYet.EvaluatedAtUtc);
        Assert.Equal(
            "analysis.grant.not_yet_valid",
            notYet.ReasonCode);
        Assert.Equal(
            AnalysisGrantValidationStatus.Unknown,
            unknown.Status);
        Assert.Null(unknown.CurrentSourceRevision);
        Assert.False(unknown.IsValid);
    }

    [Fact]
    public void Grant_covers_exact_current_scope_capability_and_declared_inputs()
    {
        DateTimeOffset issued = new(
            2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisTargetIdentity target = Target(
            metadataVersion: 2,
            pageOrderVersion: 3,
            lifecycleVersion: 4);
        AnalysisLocator locator =
            AnalysisWholeAssetLocator.Instance;
        AnalysisGrant grant = Grant(
            target: target,
            locator: locator,
            capabilities: [AnalysisCapability.Ocr],
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1));
        AnalysisGrantValidationResult valid =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    AnalysisCapability.Ocr,
                    issued.AddMinutes(1)),
                new(5, 2));
        AnalysisIntentIdentity intent = Intent(
            target,
            processor,
            locator);

        Assert.True(AnalysisGrantValidationRules.Covers(
            valid,
            intent,
            issued.AddMinutes(2)));
        Assert.False(AnalysisGrantValidationRules.Covers(
            valid,
            intent,
            issued.AddTicks(-1)));
        Assert.False(AnalysisGrantValidationRules.Covers(
            valid,
            intent,
            issued.AddHours(1)));
        Assert.False(AnalysisGrantValidationRules.Covers(
            valid,
            Intent(
                target,
                Processor(
                    AnalysisCapability.Transcription,
                    AnalysisInputDependency.ContentSha256),
                locator),
            issued.AddMinutes(2)));
        Assert.False(AnalysisGrantValidationRules.Covers(
            valid,
            Intent(
                Target(sourceSha: ChangedSourceSha),
                processor,
                locator),
            issued.AddMinutes(2)));
        Assert.False(AnalysisGrantValidationRules.Covers(
            null,
            intent,
            issued.AddMinutes(2)));

        AnalysisGrantValidationResult sourceChanged =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    AnalysisCapability.Ocr,
                    issued.AddMinutes(2)),
                new(6, 2));
        AnalysisTargetIdentity lifecycleChangedTarget = Target(
            metadataVersion: 2,
            pageOrderVersion: 3,
            lifecycleVersion: 5);
        AnalysisGrantValidationResult lifecycleChanged =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                new(
                    grant.GrantId,
                    lifecycleChangedTarget,
                    locator,
                    AnalysisCapability.Ocr,
                    issued.AddMinutes(2)),
                new(5, 2));

        Assert.Equal(
            AnalysisGrantValidationStatus.SourceChanged,
            sourceChanged.Status);
        Assert.False(AnalysisGrantValidationRules.Covers(
            sourceChanged,
            intent,
            issued.AddMinutes(3)));
        Assert.Equal(
            AnalysisGrantValidationStatus.ScopeMismatch,
            lifecycleChanged.Status);
        Assert.False(AnalysisGrantValidationRules.Covers(
            lifecycleChanged,
            intent,
            issued.AddMinutes(3)));
        Assert.Equal(
            intent,
            Intent(lifecycleChangedTarget, processor, locator));
    }

    [Fact]
    public void A_fresh_evaluation_is_required_to_observe_later_revocation()
    {
        DateTimeOffset issued = new(
            2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        AnalysisTargetIdentity target = Target();
        AnalysisLocator locator =
            AnalysisWholeAssetLocator.Instance;
        AnalysisGrant grant = Grant(
            target: target,
            locator: locator,
            issuedAtUtc: issued,
            expiresAtUtc: issued.AddHours(1));
        AnalysisGrantValidationRequest request = GrantRequest(
            grant,
            AnalysisCapability.Ocr,
            issued.AddMinutes(1));
        AnalysisIntentIdentity intent = Intent(
            target,
            Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256),
            locator);
        AnalysisGrantValidationResult snapshot =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                request,
                new(5, 2));
        AnalysisGrantValidationResult fresh =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                request,
                new(5, 3));

        Assert.True(snapshot.IsValid);
        Assert.True(AnalysisGrantValidationRules.Covers(
            snapshot,
            intent,
            issued.AddMinutes(2)));
        Assert.Equal(
            AnalysisGrantValidationStatus.Revoked,
            fresh.Status);
        Assert.False(AnalysisGrantValidationRules.Covers(
            fresh,
            intent,
            issued.AddMinutes(2)));
    }

    [Fact]
    public void Job_creation_starts_queued_at_revision_zero_and_attempt_one()
    {
        AnalysisJob job = QueuedJob();

        Assert.Equal(AnalysisJobState.Queued, job.State);
        Assert.Equal(0, job.Revision);
        Assert.Equal(1, job.Attempt);
        Assert.Null(job.Claim);
        Assert.Null(job.ArtifactId);
        Assert.False(job.IsTerminal);
        Assert.Equal(job.CreatedAtUtc, job.UpdatedAtUtc);
    }

    [Fact]
    public void Claim_and_start_require_exact_revision_owner_token_and_unexpired_claim()
    {
        AnalysisJob queued = QueuedJob();
        DateTimeOffset now = queued.UpdatedAtUtc;
        var claim = new AnalysisJobClaim(
            Guid.NewGuid(),
            Guid.NewGuid(),
            now,
            now.AddMinutes(5));
        AnalysisJobTransition claimTransition =
            Transition(
                queued,
                AnalysisJobTransitionKind.Claim,
                now.AddSeconds(1),
                newClaim: claim);

        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                queued,
                claimTransition with
                {
                    ExpectedRevision = 1
                }));
        AnalysisJob claimed = AnalysisJobStateMachine.Apply(
            queued,
            claimTransition);
        Assert.Equal(AnalysisJobState.Claimed, claimed.State);
        Assert.Same(claim, claimed.Claim);

        AnalysisJobTransition validStart = Transition(
            claimed,
            AnalysisJobTransitionKind.Start,
            now.AddSeconds(2),
            ownerId: claim.OwnerId,
            ownershipToken: claim.OwnershipToken);
        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                claimed,
                validStart with
                {
                    ClaimOwnerId = Guid.NewGuid()
                }));
        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                claimed,
                validStart with
                {
                    OwnershipToken = Guid.NewGuid()
                }));
        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                claimed,
                validStart with
                {
                    RecordedAtUtc = claim.ExpiresAtUtc
                }));
        AnalysisJob running = AnalysisJobStateMachine.Apply(
            claimed,
            validStart);
        Assert.Equal(AnalysisJobState.Running, running.State);
        Assert.Same(claim, running.Claim);
    }

    [Fact]
    public void Running_cancellation_requires_request_then_confirmation()
    {
        ActiveJob running = RunningJob();
        AnalysisJob cancelling = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.RequestCancellation,
                running.Job.UpdatedAtUtc.AddSeconds(1),
                reason: "user"));

        Assert.Equal(AnalysisJobState.Cancelling, cancelling.State);
        Assert.Same(running.Claim, cancelling.Claim);
        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                cancelling,
                Transition(
                    cancelling,
                    AnalysisJobTransitionKind.ConfirmCancellation,
                    cancelling.UpdatedAtUtc.AddSeconds(1),
                    ownerId: Guid.NewGuid(),
                    ownershipToken: running.Claim.OwnershipToken)));
        AnalysisJob cancelled = AnalysisJobStateMachine.Apply(
            cancelling,
            Transition(
                cancelling,
                AnalysisJobTransitionKind.ConfirmCancellation,
                cancelling.UpdatedAtUtc.AddSeconds(2)));

        Assert.Equal(AnalysisJobState.Cancelled, cancelled.State);
        Assert.True(cancelled.IsTerminal);
        Assert.Null(cancelled.Claim);
        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                cancelled,
                Transition(
                    cancelled,
                    AnalysisJobTransitionKind.Fail,
                    cancelled.UpdatedAtUtc.AddSeconds(1),
                    reason: "late")));
    }

    [Fact]
    public void Interrupted_job_requires_explicit_resume_and_creates_new_attempt()
    {
        ActiveJob running = RunningJob();
        AnalysisJob interrupted = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.Interrupt,
                running.Job.UpdatedAtUtc.AddSeconds(1),
                reason: "restart"));
        Assert.Equal(AnalysisJobState.Interrupted, interrupted.State);
        Assert.Null(interrupted.Claim);

        AnalysisJob resumed = AnalysisJobStateMachine.Apply(
            interrupted,
            Transition(
                interrupted,
                AnalysisJobTransitionKind.Resume,
                interrupted.UpdatedAtUtc.AddSeconds(1)));

        Assert.Equal(AnalysisJobState.Queued, resumed.State);
        Assert.Equal(2, resumed.Attempt);
        Assert.Null(resumed.Claim);
        Assert.Equal(interrupted.Revision + 1, resumed.Revision);

        AnalysisJob cancelled = AnalysisJobStateMachine.Apply(
            interrupted,
            Transition(
                interrupted,
                AnalysisJobTransitionKind.CancelInterrupted,
                interrupted.UpdatedAtUtc.AddSeconds(2),
                reason: "user cancelled recovery"));
        Assert.Equal(AnalysisJobState.Cancelled, cancelled.State);
    }

    [Fact]
    public void Restart_reconciliation_only_turns_active_states_interrupted()
    {
        foreach (ActiveJob active in new[]
        {
            AtClaimed(),
            RunningJob(),
            AtCancelling()
        })
        {
            AnalysisJob reconciled = AnalysisJobStateMachine.Apply(
                active.Job,
                Transition(
                    active.Job,
                    AnalysisJobTransitionKind.ReconcileAfterRestart,
                    active.Job.UpdatedAtUtc.AddSeconds(1),
                    ownerId: Guid.NewGuid(),
                    ownershipToken: Guid.NewGuid()));
            Assert.Equal(AnalysisJobState.Interrupted, reconciled.State);
            Assert.Null(reconciled.Claim);
            Assert.Equal(active.Job.Attempt, reconciled.Attempt);
        }

        AnalysisJob queued = QueuedJob();
        AssertInvalidTransition(() =>
            AnalysisJobStateMachine.Apply(
                queued,
                Transition(
                    queued,
                    AnalysisJobTransitionKind.ReconcileAfterRestart,
                    queued.UpdatedAtUtc.AddSeconds(1))));
    }

    [Fact]
    public void Artifact_draft_sorts_parents_and_rejects_duplicate_or_empty_parents()
    {
        Guid parentA = Guid.Parse(
            "77777777-7777-7777-7777-777777777777");
        Guid parentB = Guid.Parse(
            "88888888-8888-8888-8888-888888888888");
        var draft = new AnalysisArtifactDraft(
            1,
            "schema",
            AnalysisArtifactKind.MetadataTagCandidates,
            "{\"tag\":\"image\"}",
            [parentB, parentA]);

        Assert.Equal(
            new[] { parentA, parentB },
            draft.ParentArtifactIds);
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactDraft(
                1,
                "schema",
                AnalysisArtifactKind.MetadataTagCandidates,
                "{}",
                [parentA, parentA]));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactDraft(
                1,
                "schema",
                AnalysisArtifactKind.MetadataTagCandidates,
                "{}",
                [Guid.Empty]));
    }

    [Fact]
    public void Artifact_creation_hashes_payload_and_rejects_kind_or_self_mismatch()
    {
        AnalysisJob job = MetadataRunningJob(
            MetadataInput()).Job;
        var draft = new AnalysisArtifactDraft(
            1,
            "schema",
            AnalysisArtifactKind.MetadataTagCandidates,
            "{\"tag\":\"image\"}",
            [],
            supersedesArtifactId: Guid.Parse(
                "CDCDCDCD-CDCD-CDCD-CDCD-CDCDCDCDCDCD"));
        Guid artifactId = Guid.NewGuid();
        AnalysisArtifact artifact = AnalysisArtifact.Create(
            artifactId,
            job.JobId,
            job.Intent,
            draft,
            ObservedAt);

        Assert.Equal(
            AnalysisCanonicalJson.ComputeSha256(
                draft.CanonicalPayloadJson),
            artifact.PayloadSha256);
        Assert.Equal(AnalysisArtifactState.Fresh, artifact.State);
        Assert.Equal(1, artifact.Revision);
        Assert.Equal(
            draft.SupersedesArtifactId,
            artifact.SupersedesArtifactId);

        AssertInvalidArtifact(() =>
            _ = AnalysisArtifact.Create(
                artifactId,
                job.JobId,
                job.Intent,
                new AnalysisArtifactDraft(
                    1,
                    "schema",
                    AnalysisArtifactKind.OcrText,
                    "{}",
                    []),
                ObservedAt));
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifact.Create(
                artifactId,
                job.JobId,
                job.Intent,
                new AnalysisArtifactDraft(
                    1,
                    "schema",
                    AnalysisArtifactKind.MetadataTagCandidates,
                    "{}",
                    [artifactId]),
                ObservedAt));
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifact.Create(
                artifactId,
                job.JobId,
                job.Intent,
                new AnalysisArtifactDraft(
                    1,
                    "schema",
                    AnalysisArtifactKind.MetadataTagCandidates,
                    "{}",
                    [],
                    supersedesArtifactId: artifactId),
                ObservedAt));
    }

    [Fact]
    public void Only_fresh_artifacts_can_become_stale_or_invalidated()
    {
        AnalysisArtifact fresh = Artifact();
        AnalysisArtifact stale = fresh.MarkStale(
            "source changed",
            ObservedAt.AddMinutes(1));
        AnalysisArtifact invalidated = fresh.Invalidate(
            "authorization changed",
            ObservedAt.AddMinutes(2));

        Assert.Equal(AnalysisArtifactState.Stale, stale.State);
        Assert.Equal(fresh.Revision + 1, stale.Revision);
        Assert.Equal(
            AnalysisArtifactState.Invalidated,
            invalidated.State);
        AssertInvalidArtifact(() =>
            _ = stale.MarkStale(
                "again",
                ObservedAt.AddMinutes(2)));
        AssertInvalidArtifact(() =>
            _ = invalidated.Invalidate(
                "again",
                ObservedAt.AddMinutes(3)));
    }

    [Fact]
    public void Manual_revision_is_independent_from_machine_artifact_lifecycle()
    {
        AnalysisArtifact artifact = Artifact();
        AnalysisManualRevision manual = ManualRevision(
            revision: 2,
            excludesMachineResult: true);
        AnalysisArtifact stale = artifact.MarkStale(
            "machine source changed",
            ObservedAt.AddMinutes(1));

        Assert.Equal(
            AnalysisManualRevisionKind.Correction,
            manual.Kind);
        Assert.Equal(2, manual.Revision);
        Assert.True(manual.ExcludesMachineResult);
        Assert.Equal(
            AnalysisCanonicalJson.ComputeSha256(
                manual.CanonicalValueJson),
            manual.ValueSha256);
        Assert.Equal(AnalysisArtifactState.Stale, stale.State);
        Assert.NotEqual(
            artifact.ArtifactId,
            manual.RevisionId);
        Assert.Equal(
            artifact.PayloadSha256,
            manual.ValueSha256);
    }

    [Fact]
    public void Manual_revision_validates_scope_kind_revision_and_supersession()
    {
        AnalysisTargetIdentity target = Target();
        var scope = new AnalysisManualScope(
            SpaceId,
            AssetId,
            AnalysisArtifactKind.MetadataTagCandidates,
            AnalysisWholeAssetLocator.Instance);

        AssertInvalidManual(() =>
            _ = AnalysisManualRevision.Create(
                Guid.NewGuid(),
                scope,
                Target(assetId: Guid.NewGuid()),
                AnalysisManualRevisionKind.Correction,
                1,
                AnalysisMetadataManualValue.Serialize("image"),
                supersedesRevisionId: null,
                excludesMachineResult: false,
                ObservedAt));
        AssertInvalidManual(() =>
            _ = AnalysisManualRevision.Create(
                Guid.NewGuid(),
                scope,
                target,
                (AnalysisManualRevisionKind)99,
                1,
                AnalysisMetadataManualValue.Serialize("image"),
                supersedesRevisionId: null,
                excludesMachineResult: false,
                ObservedAt));
        AssertInvalidManual(() =>
            _ = AnalysisManualRevision.Create(
                Guid.NewGuid(),
                scope,
                target,
                AnalysisManualRevisionKind.Correction,
                0,
                AnalysisMetadataManualValue.Serialize("image"),
                supersedesRevisionId: null,
                excludesMachineResult: false,
                ObservedAt));
        AssertInvalidManual(() =>
            _ = AnalysisManualRevision.Create(
                Guid.NewGuid(),
                scope,
                target,
                AnalysisManualRevisionKind.Correction,
                1,
                "",
                supersedesRevisionId: null,
                excludesMachineResult: false,
                ObservedAt));
    }

    [Fact]
    public void Metadata_facts_are_normalized_and_reject_invalid_dimensions()
    {
        var facts = new AnalysisMetadataFacts(
            " .JPG ",
            100,
            50,
            3_600_000,
            new DateOnly(2024, 5, 6),
            ObservedAt,
            [" Alice ", "Alice", ""],
            ["Album"],
            ["image"]);

        Assert.Equal(".jpg", facts.FileExtension);
        Assert.Equal(["Alice"], facts.Authors);
        Assert.Equal(["Album"], facts.Albums);
        Assert.Equal(["image"], facts.ExistingTags);
        AssertInvalidMetadata(() =>
            _ = new AnalysisMetadataFacts(
                null, 0, 1, null, null, null, [], [], []));
        AssertInvalidMetadata(() =>
            _ = new AnalysisMetadataFacts(
                null, 1, 1, -1, null, null, [], [], []));
        AssertInvalidMetadata(() =>
            _ = new AnalysisMetadataFacts(
                "../jpg", 1, 1, null, null, null, [], [], []));
    }

    [Fact]
    public async Task Metadata_processor_uses_only_explicit_vocabulary_approved_facts()
    {
        AnalysisMetadataRuleInput input = MetadataInput(
            facts: MetadataFacts(
                existingTags: ["image", "square"]));
        AnalysisProcessorContext<AnalysisMetadataRuleInput> context =
            MetadataContext(input);

        AnalysisArtifactDraft draft =
            await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    context,
                    CancellationToken.None);

        Assert.Equal(
            AnalysisArtifactKind.MetadataTagCandidates,
            draft.Kind);
        Assert.Equal(
            AnalysisMetadataRulePayload.SchemaVersion,
            draft.SchemaVersion);
        Assert.Equal(
            AnalysisMetadataRulePayload.SchemaKey,
            draft.SchemaKey);
        Assert.Empty(draft.ParentArtifactIds);
        string[] tags = CandidateTags(
            draft.CanonicalPayloadJson);
        Assert.Contains("landscape", tags);
        Assert.Contains(
            "duration-at-least-1-hour",
            tags);
        Assert.Contains("2024", tags);
        Assert.Contains("Alice", tags);
        Assert.Contains("Album", tags);
        Assert.DoesNotContain("Outside", tags);
        Assert.DoesNotContain("image", tags);
        Assert.DoesNotContain("square", tags);
        Assert.Equal(
            tags.OrderBy(tag => tag, StringComparer.Ordinal),
            tags);
        Assert.Equal(tags.Length, tags.Distinct().Count());
    }

    [Fact]
    public async Task Metadata_processor_proposes_extension_when_not_already_present()
    {
        AnalysisMetadataRuleInput input = MetadataInput(
            facts: MetadataFacts(
                existingTags: []));

        string[] tags = CandidateTags(
            (await ProcessMetadata(input)).CanonicalPayloadJson);

        Assert.Contains("image", tags);
    }

    [Fact]
    public async Task Latest_manual_revision_controls_machine_suppression()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisManualRevision first = ManualRevision(
            revision: 1,
            excludesMachineResult: false,
            kind: AnalysisManualRevisionKind.Confirmation,
            createdAgainst: target);
        AnalysisManualRevision latestExcludes = ManualRevision(
            revision: 2,
            excludesMachineResult: true,
            kind: AnalysisManualRevisionKind.Rejection,
            createdAgainst: target);
        AnalysisManualRevision latestAllows = ManualRevision(
            revision: 2,
            excludesMachineResult: false,
            kind: AnalysisManualRevisionKind.Confirmation,
            createdAgainst: target);

        string[] blocked = CandidateTags((await ProcessMetadata(
            MetadataInput(
                facts: MetadataFacts(
                    existingTags: []),
                manualRevisions:
                [
                    latestExcludes,
                    first
                ]))).CanonicalPayloadJson);
        string[] allowed = CandidateTags((await ProcessMetadata(
            MetadataInput(
                facts: MetadataFacts(
                    existingTags: []),
                manualRevisions:
                [
                    latestAllows,
                    first
                ]))).CanonicalPayloadJson);

        Assert.DoesNotContain("image", blocked);
        Assert.Contains("image", allowed);
    }

    [Fact]
    public async Task Manual_revision_from_another_scope_does_not_suppress_candidates()
    {
        AnalysisTargetIdentity otherTarget =
            Target(assetId: Guid.NewGuid());
        AnalysisMetadataRuleInput input = MetadataInput(
            facts: MetadataFacts(
                existingTags: []),
            manualRevisions:
            [
                ManualRevision(
                    revision: 10,
                    excludesMachineResult: true,
                    createdAgainst: otherTarget,
                    locator: AnalysisWholeAssetLocator.Instance)
            ]);

        string[] tags = CandidateTags(
            (await ProcessMetadata(input))
                .CanonicalPayloadJson);

        Assert.Contains("image", tags);
    }

    [Fact]
    public async Task Equal_latest_manual_revisions_fail_closed()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisMetadataRuleInput input = MetadataInput(
            facts: MetadataFacts(existingTags: []),
            manualRevisions:
            [
                ManualRevision(
                    revision: 2,
                    excludesMachineResult: false,
                    createdAgainst: target),
                ManualRevision(
                    revision: 2,
                    excludesMachineResult: true,
                    createdAgainst: target)
            ]);

        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidMetadataInput,
            async () =>
            {
                _ = await ProcessMetadata(input);
            });
    }

    [Fact]
    public void Metadata_input_rejects_an_unknown_source_target()
    {
        AssertInvalidMetadata(() =>
            _ = new AnalysisMetadataRuleInput(
                null!,
                MetadataFacts(),
                ["image"],
                []));
    }

    [Theory]
    [InlineData("space")]
    [InlineData("asset")]
    [InlineData("sha")]
    [InlineData("metadata")]
    public async Task Metadata_facts_cannot_be_relabelled_to_another_observation(
        string dimension)
    {
        AnalysisTargetIdentity jobTarget = Target();
        AnalysisTargetIdentity factsTarget = dimension switch
        {
            "space" => Target(spaceId: Guid.NewGuid()),
            "asset" => Target(assetId: Guid.NewGuid()),
            "sha" => Target(sourceSha: ChangedSourceSha),
            "metadata" => Target(metadataVersion: 9),
            _ => throw new InvalidOperationException()
        };
        AnalysisMetadataRuleInput input = MetadataInput(
            source: factsTarget);
        string inputFingerprint =
            AnalysisMetadataRuleParameters.ComputeFingerprint(
                input,
                AnalysisWholeAssetLocator.Instance);
        ActiveJob job = RunningJob(
            AnalysisMetadataRuleProcessor.ProcessorIdentity,
            inputFingerprint,
            jobTarget);

        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidJob,
            async () =>
            {
                _ = await AnalysisMetadataRuleProcessor.Instance
                    .ProcessAsync(
                        MetadataContext(
                            job.Target,
                            job.Job,
                            Authorization(
                                job.Target,
                                job.Job.Intent,
                                AnalysisCapability.MetadataRuleCandidates),
                            input),
                        CancellationToken.None);
            });
    }

    [Fact]
    public void Metadata_parameter_fingerprint_tracks_only_applicable_inputs()
    {
        AnalysisMetadataRuleInput baseline = MetadataInput(
            allowedVocabulary:
            [
                "image",
                "landscape",
                "2024",
                "Alice",
                "Album"
            ]);
        AnalysisMetadataRuleInput reordered = MetadataInput(
            allowedVocabulary:
            [
                "Album",
                "Alice",
                "2024",
                "landscape",
                "image"
            ]);
        AnalysisMetadataRuleInput vocabularyChanged = MetadataInput(
            allowedVocabulary:
            [
                "image",
                "landscape",
                "2024",
                "Alice",
                "Album",
                "video"
            ]);
        AnalysisMetadataRuleInput manualApplicable = MetadataInput(
            allowedVocabulary:
            [
                "image",
                "landscape",
                "2024",
                "Alice",
                "Album"
            ],
            manualRevisions:
            [
                ManualRevision(
                    revision: 1,
                    excludesMachineResult: false)
            ]);
        AnalysisMetadataRuleInput manualOtherScope = MetadataInput(
            allowedVocabulary:
            [
                "image",
                "landscape",
                "2024",
                "Alice",
                "Album"
            ],
            manualRevisions:
            [
                ManualRevision(
                    revision: 1,
                    excludesMachineResult: false,
                    createdAgainst:
                        Target(assetId: Guid.NewGuid()))
            ]);
        AnalysisManualRevision manualA = ManualRevision(
            revision: 1,
            excludesMachineResult: false);
        AnalysisManualRevision manualB = ManualRevision(
            revision: 2,
            excludesMachineResult: true);
        AnalysisMetadataRuleInput manualOrderA = MetadataInput(
            manualRevisions: [manualA, manualB]);
        AnalysisMetadataRuleInput manualOrderB = MetadataInput(
            manualRevisions: [manualB, manualA]);

        string baselineFingerprint = Fingerprint(
            baseline,
            AnalysisWholeAssetLocator.Instance);
        Assert.Equal(
            baselineFingerprint,
            Fingerprint(
                reordered,
                AnalysisWholeAssetLocator.Instance));
        Assert.NotEqual(
            baselineFingerprint,
            Fingerprint(
                vocabularyChanged,
                AnalysisWholeAssetLocator.Instance));
        Assert.NotEqual(
            baselineFingerprint,
            Fingerprint(
                manualApplicable,
                AnalysisWholeAssetLocator.Instance));
        Assert.Equal(
            baselineFingerprint,
            Fingerprint(
                manualOtherScope,
                AnalysisWholeAssetLocator.Instance));
        var page = new AnalysisPageRegionLocator(
            PageId, 1, 2, 3, 4);
        string baselinePageFingerprint = Fingerprint(
            baseline,
            page);
        Assert.NotEqual(
            baselineFingerprint,
            baselinePageFingerprint);
        Assert.Equal(
            baselinePageFingerprint,
            Fingerprint(
                baseline,
                new AnalysisPageRegionLocator(
                    PageId, 1, 2, 3, 4)));
        Assert.Equal(
            baselinePageFingerprint,
            Fingerprint(
                manualApplicable,
                page));
        Assert.Equal(
            Fingerprint(
                manualOrderA,
                AnalysisWholeAssetLocator.Instance),
            Fingerprint(
                manualOrderB,
                AnalysisWholeAssetLocator.Instance));
    }

    [Fact]
    public void Metadata_parameter_fingerprint_binds_each_typed_locator_shape()
    {
        AnalysisMetadataRuleInput input = MetadataInput();
        string whole = Fingerprint(
            input,
            AnalysisWholeAssetLocator.Instance);
        var pageA = new AnalysisPageRegionLocator(
            PageId, 1, 2, 3, 4);
        var pageB = new AnalysisPageRegionLocator(
            PageId, 1, 2, 3, 5);
        Assert.NotEqual(
            whole,
            Fingerprint(input, pageA));
        Assert.NotEqual(
            Fingerprint(input, pageA),
            Fingerprint(input, pageB));

        var audioA = new AnalysisAudioRangeLocator(
            TrackId, 10, 20);
        var audioB = new AnalysisAudioRangeLocator(
            TrackId, 10, 21);
        Assert.NotEqual(
            Fingerprint(input, audioA),
            Fingerprint(input, audioB));

        var faceA = new AnalysisFaceRegionLocator(
            PageId, 0, 1, 2, 3, 4);
        var faceB = new AnalysisFaceRegionLocator(
            PageId, 1, 1, 2, 3, 4);
        Assert.NotEqual(
            Fingerprint(input, faceA),
            Fingerprint(input, faceB));
    }

    [Fact]
    public async Task Metadata_parameter_change_cannot_reuse_old_intent_fingerprint()
    {
        AnalysisMetadataRuleInput oldInput = MetadataInput(
            allowedVocabulary: ["image", "landscape"]);
        string oldFingerprint = Fingerprint(
            oldInput,
            AnalysisWholeAssetLocator.Instance);
        ActiveJob job = RunningJob(
            AnalysisMetadataRuleProcessor.ProcessorIdentity,
            oldFingerprint,
            oldInput.Source);
        AnalysisMetadataRuleInput changedInput = MetadataInput(
            source: oldInput.Source,
            allowedVocabulary:
            [
                "image",
                "landscape",
                "portrait"
            ]);

        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidMetadataInput,
            async () =>
            {
                _ = await AnalysisMetadataRuleProcessor.Instance
                    .ProcessAsync(
                        MetadataContext(
                            job.Target,
                            job.Job,
                            Authorization(
                                job.Target,
                                job.Job.Intent,
                                AnalysisCapability.MetadataRuleCandidates),
                            changedInput),
                        CancellationToken.None);
            });
    }

    [Fact]
    public async Task Metadata_duration_exactly_sixty_seconds_has_no_duration_bucket()
    {
        AnalysisMetadataRuleInput input = MetadataInput(
            facts: MetadataFacts(
                existingTags: [],
                durationMilliseconds: 60_000),
            allowedVocabulary:
            [
                "image",
                "landscape",
                "duration-under-1-minute",
                "duration-at-least-1-hour"
            ]);

        string[] tags = CandidateTags(
            (await ProcessMetadata(input)).CanonicalPayloadJson);

        Assert.DoesNotContain(
            "duration-under-1-minute",
            tags);
        Assert.DoesNotContain(
            "duration-at-least-1-hour",
            tags);
    }

    [Fact]
    public async Task Metadata_processor_rejects_wrong_state_parameter_grant_or_input()
    {
        AnalysisMetadataRuleInput input = MetadataInput();
        AnalysisJob queued = QueuedJob(
            AnalysisMetadataRuleProcessor.ProcessorIdentity);
        AnalysisGrantValidationResult authorization =
            Authorization(
                Target(),
                queued.Intent,
                AnalysisCapability.MetadataRuleCandidates);

        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidJob,
            async () => _ = await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    MetadataContext(
                        Target(),
                        queued,
                        authorization,
                        input),
                    CancellationToken.None));

        ActiveJob wrongProcessor = RunningJob(
            Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256));
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidJob,
            async () => _ = await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    MetadataContext(
                        wrongProcessor.Target,
                        wrongProcessor.Job,
                        Authorization(
                            wrongProcessor.Target,
                            wrongProcessor.Job.Intent,
                            AnalysisCapability.Ocr),
                        input),
                    CancellationToken.None));

        ActiveJob wrongParameter = RunningJob(
            processor:
                AnalysisMetadataRuleProcessor.ProcessorIdentity,
            parameterFingerprint: new string('D', 64));
        AnalysisGrantValidationResult wrongParameterAuthorization =
            Authorization(
                wrongParameter.Target,
                wrongParameter.Job.Intent,
                AnalysisCapability.MetadataRuleCandidates);
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidMetadataInput,
            async () => _ = await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    MetadataContext(
                        wrongParameter.Target,
                        wrongParameter.Job,
                        wrongParameterAuthorization,
                        input),
                    CancellationToken.None));

        ActiveJob running = RunningJob(
            processor:
                AnalysisMetadataRuleProcessor.ProcessorIdentity);
        AnalysisTargetIdentity wrongTarget =
            Target(assetId: Guid.NewGuid());
        AnalysisIntentIdentity wrongIntent = Intent(
            wrongTarget,
            AnalysisMetadataRuleProcessor.ProcessorIdentity);
        AnalysisGrantValidationResult wrongGrant =
            Authorization(
                wrongTarget,
                wrongIntent,
                AnalysisCapability.MetadataRuleCandidates);
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidGrant,
            async () => _ = await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    MetadataContext(
                        running.Target,
                        running.Job,
                        wrongGrant,
                        input),
                    CancellationToken.None));
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidMetadataInput,
            async () => _ = await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    MetadataContext(
                        running.Target,
                        running.Job,
                        Authorization(
                            running.Target,
                            running.Job.Intent,
                            AnalysisCapability.MetadataRuleCandidates),
                        null!),
                    CancellationToken.None));
    }

    private static AnalysisTargetIdentity Target(
        Guid? spaceId = null,
        Guid? assetId = null,
        string sourceSha = SourceSha,
        long metadataVersion = 2,
        long? pageOrderVersion = 3,
        long lifecycleVersion = 1) =>
        AnalysisTargetIdentity.Create(
            spaceId ?? SpaceId,
            assetId ?? AssetId,
            sourceSha,
            metadataVersion,
            pageOrderVersion,
            lifecycleVersion);

    private static AnalysisProcessorIdentity Processor(
        AnalysisCapability capability,
        AnalysisInputDependency dependencies) =>
        AnalysisProcessorIdentity.Create(
            "processor-" + capability,
            "1",
            capability,
            dependencies);

    private static AnalysisIntentIdentity Intent(
        AnalysisTargetIdentity target,
        AnalysisProcessorIdentity processor,
        AnalysisLocator? locator = null,
        string parameterFingerprint = ParametersSha) =>
        AnalysisIntentIdentity.Create(
            target,
            processor,
            locator ?? AnalysisWholeAssetLocator.Instance,
            parameterFingerprint);

    private static AnalysisGrant Grant(
        Guid? grantId = null,
        AnalysisTargetIdentity? target = null,
        AnalysisLocator? locator = null,
        IReadOnlyList<AnalysisCapability>? capabilities = null,
        DateTimeOffset? issuedAtUtc = null,
        DateTimeOffset? expiresAtUtc = null,
        long sourceRevision = 5,
        long revocationGeneration = 2)
    {
        DateTimeOffset issued = issuedAtUtc ?? ObservedAt;
        return AnalysisGrant.Create(
            grantId ?? Guid.Parse(
                "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE"),
            target ?? Target(),
            locator ?? AnalysisWholeAssetLocator.Instance,
            capabilities ?? [AnalysisCapability.Ocr],
            new AnalysisGrantSource(
                AnalysisGrantSourceKind.ExplicitAssetSelection,
                "selected-asset",
                sourceRevision),
            authorizationRevision: 3,
            issued,
            expiresAtUtc ?? issued.AddHours(1),
            revocationGeneration);
    }

    private static AnalysisGrantValidationRequest GrantRequest(
        AnalysisGrant grant,
        AnalysisCapability capability,
        DateTimeOffset? evaluatedAtUtc = null) =>
        new(
            grant.GrantId,
            grant.Target,
            grant.Locator,
            capability,
            evaluatedAtUtc ?? ObservedAt.AddMinutes(1));

    private static AnalysisGrantValidationResult Authorization(
        AnalysisTargetIdentity target,
        AnalysisIntentIdentity intent,
        AnalysisCapability capability)
    {
        DateTimeOffset evaluatedAtUtc =
            DateTimeOffset.UtcNow;
        AnalysisGrant grant = Grant(
            target: target,
            locator: intent.Locator,
            capabilities: [capability],
            issuedAtUtc: evaluatedAtUtc.AddMinutes(-1),
            expiresAtUtc: evaluatedAtUtc.AddMinutes(10));
        AnalysisGrantValidationResult result =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                GrantRequest(
                    grant,
                    capability,
                    evaluatedAtUtc),
                new(
                    grant.Source.SourceRevision,
                    grant.RevocationGeneration));
        Assert.True(result.IsValid);
        return result;
    }

    private static AnalysisJob QueuedJob(
        AnalysisProcessorIdentity? processor = null,
        AnalysisLocator? locator = null,
        string parameterFingerprint = ParametersSha,
        AnalysisTargetIdentity? target = null)
    {
        AnalysisTargetIdentity actualTarget =
            target ?? Target();
        AnalysisIntentIdentity intent = Intent(
            actualTarget,
            processor ?? Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256),
            locator,
            parameterFingerprint);
        return AnalysisJob.CreateQueued(
            JobId,
            intent,
            ObservedAt);
    }

    private static ActiveJob AtClaimed(
        AnalysisProcessorIdentity? processor = null,
        string parameterFingerprint = ParametersSha,
        AnalysisTargetIdentity? target = null)
    {
        AnalysisTargetIdentity actualTarget =
            target ?? Target();
        AnalysisJob queued = QueuedJob(
            processor,
            parameterFingerprint: parameterFingerprint,
            target: actualTarget);
        var claim = new AnalysisJobClaim(
            OwnerId,
            OwnershipToken,
            ObservedAt,
            ObservedAt.AddMinutes(10));
        AnalysisJob claimed = AnalysisJobStateMachine.Apply(
            queued,
            Transition(
                queued,
                AnalysisJobTransitionKind.Claim,
                ObservedAt.AddSeconds(1),
                newClaim: claim));
        return new(
            claimed,
            claim,
            actualTarget);
    }

    private static ActiveJob RunningJob(
        AnalysisProcessorIdentity? processor = null,
        string parameterFingerprint = ParametersSha,
        AnalysisTargetIdentity? target = null)
    {
        ActiveJob claimed = AtClaimed(
            processor,
            parameterFingerprint,
            target);
        AnalysisJob running = AnalysisJobStateMachine.Apply(
            claimed.Job,
            Transition(
                claimed.Job,
                AnalysisJobTransitionKind.Start,
                ObservedAt.AddSeconds(2),
                ownerId: claimed.Claim.OwnerId,
                ownershipToken: claimed.Claim.OwnershipToken));
        return claimed with { Job = running };
    }

    private static ActiveJob AtCancelling()
    {
        ActiveJob running = RunningJob();
        AnalysisJob cancelling = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.RequestCancellation,
                ObservedAt.AddSeconds(3),
                reason: "cancel"));
        return running with { Job = cancelling };
    }

    private static AnalysisJobTransition Transition(
        AnalysisJob job,
        AnalysisJobTransitionKind kind,
        DateTimeOffset recordedAtUtc,
        AnalysisJobClaim? newClaim = null,
        Guid? ownerId = null,
        Guid? ownershipToken = null,
        Guid? artifactId = null,
        string? reason = null,
        long? expectedRevision = null) =>
        new(
            Guid.NewGuid(),
            job.JobId,
            expectedRevision ?? job.Revision,
            kind,
            recordedAtUtc,
            newClaim,
            ownerId ?? job.Claim?.OwnerId,
            ownershipToken ?? job.Claim?.OwnershipToken,
            artifactId,
            reason);

    private static AnalysisArtifactDraft MetadataDraft(
        string payload = "{\"tag\":\"image\"}") =>
        new(
            1,
            "schema",
            AnalysisArtifactKind.MetadataTagCandidates,
            payload,
            []);

    private static AnalysisArtifact Artifact()
    {
        ActiveJob running = MetadataRunningJob(
            MetadataInput());
        return AnalysisArtifact.Create(
            Guid.Parse(
                "ABABABAB-ABAB-ABAB-ABAB-ABABABABABAB"),
            running.Job.JobId,
            running.Job.Intent,
            MetadataDraft(),
            ObservedAt.AddSeconds(3));
    }

    private static AnalysisManualRevision ManualRevision(
        long revision,
        bool excludesMachineResult,
        string tag = "image",
        AnalysisManualRevisionKind kind =
            AnalysisManualRevisionKind.Correction,
        AnalysisTargetIdentity? createdAgainst = null,
        AnalysisLocator? locator = null)
    {
        AnalysisTargetIdentity target =
            createdAgainst ?? Target();
        var scope = new AnalysisManualScope(
            target.SpaceId,
            target.AssetId,
            AnalysisArtifactKind.MetadataTagCandidates,
            locator ?? AnalysisWholeAssetLocator.Instance);
        return AnalysisManualRevision.Create(
            Guid.NewGuid(),
            scope,
            target,
            kind,
            revision,
            AnalysisMetadataManualValue.Serialize(tag),
            supersedesRevisionId: null,
            excludesMachineResult,
            ObservedAt.AddSeconds(revision));
    }

    private static AnalysisManualRevision ManualRevisionWithValue(
        string value,
        Guid revisionId,
        Guid? supersedesRevisionId)
    {
        AnalysisTargetIdentity target = Target();
        var scope = new AnalysisManualScope(
            target.SpaceId,
            target.AssetId,
            AnalysisArtifactKind.MetadataTagCandidates,
            AnalysisWholeAssetLocator.Instance);
        return AnalysisManualRevision.Create(
            revisionId,
            scope,
            target,
            AnalysisManualRevisionKind.Correction,
            revision: 1,
            canonicalValueJson: value,
            supersedesRevisionId: supersedesRevisionId,
            excludesMachineResult: false,
            createdAtUtc: ObservedAt);
    }

    private static AnalysisMetadataFacts MetadataFacts(
        IReadOnlyList<string>? authors = null,
        IReadOnlyList<string>? albums = null,
        IReadOnlyList<string>? existingTags = null,
        long? durationMilliseconds = 3_600_000) =>
        new(
            ".jpg",
            100,
            50,
            durationMilliseconds,
            new DateOnly(2024, 5, 6),
            ObservedAt,
            authors ?? ["Alice", "Outside"],
            albums ?? ["Album", "Outside"],
            existingTags ?? ["image", "square"]);

    private static AnalysisMetadataRuleInput MetadataInput(
        AnalysisMetadataFacts? facts = null,
        IReadOnlyList<AnalysisManualRevision>? manualRevisions = null,
        AnalysisTargetIdentity? source = null,
        IReadOnlyList<string>? allowedVocabulary = null) =>
        new(
            source ?? Target(),
            facts ?? MetadataFacts(),
            allowedVocabulary ??
            [
                "image",
                "landscape",
                "portrait",
                "square",
                "duration-at-least-1-hour",
                "2024",
                "Alice",
                "Album"
            ],
            manualRevisions ?? []);

    private static AnalysisProcessorContext<AnalysisMetadataRuleInput>
        MetadataContext(AnalysisMetadataRuleInput input)
    {
        ActiveJob running = MetadataRunningJob(input);
        AnalysisGrantValidationResult authorization =
            Authorization(
                running.Target,
                running.Job.Intent,
                AnalysisCapability.MetadataRuleCandidates);
        return MetadataContext(
            running.Target,
            running.Job,
            authorization,
            input);
    }

    private static AnalysisProcessorContext<AnalysisMetadataRuleInput>
        MetadataContext(
            AnalysisTargetIdentity target,
            AnalysisJob job,
            AnalysisGrantValidationResult authorization,
            AnalysisMetadataRuleInput? input)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(authorization);
        AnalysisGrant validatedGrant =
            authorization.ValidatedGrant
            ?? throw new InvalidOperationException(
                "fixture authorization missing");
        var generation = new AnalysisGrantSourceGeneration(
            job.Intent.SpaceId,
            validatedGrant.Source.SourceRevision,
            restoreGeneration: 1,
            revocationGeneration:
                validatedGrant.RevocationGeneration);
        AnalysisJobRequest request = AnalysisJobRequest.Create(
            Guid.NewGuid(),
            job.Intent,
            AnalysisRequestMode.NewRequestOnly,
            retryOfJobId: null,
            ObservedAt);
        var binding = new AnalysisAuthorizationBinding(
            validatedGrant.GrantId,
            target,
            generation);
        var snapshot = new AnalysisJobSnapshot(
            request,
            job,
            binding,
            AnalysisAuthorizedEffectFingerprint.Compute(
                request,
                binding));
        return new(
            snapshot,
            authorization,
            generation,
            input!);
    }

    private static ActiveJob MetadataRunningJob(
        AnalysisMetadataRuleInput input) =>
        RunningJob(
            AnalysisMetadataRuleProcessor.ProcessorIdentity,
            AnalysisMetadataRuleParameters.ComputeFingerprint(
                input,
                AnalysisWholeAssetLocator.Instance),
            input.Source);

    private static ValueTask<AnalysisArtifactDraft> ProcessMetadata(
        AnalysisMetadataRuleInput input) =>
        AnalysisMetadataRuleProcessor.Instance.ProcessAsync(
            MetadataContext(input),
            CancellationToken.None);

    private static string Fingerprint(
        AnalysisMetadataRuleInput input,
        AnalysisLocator locator) =>
        AnalysisMetadataRuleParameters.ComputeFingerprint(
            input,
            locator);

    private static string[] CandidateTags(string payload)
    {
        using JsonDocument document =
            JsonDocument.Parse(payload);
        return document.RootElement
            .GetProperty("candidates")
            .EnumerateArray()
            .Select(item => item.GetProperty("tag").GetString()!)
            .ToArray();
    }

    private sealed record ActiveJob(
        AnalysisJob Job,
        AnalysisJobClaim Claim,
        AnalysisTargetIdentity Target);

    private static void AssertInvalidLocator(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidLocator,
            error.Code);
    }

    private static void AssertInvalidIdentity(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidIdentity,
            error.Code);
    }

    private static void AssertInvalidGrant(Action action) =>
        AssertInvalidCode(
            AnalysisContractCode.InvalidGrant,
            action);

    private static void AssertInvalidTransition(Action action) =>
        AssertInvalidCode(
            AnalysisContractCode.InvalidTransition,
            action);

    private static void AssertInvalidArtifact(Action action) =>
        AssertInvalidCode(
            AnalysisContractCode.InvalidArtifact,
            action);

    private static void AssertInvalidManual(Action action) =>
        AssertInvalidCode(
            AnalysisContractCode.InvalidManualRevision,
            action);

    private static void AssertInvalidMetadata(Action action) =>
        AssertInvalidCode(
            AnalysisContractCode.InvalidMetadataInput,
            action);

    private static void AssertInvalidCode(
        string expectedCode,
        Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(expectedCode, error.Code);
    }

    private static async Task AssertInvalidCodeAsync(
        string expectedCode,
        Func<Task> action)
    {
        AnalysisContractException error =
            await Assert.ThrowsAsync<AnalysisContractException>(
                action);
        Assert.Equal(expectedCode, error.Code);
    }
}
