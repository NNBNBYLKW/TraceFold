namespace TraceFold.Media.Application.Software.Launch;

public enum SoftwareLaunchAdmissionState
{
    Ready,
    Blocked,
    Unknown
}

public enum SoftwareLaunchAdmissionErrorCode
{
    InvalidRequest,
    Rejected,
    AlreadySealed,
    DuplicateLaunch,
    LedgerBlocked,
    LedgerUnknown
}

public sealed class SoftwareLaunchAdmissionException : InvalidOperationException
{
    public SoftwareLaunchAdmissionException(
        SoftwareLaunchAdmissionErrorCode code,
        SoftwareLaunchAdmissionSealObservation? observation = null,
        Exception? innerException = null)
        : base(code.ToString(), innerException)
    {
        Code = code;
        Observation = observation;
    }

    public SoftwareLaunchAdmissionErrorCode Code { get; }
    public SoftwareLaunchAdmissionSealObservation? Observation { get; }
}

/// <summary>
/// Admission evidence only. It is not a root, process, Host-close or durable
/// success token.
/// </summary>
public sealed record SoftwareLaunchAdmissionSealObservation(
    SoftwareLaunchAdmissionState State,
    SoftwareLaunchLedgerBlockerProjection Ledger,
    string? ErrorCode = null)
{
    public bool IsReady => State == SoftwareLaunchAdmissionState.Ready;
}

/// <summary>
/// Admission identity needed before catalog/plan lookup. PackageId and
/// MediaAssetId are the same stable software-asset identity in the current
/// model.
/// </summary>
public sealed record SoftwareLaunchAdmissionRequest(
    Guid LaunchId,
    Guid PackageId,
    Guid MediaAssetId,
    int LaunchOrdinal);

/// <summary>
/// The future trusted launch orchestrator must hold this lease from admission
/// through durable Starting and actual startup/observer registration. Once a
/// long-lived Running/Unknown attempt has a genuine process/session owner and
/// durable ledger row, that separate owner takes over and this startup lease
/// may be released. Release is never exit evidence and never releases a root,
/// process handle or long-lived session.
/// </summary>
public interface ISoftwareLaunchAdmissionLease : IAsyncDisposable
{
    SoftwareLaunchLedgerIntent Intent { get; }
    CancellationToken CancellationToken { get; }
    void EnsureActive();
}

public interface ISoftwareLaunchStartupAdmissionLease : IAsyncDisposable
{
    SoftwareLaunchAdmissionRequest Request { get; }
    CancellationToken CancellationToken { get; }
    void EnsureActive();
}

/// <summary>
/// Keeps new launch admission closed for the protected maintenance/backup/
/// lifecycle operation. Dispose only after the protected operation has fully
/// ended. A blocked/unknown acquisition is never returned as a reusable lease.
/// </summary>
public interface ISoftwareLaunchMaintenanceLease : IAsyncDisposable
{
    SoftwareLaunchAdmissionSealObservation Observation { get; }
}

public interface ISoftwareLaunchStartupAdmissionGate
{
    ISoftwareLaunchStartupAdmissionLease BeginStartup(
        SoftwareLaunchAdmissionRequest request,
        CancellationToken cancellationToken);
}

public interface ISoftwareLaunchAdmissionGate
    : ISoftwareLaunchStartupAdmissionGate
{
    ISoftwareLaunchAdmissionLease BeginAttempt(
        SoftwareLaunchLedgerIntent intent,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stops new admissions, joins in-process attempts, then requires a complete
    /// empty nonterminal ledger observation. The caller must hold the returned
    /// lease through the actual lifecycle/backup operation. Blocked or unknown
    /// observations throw and do not return a lease.
    /// </summary>
    Task<ISoftwareLaunchMaintenanceLease> SealForMaintenanceAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// If maintenance is active, the shutdown request is not accepted and this
    /// call throws SoftwareLaunchAdmissionException with AlreadySealed without
    /// installing the permanent shutdown seal. The exact maintenance lease may
    /// retire, after which the same coordinator can accept a later shutdown. With no
    /// maintenance conflict, accepted shutdown and pre-cancel remain
    /// permanently sealed. Any non-Ready result forbids Host disposal.
    /// </summary>
    Task<SoftwareLaunchAdmissionSealObservation> SealForShutdownAsync(
        CancellationToken cancellationToken);
}
