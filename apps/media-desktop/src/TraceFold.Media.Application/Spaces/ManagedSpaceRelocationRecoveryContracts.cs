namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Durable migration checkpoints. The registry codec owns wire formatting; this
/// public enum is the single shared semantic mapping used by recovery.
/// </summary>
public enum ManagedSpaceRelocationCheckpoint
{
    SourceReserved,
    SourceDrained,
    TargetCreated,
    SnapshotFixed,
    TargetVerified,
    Reviewed,
    OwnershipTransferred,
    Activated,
    Finalized,
    Aborted
}

public enum ManagedSpaceRecoveryOldAction
{
    Unknown,
    ResumeTarget,
    ReopenSource
}

public static class ManagedSpaceRecoveryErrorCode
{
    public const string InvalidSelector =
        "space.recovery.invalid_selector";
    public const string NotFound =
        "space.recovery.not_found";
    public const string LiveForeignWriter =
        "space.recovery.live_foreign_writer";
    public const string IdentityMismatch =
        "space.recovery.identity_mismatch";
    public const string EvidenceMismatch =
        "space.recovery.evidence_mismatch";
    public const string OwnershipMissing =
        "space.recovery.ownership_missing";
    public const string OwnershipUnknown =
        "space.recovery.ownership_unknown";
    public const string IoUnknown =
        "space.recovery.io_unknown";
    public const string ResumeNotAllowed =
        "space.recovery.resume_not_allowed";
}

/// <summary>
/// Exact registered-operation selector inside the current SID canonical
/// namespace. The factory owns that namespace selection; no namespace/path is
/// accepted from UI or a DTO.
/// </summary>
public sealed record ManagedSpaceRecoverySelector
{
    public ManagedSpaceRecoverySelector(
        Guid migrationId,
        Guid maintenanceEpoch,
        string registryRawSha256)
    {
        if (migrationId == Guid.Empty || maintenanceEpoch == Guid.Empty)
        {
            throw new ArgumentException(
                ManagedSpaceRecoveryErrorCode.InvalidSelector);
        }

        MigrationId = migrationId;
        MaintenanceEpoch = maintenanceEpoch;
        RegistryRawSha256 =
            SpaceDescriptorContract.RequireSha256(
                registryRawSha256);
    }

    public Guid MigrationId { get; }
    public Guid MaintenanceEpoch { get; }
    public string RegistryRawSha256 { get; }
}

public sealed record ManagedSpaceRecoveryBlock(
    string Code,
    string Detail);

/// <summary>
/// Read-only discovery summary. It carries no recovery epoch, held resource or
/// admission capability; selecting it still requires a fresh factory Begin.
/// </summary>
public sealed record ManagedSpaceRelocationRecoverySummary(
    Guid MigrationId,
    Guid SelectedMaintenanceEpoch,
    SpaceId SpaceId,
    ManagedSpaceMaintenanceOwnership Ownership,
    ManagedSpaceRelocationCheckpoint Checkpoint,
    long RegistryGeneration,
    string RegistryRawSha256,
    SpaceContext? SourceContext,
    SpaceContext? TargetContext,
    bool? SourceHostClosed,
    bool PublicationUnknown,
    IReadOnlyList<ManagedSpaceRecoveryBlock> Blocks)
{
    public bool CanSelect =>
        Blocks is { Count: 0 }
        && !PublicationUnknown
        && Checkpoint != ManagedSpaceRelocationCheckpoint.Finalized
        && Ownership is
            ManagedSpaceMaintenanceOwnership.Old
            or ManagedSpaceMaintenanceOwnership.New;
}

