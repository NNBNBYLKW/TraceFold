using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public static class UserDataRelocationDatabaseErrorCode
{
    public const string SchemaUnknown =
        "relocation.database_schema_unknown";
    public const string MigrationsUnknown =
        "relocation.database_migrations_unknown";
    public const string ActiveConflicts =
        "relocation.database_active_conflicts";
    public const string NonterminalIngest =
        "relocation.database_nonterminal_ingest";
    public const string PendingCleanup =
        "relocation.database_pending_cleanup";
    public const string ActiveSourceUnmapped =
        "relocation.database_active_source_unmapped";
    public const string SidecarPresent =
        "relocation.database_sidecar_present";
    public const string InventoryInvalid =
        "relocation.database_inventory_invalid";
    public const string Transaction =
        "relocation.database_transaction";
}

public enum UserDataRelocationDatabaseBlockKind
{
    ActiveConflict,
    NonterminalIngest,
    PendingCleanup,
    UnmappedActiveSource
}

/// <summary>
/// Reviewable blocking fact. Paths are deliberately absent: persisted paths are
/// provenance/execution identities, not authority to reopen or delete them in
/// the target space.
/// </summary>
public sealed record UserDataRelocationDatabaseBlock(
    UserDataRelocationDatabaseBlockKind Kind,
    string Table,
    long AffectedCount);

public sealed class UserDataRelocationDatabaseException : InvalidOperationException
{
    public UserDataRelocationDatabaseException(
        string code,
        string message,
        IEnumerable<UserDataRelocationDatabaseBlock>? blocks = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Blocks = Array.AsReadOnly((blocks ?? []).ToArray());
    }

    public string Code { get; }
    public IReadOnlyList<UserDataRelocationDatabaseBlock> Blocks { get; }
}

/// <summary>
/// Inventory identities produced by the live copy/maintenance owner. They are
/// metadata only; roots and the staged database path come from the opaque live
/// target capability rather than this request.
/// </summary>
public sealed record UserDataRelocationDatabaseRebindRequest(
    IReadOnlySet<string> AvailableOriginalIdentities);

/// <summary>
/// Counts only paths safely rebound by the same-Space relocation rule.
/// Operational/external rows remain provenance and are never rewritten into
/// target-space access or deletion authority.
/// </summary>
public sealed record UserDataRelocationDatabaseRebindResult(
    int RebasedSourceFileCount,
    int RebasedActiveSourceFileCount,
    int MissingActiveSourceFileCount,
    int RebasedProcessingPlanInputCount,
    long PreservedConflictCaseCount,
    long PreservedIngestOperationCount,
    long PreservedCleanupEntryCount,
    long TargetDatabaseLength,
    string TargetDatabaseSha256,
    IReadOnlyList<string> AppliedMigrations);

public interface IUserDataRelocationDatabaseRebinder
{
    Task ValidateAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        UserDataRelocationDatabaseRebindRequest request,
        CancellationToken cancellationToken);

    Task<UserDataRelocationDatabaseRebindResult> RebindAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        UserDataRelocationDatabaseRebindRequest request,
        CancellationToken cancellationToken);
}
