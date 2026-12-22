using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SoftwareLaunchTransitionRow
{
    public Guid TransitionId { get; set; }
    public Guid LaunchId { get; set; }
    public required string ConfigFingerprint { get; set; }
    public SoftwareLaunchLedgerState PreviousState { get; set; }
    public SoftwareLaunchLedgerState TargetState { get; set; }
    public long ExpectedRevision { get; set; }
    public long ResultRevision { get; set; }
    public DateTimeOffset RecordedAtUtc { get; set; }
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
    public SoftwareLaunchOperationRow Launch { get; set; } = null!;
}
