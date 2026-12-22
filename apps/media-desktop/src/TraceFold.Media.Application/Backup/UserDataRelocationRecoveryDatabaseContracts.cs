using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

/// <summary>
/// Opaque recovery-owned database resources. The paths are observations of the
/// live recovery keeper and cannot independently authorize file access.
/// </summary>
public interface IManagedSpaceRelocationRecoveryData : IAsyncDisposable
{
    Guid MigrationId { get; }
    Guid RecoveryEpoch { get; }
    ManagedSpaceMaintenanceOwnership Ownership { get; }
    ManagedSpaceRelocationCheckpoint Checkpoint { get; }
    bool SourceHostClosed { get; }
    SpaceContext SourceContext { get; }
    SpaceContext? TargetContext { get; }
    string SourceMainDatabasePath { get; }
    string? OwnedSourceSnapshotPath { get; }
    string? OwnedTargetDatabasePath { get; }
    IManagedSpaceRecoveryUse RetainUse();
}

public sealed record UserDataRelocationRecoverySourceSnapshotEvidence(
    long Length,
    string Sha256,
    IReadOnlyList<string> AppliedMigrations);

public sealed record UserDataRelocationRecoveryDatabaseEvidence(
    long? SourceSnapshotLength,
    string? SourceSnapshotSha256,
    long? TargetDatabaseLength,
    string? TargetDatabaseSha256,
    IReadOnlyList<string> AppliedMigrations);

/// <summary>
/// Evidence returned after an old-owner partial target is replaced from the
/// exact owned source snapshot. A non-null previous path is evidence and names
/// the preserved partial target; it is not an independent file-access grant.
/// </summary>
public sealed record UserDataRelocationRecoveryTargetResetEvidence(
    long TargetDatabaseLength,
    string TargetDatabaseSha256,
    IReadOnlyList<string> AppliedMigrations,
    string? PreviousTargetBackupPath,
    long? PreviousTargetBackupLength,
    string? PreviousTargetBackupSha256);

public interface IUserDataRelocationRecoveryDatabaseVerifier
{
    /// <summary>
    /// Verifies the already-owned source snapshot at the durable SnapshotFixed
    /// checkpoint without creating or replacing it. The expected length/hash
    /// must come from the private recovery journal; the returned applied
    /// migrations are observed from this exact snapshot and may be persisted
    /// back only by the recovery owner.
    /// </summary>
    Task<UserDataRelocationRecoverySourceSnapshotEvidence>
        VerifySourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data,
            long expectedLength,
            string expectedSha256,
            CancellationToken cancellationToken);

    /// <summary>
    /// Old/SnapshotFixed only. Rebuilds the canonical target database from the
    /// already-owned source snapshot inside the same recovery use. Callers
    /// supply no source or target path. Any previous partial target is replaced
    /// atomically and retained at the returned backup identity.
    /// </summary>
    Task<UserDataRelocationRecoveryTargetResetEvidence>
        ResetTargetFromOwnedSourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data,
            ManagedSpaceRelocationRecoveryFacts expected,
            CancellationToken cancellationToken);

    Task<UserDataRelocationRecoverySourceSnapshotEvidence>
        CaptureSourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data,
            CancellationToken cancellationToken);

    Task<UserDataRelocationRecoveryDatabaseEvidence> VerifyAsync(
        IManagedSpaceRecoveryUse recoveryUse,
        IManagedSpaceRelocationRecoveryData data,
        ManagedSpaceRelocationRecoveryFacts expected,
        CancellationToken cancellationToken);
}
