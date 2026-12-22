using TraceFold.Media.Application.Software.Import;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SoftwareImportOperationRow
{
    public Guid ImportOperationId { get; set; }
    public Guid PackageId { get; set; }
    public required string IntentFingerprint { get; set; }
    public required string IntentJson { get; set; }
    public SoftwareImportState State { get; set; } =
        SoftwareImportState.Prepared;
    public SoftwareImportCommitKnowledge CommitKnowledge { get; set; } =
        SoftwareImportCommitKnowledge.NotAttempted;

    public Guid? StageOperationId { get; set; }
    public string? StageOperationRootJson { get; set; }
    public string? StagePayloadVolumeSerialNumber { get; set; }
    public string? StagePayloadFileId { get; set; }
    public string? StagePayloadPath { get; set; }

    public Guid? PublicationId { get; set; }
    public string? ObservedContainerVolumeSerialNumber { get; set; }
    public string? ObservedContainerFileId { get; set; }
    public string? ExpectedPayloadVolumeSerialNumber { get; set; }
    public string? ExpectedPayloadFileId { get; set; }
    public string? ContainerRelativePath { get; set; }
    public string? PlannedPayloadRelativePath { get; set; }
    public string? NormalizedPayloadRelativePath { get; set; }
    public string? PayloadSha256 { get; set; }
    public DateTimeOffset? TargetObservedAtUtc { get; set; }
    public int PayloadVersion { get; set; } = 1;

    public string? ObservedTargetPayloadVolumeSerialNumber { get; set; }
    public string? ObservedTargetPayloadFileId { get; set; }
    public string? ObservedPayloadRelativePath { get; set; }
    public DateTimeOffset? PublishedVerifiedAtUtc { get; set; }

    public SoftwareSourceCleanupState SourceCleanupState { get; set; } =
        SoftwareSourceCleanupState.Kept;
    public string? ErrorCode { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? CommittedAtUtc { get; set; }
}
