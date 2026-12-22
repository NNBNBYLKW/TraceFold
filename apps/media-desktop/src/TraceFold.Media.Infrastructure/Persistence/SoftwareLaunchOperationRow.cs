using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SoftwareLaunchOperationRow
{
    public Guid LaunchId { get; set; }
    public Guid PackageId { get; set; }
    public Guid MediaAssetId { get; set; }
    public Guid ImportOperationId { get; set; }
    public Guid PublicationId { get; set; }
    public int LaunchOrdinal { get; set; }
    public long MetadataVersion { get; set; }
    public long LifecycleVersion { get; set; }
    public required string ConfigFingerprint { get; set; }
    public required string ImportFingerprint { get; set; }
    public required string RelativePayloadPath { get; set; }
    public required string PayloadSha256 { get; set; }
    public int PayloadVersion { get; set; }
    public required string RelativeExecutablePath { get; set; }
    public long ExecutableLength { get; set; }
    public required string ExecutableSha256 { get; set; }
    public SoftwareLaunchLedgerState State { get; set; }
    public long Revision { get; set; }
    public string? ReasonCode { get; set; }
    public int? ProcessId { get; set; }
    public long? ProcessCreationTimeUtcFileTime { get; set; }
    public string? JobReference { get; set; }
    public Guid? TreeExitEvidenceId { get; set; }
    public Guid? TreeExitEvidenceLaunchId { get; set; }
    public string? TreeExitEvidenceConfigFingerprint { get; set; }
    public int? TreeExitCode { get; set; }
    public Guid? NoProcessEvidenceId { get; set; }
    public Guid? NoProcessEvidenceLaunchId { get; set; }
    public string? NoProcessEvidenceConfigFingerprint { get; set; }
    public SoftwareLaunchNotStartedReason? NoProcessReason { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public ICollection<SoftwareLaunchTransitionRow> Transitions { get; } = [];
}
