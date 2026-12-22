using TraceFold.Media.Application.Library;

namespace TraceFold.Media.Application.SavedViews;

public static class SavedViewLimits
{
    public const int LegacyDefinitionVersion = 1;
    public const int PreviousDefinitionVersion = 2;
    public const int FavoriteFilterDefinitionVersion = 3;
    public const int ReadingProgressDefinitionVersion = 4;
    public const int DefinitionVersion = 5;
    public const int MaximumNameLength = 128;
    public const int MaximumDefinitionBytes = 16 * 1024;
    public const int MaximumReferencesPerKind = 256;
}

/// <summary>
/// One current-Host DB row. Id is stable; Version is the positive row CAS
/// revision. DefinitionVersion is the payload schema, not that revision.
/// Raw unknown definitions must remain unchanged unless explicitly deleted.
/// This identity is not a cross-space source or command capability.
/// </summary>
public sealed record SavedLibraryView(Guid Id, string Name, long Version, int DefinitionVersion, string DefinitionJson);

public enum SavedViewDefinitionState
{
    Supported, UnknownDefinitionVersion, InvalidDefinition, MissingOrWrongKindReferences, ReferenceValidationFailed
}
public enum SavedViewReferenceInspectionStatus
{
    Ready,
    NotFound,
    VersionConflict,
    Blocked
}
public enum SavedViewReferenceKind { Author, Series, Tag }
public sealed record SavedViewReference(
    SavedViewReferenceKind Kind,
    Guid Id);
public enum SavedViewWriteStatus { Saved, NotFound, VersionConflict }
public enum SavedViewReferenceRepairWriteStatus
{
    Saved,
    NotFound,
    VersionConflict,
    ReferenceChanged
}
public enum SavedViewCommandStatus { Saved, Blocked, NotFound, VersionConflict }
public enum SavedViewApplyStatus { Ready, Blocked, NotFound, VersionConflict }

public static class SavedViewIssueCode
{
    public const string InvalidName = "saved_view.invalid_name";
    public const string InvalidIdentity = "saved_view.invalid_identity";
    public const string UnknownDefinitionVersion = "saved_view.unknown_definition_version";
    public const string InvalidDefinition = "saved_view.invalid_definition";
    public const string ActiveOnly = "saved_view.active_only";
    public const string DefinitionTooLarge = "saved_view.definition_too_large";
    public const string MissingOrWrongKindReferences = "saved_view.missing_or_wrong_kind_references";
    public const string ReferenceValidationFailed = "saved_view.reference_validation_failed";
    public const string ReferenceNotInvalid = "saved_view.reference_not_invalid";
    public const string ReferenceStateChanged = "saved_view.reference_state_changed";
    public const string StoreFailed = "saved_view.store_failed";
    public const string NotFound = "saved_view.not_found";
    public const string VersionConflict = "saved_view.version_conflict";
}

/// <summary>Reference details identify only a concrete current-Host validation failure.</summary>
public sealed record SavedViewIssue(
    string Code,
    string? DependencyCode = null,
    SavedViewReferenceKind? ReferenceKind = null,
    Guid? ReferenceId = null);
/// <summary>Presentation only. ResolveForApply must re-read the row/revision and validate all references again.</summary>
public sealed record SavedViewSummary(SavedLibraryView View, SavedViewDefinitionState DefinitionState,
    IReadOnlyList<SavedViewIssue> Issues);
public sealed record SavedViewWriteResult(SavedViewWriteStatus Status, SavedLibraryView? View);
public sealed record SavedViewReferenceRepairWriteResult(
    SavedViewReferenceRepairWriteStatus Status,
    SavedLibraryView? View);
public sealed record SavedViewCommandResult(SavedViewCommandStatus Status, SavedLibraryView? View,
    IReadOnlyList<SavedViewIssue> Issues);
public sealed record SavedViewApplyResult(SavedViewApplyStatus Status, SavedLibraryView? View, LibraryQuery? Query,
    IReadOnlyList<SavedViewIssue> Issues);
