using System.Text.Json;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisMetadataRulePayload
{
    public const int SchemaVersion = 1;
    public const string SchemaKey =
        "tracefold.analysis.metadata-rule-candidates";

    public static string Serialize(
        IEnumerable<AnalysisMetadataTagCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        AnalysisMetadataTagCandidate[] ordered = candidates
            .Select(candidate => candidate
                ?? throw new ArgumentException(
                    "Candidates cannot contain null entries.",
                    nameof(candidates)))
            .Distinct()
            .OrderBy(candidate => candidate.Tag, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.RuleKey, StringComparer.Ordinal)
            .ThenBy(
                candidate => candidate.Explanation,
                StringComparer.Ordinal)
            .ToArray();
        return AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "candidates",
                    AnalysisCanonicalValue.FromArray(
                        ordered.Select(
                            candidate => AnalysisCanonicalValue.FromObject(
                            [
                                new(
                                    "explanation",
                                    AnalysisCanonicalValue.FromString(
                                        candidate.Explanation)),
                                new(
                                    "ruleKey",
                                    AnalysisCanonicalValue.FromString(
                                        candidate.RuleKey)),
                                new(
                                    "tag",
                                    AnalysisCanonicalValue.FromString(
                                        candidate.Tag))
                            ]))))
            ]));
    }
}

public static class AnalysisMetadataManualValue
{
    public static string Serialize(string tag)
    {
        string normalized = NormalizeTag(tag);
        return AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "tag",
                    AnalysisCanonicalValue.FromString(normalized))
            ]));
    }

    public static bool TryRead(string canonicalJson, out string tag)
    {
        tag = string.Empty;
        if (string.IsNullOrEmpty(canonicalJson))
            return false;
        try
        {
            using JsonDocument document = JsonDocument.Parse(canonicalJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Count() != 1
                || !root.TryGetProperty("tag", out JsonElement tagElement)
                || tagElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            string? parsed = tagElement.GetString();
            if (parsed is null)
                return false;
            string normalized = NormalizeTag(parsed);
            if (!string.Equals(
                    canonicalJson,
                    Serialize(normalized),
                    StringComparison.Ordinal))
            {
                return false;
            }
            tag = normalized;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (AnalysisContractException)
        {
            return false;
        }
    }

    private static string NormalizeTag(string tag)
    {
        string normalized = tag?.Trim() ?? string.Empty;
        if (normalized.Length == 0
            || normalized.Length > 128
            || normalized.Any(char.IsControl))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidMetadataInput);
        }
        return normalized;
    }
}

public static class AnalysisMetadataRuleParameters
{
    /// <summary>
    /// Binds every non-asset input that can change this processor's candidate
    /// payload: the normalized allowed vocabulary, applicable manual revision
    /// identities/values and a typed locator snapshot. Unrelated scopes are
    /// excluded.
    /// </summary>
    public static string ComputeFingerprint(
        AnalysisMetadataRuleInput input,
        AnalysisLocator locator)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(locator);
        AnalysisManualRevision[] manualRevisions = input.ManualRevisions
            .Where(revision =>
                revision.Scope.SpaceId == input.Source.SpaceId
                && revision.Scope.AssetId == input.Source.AssetId
                && revision.Scope.Kind
                    == AnalysisArtifactKind.MetadataTagCandidates
                && revision.Scope.Locator == locator)
            .OrderBy(revision => revision.RevisionId)
            .ThenBy(revision => revision.Revision)
            .ToArray();
        return AnalysisCanonicalJson.ComputeParameterFingerprint(
        [
            new(
                "allowedVocabulary",
                AnalysisCanonicalValue.FromArray(
                    input.AllowedVocabulary.Select(
                        AnalysisCanonicalValue.FromString))),
            new(
                "manualRevisions",
                AnalysisCanonicalValue.FromArray(
                    manualRevisions.Select(
                        revision => AnalysisCanonicalValue.FromObject(
                        [
                            new(
                                "excludesMachineResult",
                                AnalysisCanonicalValue.FromBoolean(
                                    revision.ExcludesMachineResult)),
                            new(
                                "kind",
                                AnalysisCanonicalValue.FromInteger(
                                    (int)revision.Kind)),
                            new(
                                "revision",
                                AnalysisCanonicalValue.FromInteger(
                                    revision.Revision)),
                            new(
                                "revisionId",
                                AnalysisCanonicalValue.FromString(
                                    revision.RevisionId.ToString("N"))),
                            new(
                                "supersedesRevisionId",
                                revision.SupersedesRevisionId is Guid supersedes
                                    ? AnalysisCanonicalValue.FromString(
                                        supersedes.ToString("N"))
                                    : AnalysisCanonicalValue.Null),
                            new(
                                "valueSha256",
                                AnalysisCanonicalValue.FromString(
                                    revision.ValueSha256))
                        ])))
            ),
            new(
                "locator",
                AnalysisIntentCanonicalIdentity.LocatorValue(locator))
        ]);
    }
}

