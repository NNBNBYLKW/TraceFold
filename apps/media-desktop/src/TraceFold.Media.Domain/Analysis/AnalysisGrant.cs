namespace TraceFold.Media.Domain.Analysis;

public enum AnalysisGrantSourceKind
{
    ExplicitAssetSelection,
    ExplicitSpacePolicy
}

public enum AnalysisGrantValidationStatus
{
    Valid,
    NotFound,
    Expired,
    Revoked,
    SourceChanged,
    ScopeMismatch,
    CapabilityMissing,
    Unknown
}

public sealed record AnalysisGrantSource
{
    public AnalysisGrantSource(
        AnalysisGrantSourceKind kind,
        string sourceId,
        long sourceRevision)
    {
        if (!Enum.IsDefined(kind)
            || string.IsNullOrWhiteSpace(sourceId)
            || sourceId.Length > 256
            || sourceId.Any(char.IsControl)
            || sourceRevision < 0)
        {
            throw Invalid();
        }
        Kind = kind;
        SourceId = sourceId;
        SourceRevision = sourceRevision;
    }

    public AnalysisGrantSourceKind Kind { get; }

    public string SourceId { get; }

    public long SourceRevision { get; }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidGrant);
}

/// <summary>
/// A historical authorization observation. It must be checked against current
/// source revision, revocation generation and expiry before content access.
/// Possession of this record is not authority.
/// </summary>
public sealed record AnalysisGrant
{
    private AnalysisGrant(
        Guid grantId,
        AnalysisTargetIdentity target,
        AnalysisLocator locator,
        IReadOnlyList<AnalysisCapability> capabilities,
        AnalysisGrantSource source,
        long authorizationRevision,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc,
        long revocationGeneration)
    {
        GrantId = grantId;
        Target = target;
        Locator = locator;
        Capabilities = capabilities;
        Source = source;
        AuthorizationRevision = authorizationRevision;
        IssuedAtUtc = issuedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        RevocationGeneration = revocationGeneration;
    }

    public Guid GrantId { get; }

    public AnalysisTargetIdentity Target { get; }

    public AnalysisLocator Locator { get; }

    public IReadOnlyList<AnalysisCapability> Capabilities { get; }

    public AnalysisGrantSource Source { get; }

    public long AuthorizationRevision { get; }

    public DateTimeOffset IssuedAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public long RevocationGeneration { get; }

    public static AnalysisGrant Create(
        Guid grantId,
        AnalysisTargetIdentity target,
        AnalysisLocator locator,
        IEnumerable<AnalysisCapability> capabilities,
        AnalysisGrantSource source,
        long authorizationRevision,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc,
        long revocationGeneration)
    {
        IEnumerable<AnalysisCapability> values =
            capabilities ?? Array.Empty<AnalysisCapability>();
        AnalysisCapability[] unique = values
            .Distinct()
            .OrderBy(value => value)
            .ToArray();
        if (grantId == Guid.Empty
            || target is null
            || locator is null
            || source is null
            || unique.Length == 0
            || unique.Any(value => !Enum.IsDefined(value))
            || authorizationRevision < 0
            || revocationGeneration < 0
            || issuedAtUtc == default
            || expiresAtUtc <= issuedAtUtc)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidGrant);
        }
        return new(
            grantId,
            target,
            locator,
            Array.AsReadOnly(unique),
            source,
            authorizationRevision,
            issuedAtUtc,
            expiresAtUtc,
            revocationGeneration);
    }
}
