namespace TraceFold.Media.Domain.Analysis;

public enum AnalysisCapability
{
    MetadataRuleCandidates,
    Ocr,
    Transcription,
    FaceClustering
}

public enum AnalysisArtifactKind
{
    MetadataTagCandidates,
    OcrText,
    AudioTranscript,
    FaceClusters
}

/// <summary>
/// Inputs that can affect a result. Processors opt into only the dimensions they
/// actually consume.
/// </summary>
[Flags]
public enum AnalysisInputDependency
{
    None = 0,
    ContentSha256 = 1 << 0,
    MetadataVersion = 1 << 1,
    PageOrderVersion = 1 << 2
}

public static class AnalysisContractCode
{
    public const string InvalidIdentity = "analysis.contract.invalid_identity";
    public const string InvalidGrant = "analysis.contract.invalid_grant";
    public const string InvalidLocator = "analysis.contract.invalid_locator";
    public const string InvalidJob = "analysis.contract.invalid_job";
    public const string InvalidTransition = "analysis.contract.invalid_transition";
    public const string InvalidMetadataInput =
        "analysis.contract.invalid_metadata_input";
    public const string InvalidArtifact = "analysis.contract.invalid_artifact";
    public const string InvalidManualRevision =
        "analysis.contract.invalid_manual_revision";
}

public sealed class AnalysisContractException(
    string code,
    string? detail = null) : Exception(detail ?? code)
{
    public string Code { get; } = code;
}

/// <summary>
/// The current asset state observed for authorization and lifecycle checks.
/// Content, metadata, page order and lifecycle are separate dimensions; only the
/// dimensions declared by the processor enter its intent identity.
/// </summary>
public sealed record AnalysisTargetIdentity
{
    private AnalysisTargetIdentity(
        Guid spaceId,
        Guid assetId,
        string sourceSha256,
        long metadataVersion,
        long? pageOrderVersion,
        long lifecycleVersion)
    {
        SpaceId = spaceId;
        AssetId = assetId;
        SourceSha256 = sourceSha256;
        MetadataVersion = metadataVersion;
        PageOrderVersion = pageOrderVersion;
        LifecycleVersion = lifecycleVersion;
    }

    public Guid SpaceId { get; }

    public Guid AssetId { get; }

    public string SourceSha256 { get; }

    public long MetadataVersion { get; }

    /// <summary>
    /// Null means page order was not observed or is not applicable. A processor
    /// that declares this dependency cannot create an intent without a value.
    /// </summary>
    public long? PageOrderVersion { get; }

    /// <summary>
    /// An authorization/ABA gate. It is deliberately not an unconditional
    /// artifact invalidation input.
    /// </summary>
    public long LifecycleVersion { get; }

    public static AnalysisTargetIdentity Create(
        Guid spaceId,
        Guid assetId,
        string sourceSha256,
        long metadataVersion,
        long? pageOrderVersion,
        long lifecycleVersion)
    {
        if (spaceId == Guid.Empty
            || assetId == Guid.Empty
            || !IsSha256(sourceSha256)
            || metadataVersion < 0
            || pageOrderVersion is <= 0
            || lifecycleVersion <= 0)
        {
            throw Invalid(AnalysisContractCode.InvalidIdentity);
        }
        return new(
            spaceId,
            assetId,
            sourceSha256.ToUpperInvariant(),
            metadataVersion,
            pageOrderVersion,
            lifecycleVersion);
    }

    internal static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    internal static AnalysisContractException Invalid(string code) =>
        new(code);
}

/// <summary>
/// The exact version dimensions consumed by one processor. Null dimensions were
/// not declared as dependencies and therefore do not affect intent equality.
/// </summary>
public sealed record AnalysisInputVersions
{
    private AnalysisInputVersions(
        string sourceSha256,
        long? metadataVersion,
        long? pageOrderVersion)
    {
        SourceSha256 = sourceSha256;
        MetadataVersion = metadataVersion;
        PageOrderVersion = pageOrderVersion;
    }

    public string SourceSha256 { get; }

    public long? MetadataVersion { get; }

    public long? PageOrderVersion { get; }

    public bool Matches(AnalysisTargetIdentity target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return string.Equals(
                SourceSha256,
                target.SourceSha256,
                StringComparison.Ordinal)
            && (MetadataVersion is null
                || MetadataVersion == target.MetadataVersion)
            && (PageOrderVersion is null
                || PageOrderVersion == target.PageOrderVersion);
    }

