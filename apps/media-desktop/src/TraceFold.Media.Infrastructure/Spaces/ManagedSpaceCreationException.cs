using System.Collections.ObjectModel;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Failed creation is never reported as an unqualified success or as a rollback.
/// Retain exact known-owned objects for explicit recovery; never sweep unknowns.
/// RegistrationCommitted concerns persistent SpaceRoot ownership. The separate
/// CreatingReservationCommitted records earlier durable exclusion, even before
/// any directory/descriptor exists. No DB or content readiness is implied.
/// </summary>
public sealed class ManagedSpaceCreationException : InvalidOperationException
{
    internal ManagedSpaceCreationException(string stage, bool? registrationCommitted,
        IEnumerable<string> knownOwnedPaths, Exception innerException, bool? creatingReservationCommitted = false)
        : base("space.managed_creation_failed:" + stage, innerException)
    {
        Stage = stage;
        RegistrationCommitted = registrationCommitted;
        CreatingReservationCommitted = creatingReservationCommitted;
        KnownOwnedPaths = Array.AsReadOnly(knownOwnedPaths.ToArray());
    }

    public string Stage { get; }
    /// <summary>Null means canonical registry is Missing/Unknown, not "not committed".</summary>
    public bool? RegistrationCommitted { get; }
    /// <summary>Separate from persistent SpaceRoot ownership; null means unknown publication state.</summary>
    public bool? CreatingReservationCommitted { get; }
    public ReadOnlyCollection<string> KnownOwnedPaths { get; }
}

public sealed class SpaceInitializationException : InvalidOperationException
{
    internal SpaceInitializationException(string code) : base(code) => Code = code;
    internal SpaceInitializationException(string code, Exception innerException) : base(code, innerException) => Code = code;
    public string Code { get; }
}
