namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// User-supplied target location intent only. The maintenance runtime must
/// freshly verify the existing parent, strict unresolved suffix, absence and
/// resulting physical identity; this record is never creation proof.
/// </summary>
public sealed record ManagedSpaceRelocationIntent
{
    public ManagedSpaceRelocationIntent(
        string destinationParentDirectory,
        string directoryName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            destinationParentDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryName);
        if (!Path.IsPathFullyQualified(destinationParentDirectory)
            || directoryName is "." or ".."
            || directoryName.IndexOfAny(
                Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("space.relocation.invalid_intent");
        }

        DestinationParentDirectory =
            Path.GetFullPath(destinationParentDirectory);
        DirectoryName = directoryName;
    }

    public string DestinationParentDirectory { get; }
    public string DirectoryName { get; }
}

public enum ManagedSpaceMaintenanceOwnership
{
    Unknown,
    Old,
    New,
    Missing
}

/// <summary>
/// Read-only observation of whether the current source can begin relocation.
/// Ready is not maintenance authority; BeginAsync must repeat the exact check
/// under its durable transaction.
/// </summary>
public enum ManagedSpaceRelocationBeginEligibility
{
    Ready,
    ActiveRelocation,
    OtherWriterPresent,
    SourceWriterUnavailable
}

public sealed class ManagedSpaceRelocationBeginConflictException : InvalidOperationException
{
    public ManagedSpaceRelocationBeginConflictException(
        ManagedSpaceRelocationBeginEligibility eligibility,
        Exception? innerException = null)
        : base("space.relocation.begin_ineligible", innerException)
    {
        if (eligibility == ManagedSpaceRelocationBeginEligibility.Ready)
        {
            throw new ArgumentException(
                "space.relocation.ready_is_not_a_conflict",
                nameof(eligibility));
        }

        Eligibility = eligibility;
    }

    public ManagedSpaceRelocationBeginEligibility Eligibility { get; }
}

/// <summary>
/// Optional preflight for the concrete relocation maintenance operation.
/// Implementations must perform no durable write and must not replace the
/// authoritative BeginAsync check.
/// </summary>
public interface IManagedSpaceRelocationBeginPreflight
{
    ValueTask<ManagedSpaceRelocationBeginEligibility>
        InspectBeginEligibilityAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Immutable authority-transfer facts supplied by the live maintenance
/// transaction after target review. The facts are revalidated under the short
/// registry lock; this record is not permission to transfer ownership.
/// </summary>
public sealed record ManagedSpaceOwnershipTransferFacts
{
    public ManagedSpaceOwnershipTransferFacts(
        Guid migrationId,
        SpaceId spaceId,
        RootIdentitySnapshot sourceRoot,
        RootIdentitySnapshot targetRoot,
        string sourceDescriptorSha256,
        string targetDescriptorSha256,
        long registryGeneration,
        string registryRawSha256,
        string inventorySha256,
        long sourceDatabaseLength,
        string sourceDatabaseSha256,
        long targetDatabaseLength,
        string targetDatabaseSha256,
        IEnumerable<string> appliedMigrations,
        Guid maintenanceEpoch)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        ArgumentNullException.ThrowIfNull(targetRoot);
        ArgumentNullException.ThrowIfNull(appliedMigrations);
        if (migrationId == Guid.Empty
            || !spaceId.IsAssigned
            || registryGeneration < 0
            || sourceDatabaseLength < 0
            || targetDatabaseLength < 0
            || maintenanceEpoch == Guid.Empty)
        {
            throw new ArgumentException(
                "space.relocation.invalid_transfer_facts");
        }

        MigrationId = migrationId;
        SpaceId = spaceId;
        SourceRoot = sourceRoot;
        TargetRoot = targetRoot;
        SourceDescriptorSha256 =
            SpaceDescriptorContract.RequireSha256(
                sourceDescriptorSha256);
        TargetDescriptorSha256 =
            SpaceDescriptorContract.RequireSha256(
                targetDescriptorSha256);
        RegistryGeneration = registryGeneration;
        RegistryRawSha256 =
            SpaceDescriptorContract.RequireSha256(
                registryRawSha256);
        InventorySha256 =
            SpaceDescriptorContract.RequireSha256(
                inventorySha256);
        SourceDatabaseLength = sourceDatabaseLength;
        SourceDatabaseSha256 =
            SpaceDescriptorContract.RequireSha256(
                sourceDatabaseSha256);
        TargetDatabaseLength = targetDatabaseLength;
        TargetDatabaseSha256 =
            SpaceDescriptorContract.RequireSha256(
                targetDatabaseSha256);
        AppliedMigrations = Array.AsReadOnly(
            appliedMigrations.Distinct(StringComparer.Ordinal)
                .ToArray());
        MaintenanceEpoch = maintenanceEpoch;
    }

