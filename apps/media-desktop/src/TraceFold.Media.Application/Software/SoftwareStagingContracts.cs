using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software;

public static class SoftwareStagingErrorCode
{
    public const string InvalidRequest = "software.staging.invalid_request";
    public const string LeaseRequired = "software.staging.lease_required";
    public const string ContextMismatch = "software.staging.context_mismatch";
    public const string SourceOverlap = "software.staging.source_overlap";
    public const string DestinationBusy = "software.staging.destination_busy";
    public const string SourceChanged = "software.staging.source_changed";
    public const string CopyFailed = "software.staging.copy_failed";
    public const string TargetMismatch = "software.staging.target_mismatch";
    public const string CleanupFailed = "software.staging.cleanup_failed";
    public const string PublicationMoveUncertain =
        "software.staging.publication_move_uncertain";
}

public enum SoftwareStagingPhase
{
    ValidateSource,
    AcquireOperation,
    ValidateOperation,
    CreatePayload,
    AssociateStaging,
    CopyFiles,
    VerifyTarget,
    ReobserveSource,
    Ready,
    Cleanup
}

public sealed class SoftwareStagingException : IOException
{
    public SoftwareStagingException(
        string code,
        SoftwareStagingPhase phase,
        Exception? innerException = null,
        Guid? operationId = null,
        string? operationRootPath = null,
        string? payloadPath = null,
        IEnumerable<string>? knownOwnedPaths = null,
        IEnumerable<Exception>? cleanupFailures = null,
        bool? childrenCleaned = null,
        bool? operationReleased = null,
        IAsyncDisposable? retainedOperation = null)
        : base(code, innerException)
    {
        Code = code;
        Phase = phase;
        OperationId = operationId;
        OperationRootPath = operationRootPath;
        PayloadPath = payloadPath;
        KnownOwnedPaths = Array.AsReadOnly(
            (knownOwnedPaths ?? Array.Empty<string>()).ToArray());
        CleanupFailures = Array.AsReadOnly(
            (cleanupFailures ?? Array.Empty<Exception>()).ToArray());
        ChildrenCleaned = childrenCleaned;
        OperationReleased = operationReleased;
        RetainedOperation = retainedOperation;
    }

    public string Code { get; }
    public SoftwareStagingPhase Phase { get; }
    public Guid? OperationId { get; }
    public string? OperationRootPath { get; }
    public string? PayloadPath { get; }
    public IReadOnlyList<string> KnownOwnedPaths { get; }
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public bool? ChildrenCleaned { get; }
    public bool? OperationReleased { get; }
    public IAsyncDisposable? RetainedOperation { get; }
}

/// <summary>
/// Durable association observation made after the owned staging operation and
/// payload identity exist, before any directory or file is copied. It does not
/// grant the lease, payload path, publication target, or move authority.
/// </summary>
public sealed record SoftwareStagingAssociation(
    Guid OperationId,
    RootIdentitySnapshot OperationRoot,
    RootIdentity PayloadIdentity,
    string PayloadPath,
    SoftwareSourceIdentity Source,
    SoftwareTargetPayload Payload);

public interface ISoftwarePackageStager
{
    ValueTask<ISoftwareStagedPackage> StageManagedAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken);

    ValueTask<ISoftwareStagedPackage> StageManagedAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        Func<SoftwareStagingAssociation, CancellationToken, ValueTask>
            beforeCopyAsync,
        CancellationToken cancellationToken);

    ValueTask<ISoftwareStagedPackage> StageManagedAsync(
        IRootClaimLease managedLease,
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits,
        Func<SoftwareStagingAssociation, IAsyncDisposable, CancellationToken,
            ValueTask> beforeCopyAsync,
        CancellationToken cancellationToken);
}

/// <summary>
/// Live staged package. The operation remains held until explicit disposal;
/// PayloadPath is not a capability after this handle has ended.
/// </summary>
public interface ISoftwareStagedPackage : IDisposable, IAsyncDisposable
{
    Guid OperationId { get; }
    RootIdentitySnapshot OperationRoot { get; }
    RootIdentity PayloadIdentity { get; }
    string PayloadPath { get; }
    SoftwareTargetPayload Payload { get; }
    IReadOnlyList<string> KnownOwnedPaths { get; }
    bool ChildrenCleaned { get; }
    bool OperationReleased { get; }
}
