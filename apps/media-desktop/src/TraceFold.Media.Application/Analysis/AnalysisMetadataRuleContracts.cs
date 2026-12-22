using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

/// <summary>
/// Explicit metadata observations supplied by a caller. This DTO contains no
/// path, stream or filesystem capability.
/// </summary>
public sealed record AnalysisMetadataFacts
{
    public AnalysisMetadataFacts(
        string? fileExtension,
        int? widthPixels,
        int? heightPixels,
        long? durationMilliseconds,
        DateOnly? declaredSourceDate,
        DateTimeOffset? fileCreatedAtUtc,
        IEnumerable<string> authors,
        IEnumerable<string> albums,
        IEnumerable<string> existingTags)
    {
        if (widthPixels is <= 0
            || heightPixels is <= 0
            || durationMilliseconds is < 0)
        {
            throw Invalid();
        }
        FileExtension = NormalizeExtension(fileExtension);
        WidthPixels = widthPixels;
        HeightPixels = heightPixels;
        DurationMilliseconds = durationMilliseconds;
        DeclaredSourceDate = declaredSourceDate;
        FileCreatedAtUtc = fileCreatedAtUtc;
        Authors = NormalizeValues(authors, 128);
        Albums = NormalizeValues(albums, 128);
        ExistingTags = NormalizeValues(existingTags, 128);
    }

    public string? FileExtension { get; }

    public int? WidthPixels { get; }

    public int? HeightPixels { get; }

    public long? DurationMilliseconds { get; }

    public DateOnly? DeclaredSourceDate { get; }

    public DateTimeOffset? FileCreatedAtUtc { get; }

    public IReadOnlyList<string> Authors { get; }

    public IReadOnlyList<string> Albums { get; }

    public IReadOnlyList<string> ExistingTags { get; }

    private static string? NormalizeScalar(
        string? value,
        int maximumLength)
    {
        if (value is null)
            return null;
        string normalized = value.Trim();
        if (normalized.Length == 0)
            return null;
        if (normalized.Length > maximumLength
            || normalized.Any(char.IsControl))
        {
            throw Invalid();
        }
        return normalized;
    }

    private static string? NormalizeExtension(string? value)
    {
        string? normalized = NormalizeScalar(value, 32);
        if (normalized is null)
            return null;
        if (normalized.Contains('/')
            || normalized.Contains('\\'))
        {
            throw Invalid();
        }
        return normalized.ToLowerInvariant();
    }

    private static IReadOnlyList<string> NormalizeValues(
        IEnumerable<string>? values,
        int maximumLength)
    {
        if (values is null)
            throw Invalid();
        string[] normalized = values
            .Select(value => NormalizeScalar(value, maximumLength))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Array.AsReadOnly(normalized);
    }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidMetadataInput);
}

public sealed record AnalysisMetadataRuleInput
{
    public AnalysisMetadataRuleInput(
        AnalysisTargetIdentity source,
        AnalysisMetadataFacts facts,
        IEnumerable<string> allowedVocabulary,
        IEnumerable<AnalysisManualRevision> manualRevisions)
    {
        Source = source ?? throw Invalid();
        Facts = facts ?? throw Invalid();
        AllowedVocabulary = NormalizeVocabulary(allowedVocabulary);
        AnalysisManualRevision[] revisions =
            (manualRevisions ?? throw Invalid()).ToArray();
        if (revisions.Any(revision => revision is null))
            throw Invalid();
        ManualRevisions = Array.AsReadOnly(revisions);
    }

    /// <summary>
    /// The current asset observation from which Facts were projected. It must be
    /// an explicit caller input so Job fields cannot relabel another asset's
    /// facts after the fact.
    /// </summary>
    public AnalysisTargetIdentity Source { get; }

    public AnalysisMetadataFacts Facts { get; }

    public IReadOnlyList<string> AllowedVocabulary { get; }

    public IReadOnlyList<AnalysisManualRevision> ManualRevisions { get; }

    private static IReadOnlyList<string> NormalizeVocabulary(
        IEnumerable<string>? values)
    {
        if (values is null)
            throw Invalid();
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (string value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw Invalid();
            string trimmed = value.Trim();
            if (trimmed.Length > 128 || trimmed.Any(char.IsControl))
                throw Invalid();
            normalized.Add(trimmed);
        }
        string[] ordered = normalized
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Array.AsReadOnly(ordered);
    }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidMetadataInput);
}

public sealed record AnalysisMetadataTagCandidate
{
    public AnalysisMetadataTagCandidate(
        string tag,
        string ruleKey,
        string explanation)
    {
        string normalizedTag = tag?.Trim() ?? string.Empty;
        string normalizedRuleKey = ruleKey?.Trim() ?? string.Empty;
        string normalizedExplanation = explanation?.Trim() ?? string.Empty;
        if (normalizedTag.Length == 0
            || normalizedTag.Length > 128
            || normalizedTag.Any(char.IsControl)
            || normalizedRuleKey.Length == 0
            || normalizedRuleKey.Length > 128
            || normalizedRuleKey.Any(char.IsControl)
            || normalizedExplanation.Length == 0
            || normalizedExplanation.Length > 512
            || normalizedExplanation.Any(char.IsControl))
        {
            throw Invalid();
        }
        Tag = normalizedTag;
        RuleKey = normalizedRuleKey;
        Explanation = normalizedExplanation;
    }

    public string Tag { get; }

    public string RuleKey { get; }

    public string Explanation { get; }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidArtifact);
}
