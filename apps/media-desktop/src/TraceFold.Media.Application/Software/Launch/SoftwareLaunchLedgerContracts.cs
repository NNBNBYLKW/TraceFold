using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Software.Launch;

public enum SoftwareLaunchLedgerState
{
    Starting,
    CreatedSuspended,
    Running,
    Unknown,
    Exited,
    NotStarted
}

public enum SoftwareLaunchLedgerWriteDisposition
{
    Created,
    Transitioned,
    Idempotent
}

public enum SoftwareLaunchNotStartedReason
{
    RejectedBeforeProcessCreation,
    CancelledBeforeProcessCreation,
    NativeCreateFailedBeforeProcessCreation
}

public enum SoftwareLaunchLedgerErrorCode
{
    InvalidRequest,
    NotFound,
    IntentConflict,
    TransitionConflict,
    StaleRevision,
    InvalidTransition,
    StoreContract,
    ReadUnknown
}

public sealed class SoftwareLaunchLedgerException : InvalidOperationException
{
    public SoftwareLaunchLedgerException(SoftwareLaunchLedgerErrorCode code,
        Exception? innerException = null)
        : base(code.ToString(), innerException) => Code = code;

    public SoftwareLaunchLedgerErrorCode Code { get; }
}

/// <summary>
/// Immutable launch intent. LaunchId is an independent ledger identity; it is
/// never derived from, or treated as authority equal to, PackageId,
/// ImportOperationId or PublicationId. ConfigFingerprint is a versioned hash of
/// the complete selected launch configuration, including arguments and working
/// directory. ImportFingerprint retains the original import history and is not
/// a launch-config identity by itself.
/// </summary>
public sealed record SoftwareLaunchLedgerIntent(
    Guid LaunchId,
    Guid PackageId,
    Guid MediaAssetId,
    Guid ImportOperationId,
    Guid PublicationId,
    int LaunchOrdinal,
    long MetadataVersion,
    long LifecycleVersion,
    string ConfigFingerprint,
    string ImportFingerprint,
    string RelativePayloadPath,
    string PayloadSha256,
    int PayloadVersion,
    string RelativeExecutablePath,
    long ExecutableLength,
    string ExecutableSha256)
{
    public static SoftwareLaunchLedgerIntent FromPlan(Guid launchId,
        SoftwareLaunchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new(launchId, plan.PackageId, plan.MediaAssetId,
            plan.ImportOperationId, plan.PublicationId, plan.LaunchOrdinal,
            plan.MetadataVersion, plan.LifecycleVersion,
            ComputeLaunchConfigFingerprint(plan), plan.IntentFingerprint,
            plan.RelativePayloadPath,
            plan.PayloadSha256, plan.PayloadVersion, plan.RelativeExecutablePath,
            plan.ExecutableLength, plan.ExecutableSha256);
    }

    private static string ComputeLaunchConfigFingerprint(
        SoftwareLaunchPlan plan)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(
            HashAlgorithmName.SHA256);
        void Number(long value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            hash.AppendData(bytes);
        }
        void Text(string? value)
        {
            if (value is null)
            {
                Number(-1);
                return;
            }
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(value);
            Number(bytes.Length);
            hash.AppendData(bytes);
        }

        Text("tracefold-software-launch-config-v1");
        Number(1);
        Text(plan.PackageId.ToString("D"));
        Text(plan.MediaAssetId.ToString("D"));
        Text(plan.ImportOperationId.ToString("D"));
        Text(plan.PublicationId.ToString("D"));
        Number(plan.LaunchOrdinal);
        Number(plan.MetadataVersion);
        Number(plan.LifecycleVersion);
        Text(plan.RelativePayloadPath);
        Text(plan.PayloadSha256.ToUpperInvariant());
        Number(plan.PayloadVersion);
        Text(plan.RelativeExecutablePath);
        Number(plan.ExecutableLength);
        Text(plan.ExecutableSha256.ToUpperInvariant());
        Number(plan.Arguments.Count);
        foreach (string argument in plan.Arguments)
            Text(argument);
        Text(plan.RelativeWorkingDirectoryPath);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

/// <summary>
/// Data-only historical metadata. None of these values is a handle, liveness
/// observation or permission to signal, query or reuse a process.
/// </summary>
public sealed record SoftwareLaunchProcessMetadata(
    int? ProcessId = null,
    long? ProcessCreationTimeUtcFileTime = null,
    string? JobReference = null);

/// <summary>
/// Produced only after the future trusted launcher's controlled process-tree
/// observer confirms full exit. Root PID exit, Host close or disposal of a
/// handle is not this evidence and must not construct it. The state machine
/// rejects evidence bound to a different LaunchId or ConfigFingerprint.
/// </summary>
public sealed record SoftwareLaunchControlledTreeExitEvidence(
    Guid EvidenceId,
    Guid LaunchId,
    string ConfigFingerprint,
    int? ExitCode = null);

/// <summary>
/// Produced only when it is positively known that no process was created. An
/// ambiguous create/failure path is Unknown, never NotStarted. The state
/// machine rejects evidence bound to a different LaunchId or ConfigFingerprint.
/// </summary>
public sealed record SoftwareLaunchNoProcessCreatedEvidence(
    Guid EvidenceId,
    Guid LaunchId,
    string ConfigFingerprint,
    SoftwareLaunchNotStartedReason Reason);

public sealed record SoftwareLaunchLedgerStart(
    SoftwareLaunchLedgerIntent Intent,
    DateTimeOffset RecordedAtUtc);

/// <summary>
/// Durable current projection. Transition events remain a store concern and
/// are never reconstructed from process handles or OS observations.
/// </summary>
public sealed record SoftwareLaunchLedgerRecord(
    SoftwareLaunchLedgerIntent Intent,
    long Revision,
    SoftwareLaunchLedgerState State,
    DateTimeOffset UpdatedAtUtc,
    string? ReasonCode = null,
    SoftwareLaunchProcessMetadata? ProcessMetadata = null,
    SoftwareLaunchControlledTreeExitEvidence? TreeExitEvidence = null,
    SoftwareLaunchNoProcessCreatedEvidence? NoProcessEvidence = null);

public sealed record SoftwareLaunchLedgerWriteResult(
    SoftwareLaunchLedgerRecord Record,
    SoftwareLaunchLedgerWriteDisposition Disposition);

public abstract record SoftwareLaunchLedgerTransition(
    Guid TransitionId,
    Guid LaunchId,
    long ExpectedRevision,
    DateTimeOffset RecordedAtUtc);

public sealed record SoftwareLaunchRunningTransition(
    Guid TransitionId,
    Guid LaunchId,
    long ExpectedRevision,
    DateTimeOffset RecordedAtUtc,
    SoftwareLaunchProcessMetadata? ProcessMetadata = null)
    : SoftwareLaunchLedgerTransition(TransitionId, LaunchId, ExpectedRevision,
        RecordedAtUtc);

public sealed record SoftwareLaunchCreatedSuspendedTransition(
    Guid TransitionId,
    Guid LaunchId,
    long ExpectedRevision,
    DateTimeOffset RecordedAtUtc,
    SoftwareLaunchProcessMetadata ProcessMetadata)
    : SoftwareLaunchLedgerTransition(TransitionId, LaunchId, ExpectedRevision,
        RecordedAtUtc);

public sealed record SoftwareLaunchUnknownTransition(
    Guid TransitionId,
    Guid LaunchId,
    long ExpectedRevision,
    DateTimeOffset RecordedAtUtc,
    string ReasonCode,
    SoftwareLaunchProcessMetadata? ProcessMetadata = null)
    : SoftwareLaunchLedgerTransition(TransitionId, LaunchId, ExpectedRevision,
        RecordedAtUtc);

public sealed record SoftwareLaunchExitedTransition(
    Guid TransitionId,
    Guid LaunchId,
    long ExpectedRevision,
    DateTimeOffset RecordedAtUtc,
    SoftwareLaunchControlledTreeExitEvidence TreeExitEvidence)
    : SoftwareLaunchLedgerTransition(TransitionId, LaunchId, ExpectedRevision,
        RecordedAtUtc);

public sealed record SoftwareLaunchNotStartedTransition(
    Guid TransitionId,
    Guid LaunchId,
    long ExpectedRevision,
    DateTimeOffset RecordedAtUtc,
    SoftwareLaunchNoProcessCreatedEvidence NoProcessEvidence)
    : SoftwareLaunchLedgerTransition(TransitionId, LaunchId, ExpectedRevision,
        RecordedAtUtc);

/// <summary>
/// Null filters read every nonterminal launch. Supplying an asset filter
/// requires both identities; they must be present together and equal.
/// </summary>
public sealed record SoftwareLaunchLedgerActivityQuery(
    Guid? PackageId = null,
    Guid? MediaAssetId = null);

/// <summary>
/// Complete means the store returned a consistent set of all matching
/// nonterminal ledger rows. It is still data, not a process observation.
/// </summary>
public sealed record SoftwareLaunchLedgerActivityObservation(
    bool ObservationComplete,
    IReadOnlyList<SoftwareLaunchLedgerRecord> Records);

/// <summary>
/// Thin persistence contract owned by the Persistence writer. Starting and
/// every transition must be durably committed before returning. Same LaunchId
/// plus the exact same intent is idempotent; a different intent is a typed
/// conflict. TransitionId repeats use the same rule. No method starts, observes
/// or controls a process.
/// </summary>
public interface ISoftwareLaunchLedgerReader
{
    Task<SoftwareLaunchLedgerRecord?> FindAsync(Guid launchId,
        CancellationToken cancellationToken);

    Task<SoftwareLaunchLedgerActivityObservation> ReadNonterminalAsync(
        SoftwareLaunchLedgerActivityQuery query,
        CancellationToken cancellationToken);
}

/// <summary>
/// Write surface for the future trusted launch orchestrator. Consumers such as
/// normal close and library lifecycle should receive only
/// ISoftwareLaunchLedgerReader and the pure blocker projector.
/// </summary>
public interface ISoftwareLaunchLedgerStore : ISoftwareLaunchLedgerReader
{
    Task<SoftwareLaunchLedgerWriteResult> RecordStartingAsync(
        SoftwareLaunchLedgerStart start, CancellationToken cancellationToken);

    Task<SoftwareLaunchLedgerWriteResult> AppendTransitionAsync(
        SoftwareLaunchLedgerTransition transition,
        CancellationToken cancellationToken);
}