public sealed record SavedViewDefinitionResult(SavedViewDefinitionState State, LibraryQuery? Query,
    IReadOnlyList<SavedViewIssue> Issues);
public sealed record SavedViewReferenceInspectionResult(
    SavedViewReferenceInspectionStatus Status,
    SavedLibraryView? View,
    IReadOnlyList<SavedViewIssue> Issues);

/// <summary>
/// Immutable-current-Host persistence. No path/SpaceId argument or global
/// current-space lookup. Create mints a fresh ID/revision 1. Updates/rename use
/// exact row CAS and increment once; delete is CAS too. Rename changes no raw
/// definition bytes, even when the schema is unsupported. Missing and conflict
/// are distinct. Store failures must not appear as successful empty lists.
/// </summary>
public interface ISavedViewStore
{
    Task<IReadOnlyList<SavedLibraryView>> ListAsync(CancellationToken cancellationToken);
    Task<SavedLibraryView?> FindAsync(Guid id, CancellationToken cancellationToken);
    Task<SavedLibraryView> CreateAsync(string name, int definitionVersion, string definitionJson, CancellationToken cancellationToken);
    Task<SavedViewWriteResult> TryUpdateDefinitionAsync(Guid id, long expectedVersion, int definitionVersion,
        string definitionJson, CancellationToken cancellationToken);
    Task<SavedViewWriteResult> TryRenameAsync(Guid id, long expectedVersion, string name, CancellationToken cancellationToken);
    Task<SavedViewWriteResult> TryDeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);
    Task<SavedViewReferenceRepairWriteResult>
        TryRemoveInvalidReferenceAsync(
            Guid id,
            long expectedVersion,
            int expectedDefinitionVersion,
            string expectedDefinitionJson,
            SavedViewReference removed,
            int definitionVersion,
            string definitionJson,
            IReadOnlyList<SavedViewReference> remainingReferences,
            CancellationToken cancellationToken);
    Task<SavedViewReferenceRepairWriteResult>
        TryRemoveInvalidReferencesAsync(
            Guid id,
            long expectedVersion,
            int expectedDefinitionVersion,
            string expectedDefinitionJson,
            IReadOnlyList<SavedViewReference> expectedReferences,
            IReadOnlyList<SavedViewReference> invalidReferences,
            int definitionVersion,
            string definitionJson,
            IReadOnlyList<SavedViewReference> remainingReferences,
            CancellationToken cancellationToken);
}

public interface ISavedViewService
{
    Task<IReadOnlyList<SavedViewSummary>> ListAsync(CancellationToken cancellationToken);
    Task<SavedViewCommandResult> CreateAsync(string name, LibraryQuery query, CancellationToken cancellationToken);
    Task<SavedViewCommandResult> UpdateAsync(Guid id, long expectedVersion, LibraryQuery query, CancellationToken cancellationToken);
    Task<SavedViewCommandResult> RenameAsync(Guid id, long expectedVersion, string name, CancellationToken cancellationToken);
    Task<SavedViewCommandResult> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);
    Task<SavedViewCommandResult> RemoveInvalidReferenceAsync(
        Guid id,
        long expectedVersion,
        SavedViewReference reference,
        CancellationToken cancellationToken);
    Task<SavedViewCommandResult> RemoveInvalidReferencesAsync(
        Guid id,
        long expectedVersion,
        IReadOnlyList<SavedViewReference> references,
        CancellationToken cancellationToken);
    Task<SavedViewReferenceInspectionResult> InspectInvalidReferencesAsync(
        Guid id,
        long expectedVersion,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads the current row, checks revision and validates the exact query and
    /// taxonomy references now. Only Ready supplies a Query. The existing
    /// LibraryViewModel query/selection/metadata write gate applies it; this
    /// service neither caches asset IDs nor executes a second Library reader.
    /// </summary>
    Task<SavedViewApplyResult> ResolveForApplyAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);
}

public sealed class SavedViewServiceException(string code, Exception primaryFailure) : InvalidOperationException(code, primaryFailure)
{
    public string Code { get; } = code;
    public Exception PrimaryFailure => InnerException!;
}