/// <summary>
/// Deterministic metadata-only candidate generation. This processor consumes
/// values already supplied by a caller; it never reads a file, streams content,
/// invokes a model or writes MediaAssetTag/manual revisions.
/// </summary>
public sealed class AnalysisMetadataRuleProcessor
    : IAnalysisProcessor<AnalysisMetadataRuleInput>
{
    public static AnalysisMetadataRuleProcessor Instance { get; } = new();

    public static AnalysisProcessorIdentity ProcessorIdentity { get; } =
        AnalysisProcessorIdentity.Create(
            processorKey: "analysis.metadata-rules",
            processorVersion: "1",
            AnalysisCapability.MetadataRuleCandidates,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.MetadataVersion);

    public AnalysisProcessorIdentity Identity => ProcessorIdentity;

    public AnalysisArtifactKind OutputKind =>
        AnalysisArtifactKind.MetadataTagCandidates;

    public ValueTask<AnalysisArtifactDraft> ProcessAsync(
        AnalysisProcessorContext<AnalysisMetadataRuleInput> context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Snapshot is null
            || context.Snapshot.Authorization is null
            || context.Snapshot.Job is null
            || context.CurrentSourceGeneration is null)
            throw Invalid(AnalysisContractCode.InvalidJob);
        AnalysisJob job = context.Job;
        if (context.Input is null)
            throw Invalid(AnalysisContractCode.InvalidMetadataInput);
        AnalysisMetadataRuleInput input = context.Input;
        if (job.State != AnalysisJobState.Running
            || job.Intent.Processor != Identity
            || !job.Intent.MatchesCurrentInput(input.Source))
        {
            throw Invalid(AnalysisContractCode.InvalidJob);
        }
        if (input.Source != context.Snapshot.Authorization.Target)
            throw Invalid(AnalysisContractCode.InvalidGrant);
        if (!AnalysisGrantValidationRules.Covers(
                context.Authorization,
                job.Intent,
                DateTimeOffset.UtcNow))
        {
            throw Invalid(AnalysisContractCode.InvalidGrant);
        }
        AnalysisGrant validatedGrant =
            context.Authorization.ValidatedGrant
            ?? throw Invalid(AnalysisContractCode.InvalidGrant);
        if (validatedGrant.GrantId != context.Snapshot.Authorization.GrantId
            || context.CurrentSourceGeneration
                != context.Snapshot.Authorization.Generation
            || validatedGrant.Target != input.Source
            || context.Authorization.CurrentSourceRevision
                != context.CurrentSourceGeneration.SourceRevision
            || context.Authorization.CurrentRevocationGeneration
                != context.CurrentSourceGeneration.RevocationGeneration)
        {
            throw Invalid(AnalysisContractCode.InvalidGrant);
        }
        if (!string.Equals(
                job.Intent.ParameterFingerprint,
                AnalysisMetadataRuleParameters.ComputeFingerprint(
                    input,
                    job.Intent.Locator),
                StringComparison.Ordinal))
        {
            throw Invalid(AnalysisContractCode.InvalidMetadataInput);
        }

        HashSet<string> blocked = ReadBlockedManualTags(
            input.ManualRevisions,
            job.Intent);
        var candidates = new Dictionary<string, AnalysisMetadataTagCandidate>(
            StringComparer.Ordinal);
        void Add(string? tag, string ruleKey, string explanation)
        {
            if (tag is null
                || !input.AllowedVocabulary.Contains(
                    tag,
                    StringComparer.Ordinal)
                || input.Facts.ExistingTags.Contains(
                    tag,
                    StringComparer.Ordinal)
                || blocked.Contains(tag)
                || candidates.ContainsKey(tag))
            {
                return;
            }
            candidates.Add(
                tag,
                new AnalysisMetadataTagCandidate(
                    tag,
                    ruleKey,
                    explanation));
        }

        Add(
            ExtensionCategory(input.Facts.FileExtension),
            "metadata.extension.category",
            "The explicit file extension matches this media category.");
        if (input.Facts.WidthPixels is int width
            && input.Facts.HeightPixels is int height)
        {
            Add(
                width == height
                    ? "square"
                    : width > height
                        ? "landscape"
                        : "portrait",
                "metadata.dimensions.orientation",
                "The explicit pixel dimensions determine this orientation.");
        }
        if (input.Facts.DurationMilliseconds is long duration)
        {
            Add(
                duration < 60_000
                    ? "duration-under-1-minute"
                    : duration >= 3_600_000
                        ? "duration-at-least-1-hour"
                        : null,
                "metadata.duration.bucket",
                "The explicit duration falls within this fixed bucket.");
        }
        if (input.Facts.DeclaredSourceDate is DateOnly sourceDate)
        {
            Add(
                sourceDate.Year.ToString(
                    "D4",
                    System.Globalization.CultureInfo.InvariantCulture),
                "metadata.source-date.year",
                "The explicit source date supplies this year.");
        }
        foreach (string author in input.Facts.Authors)
        {
            Add(
                author,
                "metadata.author.vocabulary",
                "The explicit author matches the allowed vocabulary.");
        }
        foreach (string album in input.Facts.Albums)
        {
            Add(
                album,
                "metadata.album.vocabulary",
                "The explicit album matches the allowed vocabulary.");
        }

        string payload = AnalysisMetadataRulePayload.Serialize(
            candidates.Values);
        return ValueTask.FromResult(
            new AnalysisArtifactDraft(
                AnalysisMetadataRulePayload.SchemaVersion,
                AnalysisMetadataRulePayload.SchemaKey,
                AnalysisArtifactKind.MetadataTagCandidates,
                payload,
                parentArtifactIds: Array.Empty<Guid>()));
    }

    private static HashSet<string> ReadBlockedManualTags(
        IEnumerable<AnalysisManualRevision> revisions,
        AnalysisIntentIdentity intent)
    {
        var latestByTag = new Dictionary<string, AnalysisManualRevision>(
            StringComparer.Ordinal);
        foreach (AnalysisManualRevision revision in revisions)
        {
            AnalysisManualScope scope = revision.Scope;
            if (scope.SpaceId != intent.SpaceId
                || scope.AssetId != intent.AssetId
                || scope.Kind != AnalysisArtifactKind.MetadataTagCandidates
                || scope.Locator != intent.Locator)
            {
                continue;
            }
            if (!AnalysisMetadataManualValue.TryRead(
                    revision.CanonicalValueJson,
                    out string tag))
            {
                throw Invalid(AnalysisContractCode.InvalidMetadataInput);
            }
            if (latestByTag.TryGetValue(
                    tag,
                    out AnalysisManualRevision? previous))
            {
                if (previous is null)
                {
                    throw Invalid(AnalysisContractCode.InvalidMetadataInput);
                }
                if (revision.Revision == previous.Revision)
                {
                    throw Invalid(AnalysisContractCode.InvalidMetadataInput);
                }
                if (revision.Revision < previous.Revision)
                    continue;
            }
            latestByTag[tag] = revision;
        }
        return latestByTag
            .Where(entry => entry.Value.ExcludesMachineResult)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string? ExtensionCategory(string? extension)
    {
        if (extension is null)
            return null;
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp"
                or ".tif" or ".tiff" or ".heic" or ".avif" => "image",
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" or ".m4v"
                or ".wmv" or ".flv" => "video",
            ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" or ".ogg"
                or ".opus" or ".wma" => "audio",
            ".cbz" or ".cbr" or ".cb7" => "comic",
            _ => null
        };
    }

    private static AnalysisContractException Invalid(string code) =>
        new(code);
}