    internal static AnalysisInputVersions Create(
        AnalysisTargetIdentity target,
        AnalysisInputDependency dependencies)
    {
        long? pageOrderVersion =
            dependencies.HasFlag(AnalysisInputDependency.PageOrderVersion)
                ? target.PageOrderVersion
                    ?? throw AnalysisTargetIdentity.Invalid(
                        AnalysisContractCode.InvalidIdentity)
                : null;
        return new(
            target.SourceSha256,
            dependencies.HasFlag(AnalysisInputDependency.MetadataVersion)
                ? target.MetadataVersion
                : null,
            pageOrderVersion);
    }
}

public sealed record AnalysisProcessorIdentity
{
    private AnalysisProcessorIdentity(
        string processorKey,
        string processorVersion,
        AnalysisCapability capability,
        AnalysisInputDependency inputDependencies,
        string? modelKey,
        string? modelVersion)
    {
        ProcessorKey = processorKey;
        ProcessorVersion = processorVersion;
        Capability = capability;
        InputDependencies = inputDependencies;
        ModelKey = modelKey;
        ModelVersion = modelVersion;
    }

    public string ProcessorKey { get; }

    public string ProcessorVersion { get; }

    public AnalysisCapability Capability { get; }

    public AnalysisInputDependency InputDependencies { get; }

    public string? ModelKey { get; }

    public string? ModelVersion { get; }

    public bool UsesModel => ModelKey is not null;

    public static AnalysisProcessorIdentity Create(
        string processorKey,
        string processorVersion,
        AnalysisCapability capability,
        AnalysisInputDependency inputDependencies,
        string? modelKey = null,
        string? modelVersion = null)
    {
        const AnalysisInputDependency supportedDependencies =
            AnalysisInputDependency.ContentSha256
            | AnalysisInputDependency.MetadataVersion
            | AnalysisInputDependency.PageOrderVersion;
        if (!IsToken(processorKey, 128)
            || !IsToken(processorVersion, 128)
            || !Enum.IsDefined(capability)
            || !inputDependencies.HasFlag(
                AnalysisInputDependency.ContentSha256)
            || (inputDependencies & ~supportedDependencies) != 0
            || (capability == AnalysisCapability.MetadataRuleCandidates
                && !inputDependencies.HasFlag(
                    AnalysisInputDependency.MetadataVersion))
            || (modelKey is null) != (modelVersion is null)
            || (modelKey is not null
                && (!IsToken(modelKey, 128)
                    || !IsToken(modelVersion, 128))))
        {
            throw AnalysisTargetIdentity.Invalid(
                AnalysisContractCode.InvalidIdentity);
        }
        return new(
            processorKey,
            processorVersion,
            capability,
            inputDependencies,
            modelKey,
            modelVersion);
    }

    private static bool IsToken(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && !value.Any(char.IsControl);
}

/// <summary>
/// Complete machine-work identity. The dependency snapshot excludes unrelated
/// target-version changes; lifecycle authorization remains a current operation
/// gate rather than an identity component.
/// </summary>
public sealed record AnalysisIntentIdentity
{
    private AnalysisIntentIdentity(
        Guid spaceId,
        Guid assetId,
        AnalysisInputVersions inputVersions,
        AnalysisProcessorIdentity processor,
        AnalysisLocator locator,
        string parameterFingerprint)
    {
        SpaceId = spaceId;
        AssetId = assetId;
        InputVersions = inputVersions;
        Processor = processor;
        Locator = locator;
        ParameterFingerprint = parameterFingerprint;
    }

    public Guid SpaceId { get; }

    public Guid AssetId { get; }

    public AnalysisInputVersions InputVersions { get; }

    public AnalysisProcessorIdentity Processor { get; }

    public AnalysisLocator Locator { get; }

    public string ParameterFingerprint { get; }

    public bool MatchesCurrentInput(AnalysisTargetIdentity target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return SpaceId == target.SpaceId
            && AssetId == target.AssetId
            && InputVersions.Matches(target);
    }

    public static AnalysisIntentIdentity Create(
        AnalysisTargetIdentity target,
        AnalysisProcessorIdentity processor,
        AnalysisLocator locator,
        string parameterFingerprint)
    {
        if (target is null
            || processor is null
            || locator is null
            || !AnalysisTargetIdentity.IsSha256(parameterFingerprint))
        {
            throw Invalid(AnalysisContractCode.InvalidIdentity);
        }
        return new(
            target.SpaceId,
            target.AssetId,
            AnalysisInputVersions.Create(
                target,
                processor.InputDependencies),
            processor,
            locator,
            parameterFingerprint.ToUpperInvariant());
    }

    private static AnalysisContractException Invalid(string code) =>
        new(code);
}