    public Guid MigrationId { get; }
    public SpaceId SpaceId { get; }
    public RootIdentitySnapshot SourceRoot { get; }
    public RootIdentitySnapshot TargetRoot { get; }
    public string SourceDescriptorSha256 { get; }
    public string TargetDescriptorSha256 { get; }
    public long RegistryGeneration { get; }
    public string RegistryRawSha256 { get; }
    public string InventorySha256 { get; }
    public long SourceDatabaseLength { get; }
    public string SourceDatabaseSha256 { get; }
    public long TargetDatabaseLength { get; }
    public string TargetDatabaseSha256 { get; }
    public IReadOnlyList<string> AppliedMigrations { get; }
    public Guid MaintenanceEpoch { get; }
}

/// <summary>
/// Observed publication result. Unknown must retain both reservations and must
/// not be rewritten as Old/New or trigger automatic cleanup.
/// </summary>
public sealed record ManagedSpaceOwnershipTransferReceipt(
    ManagedSpaceMaintenanceOwnership Ownership,
    long? ObservedRegistryGeneration,
    string? ObservedRegistryRawSha256,
    IReadOnlyList<string> KnownOwnedPaths)
{
    public ManagedSpaceOwnershipTransferReceipt Validate()
    {
        if (!Enum.IsDefined(Ownership)
            || ObservedRegistryGeneration is < 0
            || KnownOwnedPaths is null
            || KnownOwnedPaths.Any(string.IsNullOrWhiteSpace)
            || ObservedRegistryRawSha256 is not null
                && (ObservedRegistryRawSha256.Length != 64
                    || !ObservedRegistryRawSha256.All(Uri.IsHexDigit)))
        {
            throw new ArgumentException(
                "space.relocation.invalid_ownership_receipt");
        }

        return this;
    }
}

public sealed record ManagedSpaceRelocationCopyResult(
    string InventorySha256,
    long FileCount,
    long ByteCount,
    IReadOnlyList<string> KnownOwnedPaths,
    IReadOnlySet<string> AvailableOriginalIdentities)
{
    public ManagedSpaceRelocationCopyResult Validate()
    {
        _ = SpaceDescriptorContract.RequireSha256(InventorySha256);
        if (FileCount < 0
            || ByteCount < 0
            || KnownOwnedPaths is null
            || KnownOwnedPaths.Any(string.IsNullOrWhiteSpace)
            || AvailableOriginalIdentities is null
            || AvailableOriginalIdentities.Distinct(StringComparer.Ordinal)
                .Count() != AvailableOriginalIdentities.Count
            || AvailableOriginalIdentities.Any(identity =>
                string.IsNullOrWhiteSpace(identity)
                || identity.IndexOf('\u001f') <= 0
                || identity.LastIndexOf('\u001f')
                    == identity.Length - 1))
        {
            throw new ArgumentException(
                "space.relocation.invalid_copy_result");
        }

        return this;
    }
}

public sealed record ManagedSpaceRelocationDatabaseFacts(
    long SourceDatabaseLength,
    string SourceDatabaseSha256,
    long TargetDatabaseLength,
    string TargetDatabaseSha256,
    IReadOnlyList<string> AppliedMigrations)
{
    public ManagedSpaceRelocationDatabaseFacts Validate()
    {
        _ = SpaceDescriptorContract.RequireSha256(
            SourceDatabaseSha256);
        _ = SpaceDescriptorContract.RequireSha256(
            TargetDatabaseSha256);
        if (SourceDatabaseLength < 0
            || TargetDatabaseLength < 0
            || AppliedMigrations is null
            || AppliedMigrations.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException(
                "space.relocation.invalid_database_facts");
        }

        return this;
    }
}

/// <summary>
/// Backend lifecycle facts for the public migration receipt mapper. Nullable
/// values preserve Unknown where a preceding failure prevented observation.
/// </summary>
public sealed record ManagedSpaceMaintenanceReceipt(
    Guid MigrationId,
    ManagedSpaceMaintenanceOwnership Ownership,
    SpaceContext? SourceContext,
    SpaceContext? TargetContext,
    bool? SourceDrained,
    bool? SourceLeaseReleased,
    bool? TargetWritersClosed,
    bool? TargetActivated,
    bool? MaintenanceReleased,
    bool? JournalFinalized,
    IReadOnlyList<string> KnownOwnedPaths,
    bool? SourceHostClosed = null);