/// <summary>
/// Freshly observed immutable recovery facts. Context and hashes are evidence,
/// not a writer/access grant.
/// </summary>
public sealed record ManagedSpaceRelocationRecoveryFacts(
    Guid MigrationId,
    Guid SelectedMaintenanceEpoch,
    Guid RecoveryEpoch,
    SpaceId SpaceId,
    ManagedSpaceMaintenanceOwnership Ownership,
    ManagedSpaceRelocationCheckpoint Checkpoint,
    long RegistryGeneration,
    string RegistryRawSha256,
    SpaceContext? SourceContext,
    SpaceContext? TargetContext,
    string? InventorySha256,
    long? SourceDatabaseLength,
    string? SourceDatabaseSha256,
    long? TargetDatabaseLength,
    string? TargetDatabaseSha256,
    IReadOnlyList<string> AppliedMigrations,
    bool? SourceHostClosed,
    bool? CheckpointValidated,
    bool PublicationUnknown,
    ManagedSpaceOwnershipTransferFacts? TransferFacts,
    IReadOnlyList<ManagedSpaceRecoveryBlock> Blocks)
{
    public bool RequiresOwnedSourceSnapshot =>
        Checkpoint == ManagedSpaceRelocationCheckpoint.Aborted
        || (int)Checkpoint
            >= (int)ManagedSpaceRelocationCheckpoint.SnapshotFixed;

    public bool RequiresOwnedTargetDatabase =>
        Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
        && (Ownership == ManagedSpaceMaintenanceOwnership.New
            || (int)Checkpoint
                >= (int)ManagedSpaceRelocationCheckpoint.TargetVerified);

    public bool CanResume =>
        Blocks is { Count: 0 }
        && !PublicationUnknown
        && CheckpointValidated == true
        && SourceHostClosed == true
        && Checkpoint != ManagedSpaceRelocationCheckpoint.Finalized
        && Ownership is
            ManagedSpaceMaintenanceOwnership.Old
            or ManagedSpaceMaintenanceOwnership.New;

    public ManagedSpaceRelocationRecoveryFacts Validate()
    {
        _ = SpaceDescriptorContract.RequireSha256(RegistryRawSha256);
        if (MigrationId == Guid.Empty
            || SelectedMaintenanceEpoch == Guid.Empty
            || RecoveryEpoch == Guid.Empty
            || !SpaceId.IsAssigned
            || RegistryGeneration < 0
            || !Enum.IsDefined(Ownership)
            || !Enum.IsDefined(Checkpoint)
            || AppliedMigrations is null
            || AppliedMigrations.Any(string.IsNullOrWhiteSpace)
            || Blocks is null
            || Blocks.Any(block =>
                block is null || string.IsNullOrWhiteSpace(block.Code))
            || TransferFacts is not null
                && (TransferFacts.MigrationId != MigrationId
                    || TransferFacts.SpaceId != SpaceId
                    || TransferFacts.MaintenanceEpoch
                        != SelectedMaintenanceEpoch
                    || SourceContext is null
                    || TargetContext is null
                    || TransferFacts.SourceRoot.Identity
                        != SourceContext.DataRoot.Identity
                    || TransferFacts.TargetRoot.Identity
                        != TargetContext.DataRoot.Identity
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        TransferFacts.SourceDescriptorSha256,
                        SourceContext.DescriptorSha256)
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        TransferFacts.TargetDescriptorSha256,
                        TargetContext.DescriptorSha256)
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        TransferFacts.InventorySha256,
                        InventorySha256)
                    || TransferFacts.SourceDatabaseLength
                        != SourceDatabaseLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        TransferFacts.SourceDatabaseSha256,
                        SourceDatabaseSha256)
                    || TransferFacts.TargetDatabaseLength
                        != TargetDatabaseLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        TransferFacts.TargetDatabaseSha256,
                        TargetDatabaseSha256)
                    || !TransferFacts.AppliedMigrations.SequenceEqual(
                        AppliedMigrations,
                        StringComparer.Ordinal))
            || InventorySha256 is not null
                && InvalidHash(InventorySha256)
            || SourceDatabaseSha256 is not null
                && InvalidHash(SourceDatabaseSha256)
            || TargetDatabaseSha256 is not null
                && InvalidHash(TargetDatabaseSha256)
            || SourceDatabaseLength is < 0
            || TargetDatabaseLength is < 0
            || (SourceDatabaseLength is null)
                != (SourceDatabaseSha256 is null)
            || (TargetDatabaseLength is null)
                != (TargetDatabaseSha256 is null)
            || !RequiresOwnedSourceSnapshot
                && (SourceDatabaseLength is not null
                    || SourceDatabaseSha256 is not null)
            || !RequiresOwnedTargetDatabase
                && (TargetDatabaseLength is not null
                    || TargetDatabaseSha256 is not null)
            || !RequiresOwnedSourceSnapshot
                && !RequiresOwnedTargetDatabase
                && AppliedMigrations.Count != 0
            || Checkpoint == ManagedSpaceRelocationCheckpoint.Aborted
                && Ownership != ManagedSpaceMaintenanceOwnership.Old
            || Checkpoint == ManagedSpaceRelocationCheckpoint.Finalized
                && Ownership != ManagedSpaceMaintenanceOwnership.New
            || Ownership == ManagedSpaceMaintenanceOwnership.New
                && (int)Checkpoint
                    < (int)ManagedSpaceRelocationCheckpoint
                        .OwnershipTransferred
            || Ownership == ManagedSpaceMaintenanceOwnership.Old
                && Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                && (int)Checkpoint
                    >= (int)ManagedSpaceRelocationCheckpoint
                        .OwnershipTransferred
            || RequiresOwnedSourceSnapshot
                && (InventorySha256 is null
                    || SourceDatabaseSha256 is null
                    || SourceDatabaseLength is null)
            || RequiresOwnedTargetDatabase
                && (TargetContext is null
                    || TargetDatabaseSha256 is null
                    || TargetDatabaseLength is null)
            || Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                && (int)Checkpoint
                    >= (int)ManagedSpaceRelocationCheckpoint.Reviewed
                && TransferFacts is null)
        {
            throw new ArgumentException(
                ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        }

        return this;
    }

    private static bool InvalidHash(string value) =>
        value.Length != 64 || !value.All(Uri.IsHexDigit);
}

