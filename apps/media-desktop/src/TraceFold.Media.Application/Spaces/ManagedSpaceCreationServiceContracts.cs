using TraceFold.Media.Application.Common;

namespace TraceFold.Media.Application.Spaces;

public enum ManagedSpaceNamespaceIntent { Unknown, ExistingNamespace, BootstrapNewNamespace }
public enum ManagedSpaceRegistrationState { Unknown, NotCommitted, Committed }
public enum ManagedSpaceInitializationState { Unknown, Incomplete, Ready }
public enum ManagedSpaceCreationPhase
{
    ValidateRequest, CreateSpace, VerifySpace, CreateDatabase, MigrateDatabase,
    ConfigureSettings, CloseDatabase, CompleteInitialization, ReleaseGuards, ReleaseLease, Ready
}

/// <summary>No target ID input. Only the creator's returned lease supplies the actual ID.</summary>
public sealed record ManagedSpaceCreationRequest(
    string DisplayName, string ParentDirectory, string DirectoryName, ManagedSpaceNamespaceIntent NamespaceIntent);

/// <summary>
/// Observed publication and cleanup facts are independent. Ready is success of
/// this operation, not merely a journal that may have committed before an error.
/// Null closure/release values mean unknown. KnownOwnedPaths is not a cleanup grant.
/// </summary>
public sealed record ManagedSpaceCreationFacts(
    ManagedSpaceCreationPhase Phase,
    ManagedSpaceRegistrationState RegistrationState,
    ManagedSpaceInitializationState InitializationState,
    bool Ready,
    SpaceContext? Context,
    bool? DatabaseWritersClosed,
    bool? LeaseReleased,
    IReadOnlyList<string> KnownOwnedPaths,
    Exception? InitializationObservationFailure);

public sealed record ManagedSpaceCreationResult(
    SpaceContext Context, AppDataPaths Paths, ManagedSpaceCreationFacts Facts)
{
    public SpaceId SpaceId => Context.SpaceId;
    public bool Ready => Facts.Ready;
}

public interface IManagedSpaceCreationService
{
    Task<ManagedSpaceCreationResult> CreateAsync(
        ManagedSpaceCreationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Preserves the original failure/typed creator receipt and separate cleanup
/// errors. UI cancellation is Code=space.creation.cancelled, including a wrapped primary cause;
/// never discard Facts when presenting cancellation or offering diagnostics.
/// </summary>
public sealed class ManagedSpaceCreationServiceException : InvalidOperationException
{
    public ManagedSpaceCreationServiceException(string code, ManagedSpaceCreationFacts facts,
        Exception primaryFailure, IEnumerable<Exception> cleanupFailures)
        : base(code, primaryFailure)
    {
        Code = code;
        Facts = facts;
        CleanupFailures = Array.AsReadOnly(cleanupFailures.ToArray());
    }
    public string Code { get; }
    public ManagedSpaceCreationFacts Facts { get; }
    public Exception PrimaryFailure => InnerException!;
    public IReadOnlyList<Exception> CleanupFailures { get; }
}
