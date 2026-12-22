using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Launch;

public enum SoftwareLaunchProducerStatus
{
    Started,
    Existing,
    NotStarted,
    Blocked,
    Unsupported,
    Unknown
}

public enum SoftwareLaunchNativeCreationKnowledge
{
    NotCreated,
    CreatedSuspended,
    Unsupported,
    Unknown
}

public enum SoftwareLaunchTreeExitKnowledge
{
    Exited,
    Unknown
}

public sealed record SoftwareLaunchProducerRequest(
    Guid LaunchId,
    Guid PackageId,
    Guid MediaAssetId,
    long ExpectedMetadataVersion,
    long ExpectedLifecycleVersion,
    int LaunchOrdinal)
{
    public SoftwareLaunchAdmissionRequest ToAdmissionRequest() =>
        new(LaunchId, PackageId, MediaAssetId, LaunchOrdinal);

    public SoftwareLaunchPlanRequest ToPlanRequest() =>
        new(PackageId, MediaAssetId, ExpectedMetadataVersion,
            ExpectedLifecycleVersion, LaunchOrdinal);
}

public sealed record SoftwareLaunchHostStartPaths(
    string ApplicationPath,
    string WorkingDirectory);

/// <summary>
/// Application-side bridge to A's genuine private launch use. Implementations
/// must mint the use only from the exact live managed root lease and retain that
/// parent through process ownership. Paths are observations from that use, not
/// detached filesystem grants.
/// </summary>
public interface ISoftwareLaunchHostUseFactory
{
    ValueTask<ISoftwareLaunchHostUse> AcquireAsync(
        IRootClaimLease actualManagedLease,
        ISoftwareLaunchOwnedResources resources,
        CancellationToken cancellationToken);
}

public interface ISoftwareLaunchHostUse : IAsyncDisposable
{
    SpaceContext Context { get; }
    RootIdentitySnapshot SoftwareRoot { get; }
    void EnsureActive(CancellationToken cancellationToken);

    /// <summary>
    /// Resolve and verify only beneath this live use's software root, pinning
    /// the exact payload/executable/working-directory identities and bytes.
    /// </summary>
    ValueTask<SoftwareLaunchHostStartPaths> ResolveStartPathsAsync(
        SoftwareLaunchPlan plan,
        CancellationToken cancellationToken);
}

public sealed class SoftwareLaunchNativeStartRequest
{
    public SoftwareLaunchNativeStartRequest(
        SoftwareLaunchLedgerIntent intent,
        ISoftwareLaunchHostUse hostUse,
        string applicationPath,
        IEnumerable<string> arguments,
        string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(hostUse);
        ArgumentNullException.ThrowIfNull(applicationPath);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        Intent = intent;
        HostUse = hostUse;
        ApplicationPath = applicationPath;
        string[] copy = arguments.Take(129).ToArray();
        if (copy.Length > 128 || copy.Any(argument => argument is null))
            throw new ArgumentException(
                "software.launch.native_arguments_invalid");
        Arguments = Array.AsReadOnly(copy);
        WorkingDirectory = workingDirectory;
    }

    public SoftwareLaunchLedgerIntent Intent { get; }
    public ISoftwareLaunchHostUse HostUse { get; }
    public string ApplicationPath { get; }
    public IReadOnlyList<string> Arguments { get; }
    public string WorkingDirectory { get; }
}

public sealed record SoftwareLaunchNativeCreateResult(
    SoftwareLaunchNativeCreationKnowledge Knowledge,
    SoftwareLaunchProcessMetadata? Metadata,
    ISoftwareLaunchSuspendedProcess? Process,
    string? ErrorCode = null,
    bool ProcessLifetimeResolved = false,
    IAsyncDisposable? RetainedResource = null);

public sealed record SoftwareLaunchResumeResult(int PreviousSuspendCount);

public sealed record SoftwareLaunchTreeExitObservation(
    SoftwareLaunchTreeExitKnowledge Knowledge,
    SoftwareLaunchControlledTreeExitEvidence? Evidence,
    string? ErrorCode = null);

/// <summary>
/// Native suspended-process owner. The factory method may perform OS work when
/// called, but construction/discovery must not. Only CreateProcessW success with
/// exact identity and Job assignment returns CreatedSuspended. NotCreated is
/// permitted only when the OS call definitively created no process.
/// </summary>
public interface ISoftwareLaunchNativeProcessFactory
{
    ValueTask<SoftwareLaunchNativeCreateResult> CreateSuspendedAsync(
        SoftwareLaunchNativeStartRequest request,
        CancellationToken cancellationToken);
}

public interface ISoftwareLaunchSuspendedProcess :
    IAsyncDisposable,
    ISoftwarePublicationCloseAcknowledgement
{
    SoftwareLaunchProcessMetadata Metadata { get; }

    /// <summary>Exactly one suspension-resume attempt is allowed.</summary>
    SoftwareLaunchResumeResult Resume();

    /// <summary>
    /// Uses held exact process/Job handles plus Job active-process inspection.
    /// Completion-port messages alone are not terminal evidence.
    /// </summary>
    Task<SoftwareLaunchTreeExitObservation> WaitForTreeExitAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Allowed only before any resume attempt and only for this exact owned
    /// suspended root. Returns only after process/Job wait confirms tree exit.
    /// </summary>
    Task<SoftwareLaunchTreeExitObservation> TerminateNeverResumedAndWaitAsync(
        CancellationToken cancellationToken);
}

public interface ISoftwareLaunchRun : IAsyncDisposable
{
    Guid LaunchId { get; }
    SoftwareLaunchLedgerRecord Current { get; }
    SoftwareLaunchProcessMetadata? ProcessMetadataBinding { get; }
    Task<SoftwareLaunchLedgerRecord> WaitForExitAsync(
        CancellationToken cancellationToken);
}

public sealed record SoftwareLaunchProducerResult(
    SoftwareLaunchProducerStatus Status,
    Guid LaunchId,
    SoftwareLaunchLedgerRecord? Record,
    ISoftwareLaunchRun? Run,
    string? ErrorCode = null,
    IAsyncDisposable? RetainedResource = null,
    Exception? PrimaryFailure = null);

public interface ISoftwareLaunchProducer
{
    Task<SoftwareLaunchProducerResult> StartAsync(
        IRootClaimLease actualManagedLease,
        SoftwareLaunchProducerRequest request,
        CancellationToken cancellationToken);
}

public sealed class SoftwareLaunchProducerException : InvalidOperationException
{
    public SoftwareLaunchProducerException(string code,
        SoftwareLaunchProducerStatus status,
        SoftwareLaunchLedgerRecord? record = null,
        ISoftwareLaunchRun? run = null,
        Exception? innerException = null,
        IAsyncDisposable? retainedResource = null)
        : base(code, innerException)
    {
        Code = code;
        Status = status;
        Record = record;
        Run = run;
        RetainedResource = retainedResource;
    }

    public string Code { get; }
    public SoftwareLaunchProducerStatus Status { get; }
    public SoftwareLaunchLedgerRecord? Record { get; }
    public ISoftwareLaunchRun? Run { get; }
    public IAsyncDisposable? RetainedResource { get; }
}