public sealed class ManagedSpaceRelocationRecoveryException
    : InvalidOperationException
{
    public ManagedSpaceRelocationRecoveryException(
        string code,
        ManagedSpaceRecoverySelector selector,
        ManagedSpaceRelocationRecoveryFacts? facts,
        bool retryable,
        IEnumerable<ManagedSpaceRecoveryBlock>? blocks = null,
        Exception? innerException = null)
        : base(code, innerException)
    {
        ArgumentNullException.ThrowIfNull(selector);
        Code = code;
        Selector = selector;
        Facts = facts;
        Retryable = retryable;
        Blocks = Array.AsReadOnly(
            (facts?.Blocks ?? blocks ?? []).ToArray());
    }

    public string Code { get; }
    public ManagedSpaceRecoverySelector Selector { get; }
    public ManagedSpaceRelocationRecoveryFacts? Facts { get; }
    public bool Retryable { get; }
    public IReadOnlyList<ManagedSpaceRecoveryBlock> Blocks { get; }
}

public interface IManagedSpaceRelocationRecoveryCatalog
{
    /// <summary>
    /// Read-only discovery in the factory/current SID canonical namespace.
    /// Listing never acquires maintenance authority.
    /// </summary>
    ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
        ListAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Recovery starts from durable registered metadata, not an ordinary source
/// Host/lease. Create is inert; Begin performs current-SID namespace recovery
/// and must not mint a capability from selector data alone.
/// </summary>
public interface IManagedSpaceRelocationRecoveryFactory
{
    IManagedSpaceRelocationRecovery Create(
        ManagedSpaceRecoverySelector selector);
}

public interface IManagedSpaceRecoveryUse : IAsyncDisposable
{
    Guid MigrationId { get; }
    Guid RecoveryEpoch { get; }
    void EnsureActive();
}

public interface IManagedSpaceRelocationRecovery : IAsyncDisposable
{
    ValueTask<ManagedSpaceRelocationRecoveryFacts> BeginAsync(
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRelocationRecoveryFacts> RevalidateAsync(
        CancellationToken cancellationToken);

    ValueTask<
        TraceFold.Media.Application.Backup.IManagedSpaceRelocationRecoveryData>
        CreateDatabaseVerificationAccessAsync(
            ManagedSpaceRelocationRecoveryFacts expected,
            CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRelocationRecoveryFacts>
        ReobserveOwnershipAsync(
            ManagedSpaceRelocationRecoveryFacts expected,
            CancellationToken cancellationToken);

    /// <summary>
    /// Old pre-transfer only. Returns a normal maintenance child cap positioned
    /// at the verified/reviewed continuation point. The parent recovery keeper
    /// remains the unique owner of its original held resources.
    /// </summary>
    ValueTask<IManagedSpaceRelocationMaintenance> ResumeMigrationAsync(
        ManagedSpaceRelocationRecoveryFacts expected,
        CancellationToken cancellationToken);

    /// <summary>
    /// Old-only controlled branch. ResumeTarget uses the dedicated transfer
    /// path; ReopenSource durably closes the interrupted target branch and
    /// retains the target as protected. Unknown/default is rejected.
    /// </summary>
    ValueTask<ManagedSpaceOwnershipTransferReceipt> ResumeOldAsync(
        ManagedSpaceRelocationRecoveryFacts freshFacts,
        ManagedSpaceRecoveryOldAction action,
        CancellationToken cancellationToken);

    /// <summary>New-only finalize continuation; never republishes Old.</summary>
    ValueTask<ManagedSpaceOwnershipTransferReceipt> ResumeNewAsync(
        ManagedSpaceRelocationRecoveryFacts freshFacts,
        CancellationToken cancellationToken);

    ValueTask<IRootClaimLease> CreateCurrentOwnerWriterLeaseAsync(
        ManagedSpaceRelocationRecoveryFacts expected,
        CancellationToken cancellationToken);

    /// <summary>
    /// Recovery counterpart for a current-owner writer Host whose startup was
    /// issued but never became activated. Call only after the caller has closed
    /// and joined that exact Host. The implementation must require the issued
    /// lease/reference, current held namespace/header and zero recovery work
    /// uses. It is not authority to treat an issued or merely disposed lease as
    /// a proved closed Host.
    /// </summary>
    ValueTask ConfirmUnactivatedHostClosedAsync(
        IRootClaimLease exactCurrentOwner,
        CancellationToken cancellationToken);

    ValueTask ConfirmActivatedAsync(
        IRootClaimLease exactCurrentOwner,
        CancellationToken cancellationToken);

    ValueTask CompleteAsync(CancellationToken cancellationToken);

    ManagedSpaceRecoveryReceipt ReadReceipt();
}

public sealed record ManagedSpaceRecoveryReceipt(
    Guid MigrationId,
    Guid SelectedMaintenanceEpoch,
    Guid RecoveryEpoch,
    Guid? OperationId,
    ManagedSpaceMaintenanceOwnership Ownership,
    ManagedSpaceRelocationCheckpoint? Checkpoint,
    bool? CheckpointValidated,
    bool? SourceHostClosed,
    bool? SourceActivated,
    bool? TargetActivated,
    bool? RecoveryReleased,
    bool? JournalFinalized,
    bool PublicationUnknown,
    IReadOnlyList<string> KnownOwnedPaths,
    IReadOnlyList<ManagedSpaceRecoveryBlock> Blocks);