/// <summary>
/// Opaque use token retained from a genuine maintenance target capability.
/// Callers must keep the scope active through database/audio I/O.
/// </summary>
public interface IManagedSpaceMaintenanceUse : IAsyncDisposable
{
    Guid MigrationId { get; }
    void EnsureActive();
}

/// <summary>
/// Maintenance-owned target capability. It is not a registered ordinary target
/// writer. The only way to consume it is through RetainUse; its context and path
/// properties are not independent access grants. Disposing this facade ends its
/// work uses only; the maintenance operation retains the original creation
/// proof/root guard until transfer, activation or typed unknown handling.
/// </summary>
public interface IManagedSpaceRelocationTarget : IAsyncDisposable
{
    Guid MigrationId { get; }
    SpaceId SpaceId { get; }
    SpaceContext SourceContext { get; }
    SpaceContext TargetContext { get; }
    string SourceDatabasePath { get; }
    string OwnedStagedDatabasePath { get; }
    IManagedSpaceMaintenanceUse RetainUse();
}

public interface IManagedSpaceRelocationMaintenance : IAsyncDisposable
{
    // These properties are observations of the exact private operation. They
    // do not independently prove that the source lease ownership was detached
    // from ManagedSpaceLaunchSession or that another process cannot write.
    Guid MigrationId { get; }
    SpaceContext SourceContext { get; }
    ManagedSpaceMaintenancePurpose Purpose { get; }
    long ExpectedRegistryGeneration { get; }
    string ExpectedRegistryRawSha256 { get; }

    ValueTask BeginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Must be called only after the trusted lifecycle proves the old source
    /// Host and all source-root operations are drained.
    /// </summary>
    ValueTask HandoffDrainedSourceAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Records the trusted lifecycle boundary only after the old Host close /
    /// join has actually completed. The private implementation must require the
    /// same handed-off source lease, namespace epoch, held header/guard and zero
    /// source operations. Until confirmed, CreateTargetAsync and maintenance
    /// release must remain blocked.
    /// </summary>
    ValueTask ConfirmSourceHostClosedAsync(
        IRootClaimLease exactSource,
        CancellationToken cancellationToken);

    ValueTask<IManagedSpaceRelocationTarget> CreateTargetAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Copies and verifies regular source members only. The live
    /// database/space.db and its -wal/-shm/-journal sidecars are excluded; the
    /// already-captured standalone staged database must never be overwritten.
    /// AvailableOriginalIdentities must come from this verified copy inventory.
    /// </summary>
    ValueTask<ManagedSpaceRelocationCopyResult>
        CopyAndVerifyFilesAsync(
            CancellationToken cancellationToken);

    ValueTask<ManagedSpaceOwnershipTransferFacts> CreateReviewAsync(
        ManagedSpaceRelocationDatabaseFacts databaseFacts,
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceOwnershipTransferReceipt>
        PublishOwnershipAsync(
            ManagedSpaceOwnershipTransferFacts facts,
            CancellationToken cancellationToken);

    ValueTask<IRootClaimLease> CreateTargetWriterLeaseAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Records a target writer whose Host startup was issued but never became
    /// activated only after the caller has actually closed and joined that exact
    /// Host. The implementation must match the issued target lease/reference,
    /// current held namespace/header and zero target work uses. This method is
    /// not a target activation grant and must not infer closure from disposal.
    /// </summary>
    ValueTask ConfirmUnactivatedTargetHostClosedAsync(
        IRootClaimLease exactTarget,
        CancellationToken cancellationToken);

    ValueTask ConfirmActivatedAsync(
        IRootClaimLease actualTargetLease,
        CancellationToken cancellationToken);

    ValueTask CompleteAsync(CancellationToken cancellationToken);

    ManagedSpaceMaintenanceReceipt ReadReceipt();
}

/// <summary>
/// Actual admitted source lease is required. Creating this object does not begin
/// maintenance or grant a target; BeginAsync performs the durable seal. Create
/// borrows the source reference and owns only the maintenance-operation object.
/// The launch session remains the sole source-lease disposer until a successful
/// HandoffDrainedSourceAsync followed by exact-once lifecycle acknowledgement
/// detaches that same private lease. Disposing a pre-handoff maintenance object
/// must never dispose the borrowed source lease.
/// </summary>
public interface IManagedSpaceRelocationMaintenanceFactory
{
    IManagedSpaceRelocationMaintenance Create(
        IRootClaimLease actualSource,
        ManagedSpaceRelocationIntent intent);
}
