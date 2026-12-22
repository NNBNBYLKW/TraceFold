using System.Diagnostics.CodeAnalysis;

namespace TraceFold.Media.Application.Spaces;

public enum SpacesFailurePhase
{
    Unknown, StartupAnchor, StartupAdmission, StartupRoles, OperationReservation,
    OperationPromotion, SessionRelease, InitializationComplete
}

public interface ISpacesFailureFacts { SpacesFailureFacts FailureFacts { get; } }

/// <summary>
/// Facts supplied by an owning Spaces catch/dispose boundary. Exception objects
/// are retained, not flattened or rebuilt. An opaque Aggregate's inner roles and
/// phase stay Unknown; its first item is never assumed to be primary. Codes come
/// only from explicit typed fields/fixed producer tokens, never raw Message.
/// Each node keeps its ORIGINAL boundary primary and ONLY that boundary's cleanup.
/// A known PrimaryFailure may itself link another facts node. It is not replaced
/// by a leaf or merged cleanup list; consumers combine explicit links with visited
/// and self-reference guards. Unknown phase remains Unknown across boundaries.
/// </summary>
public sealed class SpacesFailureFacts
{
    private static readonly object OwnedFactsKey = new();
    public SpacesFailureFacts(Exception? primaryFailure, IEnumerable<Exception> cleanupFailures,
        SpacesFailurePhase boundaryPhase, string? boundaryCode, string? primaryCode = null, bool? primaryAttributionKnown = null)
    {
        ArgumentNullException.ThrowIfNull(cleanupFailures);
        PrimaryFailure = primaryFailure;
        CleanupFailures = Array.AsReadOnly(cleanupFailures.ToArray());
        BoundaryPhase = Enum.IsDefined(boundaryPhase) ? boundaryPhase : SpacesFailurePhase.Unknown;
        BoundaryStableCode = CodeToken(boundaryCode);
        if (primaryFailure is not null && TryRead(primaryFailure, out SpacesFailureFacts? known))
        {
            PrimaryAttributionKnown = known.PrimaryAttributionKnown;
            PrimaryPhase = known.PrimaryPhase;
            PrimaryStableCode = known.PrimaryStableCode;
        }
        else
        {
            PrimaryAttributionKnown = primaryFailure is not null && primaryFailure is not AggregateException;
            PrimaryPhase = PrimaryAttributionKnown ? BoundaryPhase : SpacesFailurePhase.Unknown;
            PrimaryStableCode = PrimaryAttributionKnown ? CodeToken(primaryCode) : null;
        }
        if (primaryAttributionKnown == false)
        {
            PrimaryAttributionKnown = false;
            PrimaryPhase = SpacesFailurePhase.Unknown;
            PrimaryStableCode = null;
        }
    }

    public Exception? PrimaryFailure { get; }
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public bool PrimaryAttributionKnown { get; }
    public SpacesFailurePhase BoundaryPhase { get; }
    public SpacesFailurePhase PrimaryPhase { get; }
    public string? BoundaryStableCode { get; }
    public string? PrimaryStableCode { get; }

    public static SpacesFailureFacts Unknown(Exception failure) =>
        new(failure, [], SpacesFailurePhase.Unknown, null, primaryAttributionKnown: false);

    /// <summary>Reads only this explicit contract; never parses Message or walks Aggregate inners.</summary>
    public static bool TryRead(Exception failure, [NotNullWhen(true)] out SpacesFailureFacts? facts)
    {
        ArgumentNullException.ThrowIfNull(failure);
        facts = failure is ISpacesFailureFacts typed ? typed.FailureFacts : failure.Data[OwnedFactsKey] as SpacesFailureFacts;
        return facts is not null;
    }

    /// <summary>
    /// Called only by an owning producer before rethrowing the SAME exception.
    /// Diagnostic data only, never admission authority. PrimaryFailure may be
    /// this original exception itself: readers must not recursively re-read it.
    /// </summary>
    public static void AttachToOwnedException(Exception failure, SpacesFailureFacts facts)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(facts);
        if (failure is not ISpacesFailureFacts) failure.Data[OwnedFactsKey] = facts;
    }

    private static string? CodeToken(string? value) => !string.IsNullOrEmpty(value) && value.Length <= 256
        && value[0] is >= 'a' and <= 'z' && value.Contains('.')
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':') ? value : null;
}

/// <summary>Compatible Aggregate family with explicit owner-attributed facts; original inners/stack/token retained.</summary>
public sealed class SpacesFailureAggregateException : AggregateException, ISpacesFailureFacts
{
    public SpacesFailureAggregateException(SpacesFailureFacts facts)
        : base(facts.BoundaryStableCode ?? "writer.failure_unknown",
            facts.PrimaryFailure is null ? facts.CleanupFailures : new[] { facts.PrimaryFailure! }.Concat(facts.CleanupFailures))
        => FailureFacts = facts;
    public SpacesFailureFacts FailureFacts { get; }
}
