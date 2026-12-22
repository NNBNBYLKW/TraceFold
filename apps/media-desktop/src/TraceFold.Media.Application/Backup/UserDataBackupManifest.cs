using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public sealed record UserDataBackupDatabaseManifest(
    string RelativePath,
    long ByteLength,
    string Sha256,
    string[] TableNames,
    string[] AppliedMigrations);

public sealed record UserDataBackupRootMapping(
    string RootKey,
    string? NormalizedPath,
    string State,
    bool OriginalsIncluded);

public sealed record UserDataBackupOriginalMember(
    string RootKey,
    string RelativePath,
    string? Version,
    long ByteLength,
    string Sha256);

public sealed record UserDataBackupCheckResult(
    string Name,
    bool Passed,
    string Details);

public sealed record UserDataBackupTaskStateSummary(
    string Area,
    string State,
    long Count);

public sealed record UserDataBackupManifest(
    string Schema,
    int SchemaVersion,
    Guid BackupId,
    string Completeness,
    bool OriginalsIncluded,
    DateTimeOffset CreatedAtUtc,
    string ToolVersion,
    string ProductVersion,
    string SourceSpaceState,
    string? SourceSpaceId,
    UserDataBackupDatabaseManifest Database,
    UserDataBackupRootMapping[] RootMappings,
    UserDataBackupOriginalMember[] Originals,
    string[] ExcludedScopes,
    UserDataBackupTaskStateSummary[] TaskStateSummary,
    UserDataBackupCheckResult IntegrityCheck,
    UserDataBackupCheckResult ForeignKeyCheck,
    UserDataBackupUiPreferencesManifest? UiPreferences = null,
    UserDataBackupOriginalIssue[]? OriginalIssues = null,
    UserDataBackupDurableMember[]? DurableMembers = null);

public static class UserDataBackupManifestJson
{
    public const int MaximumSerializedBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static byte[] Serialize(UserDataBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.SerializeToUtf8Bytes(manifest, SerializerOptions);
    }

    public static UserDataBackupManifest Deserialize(ReadOnlyMemory<byte> json) =>
        JsonSerializer.Deserialize<UserDataBackupManifest>(
            json.Span,
            SerializerOptions)
        ?? throw new JsonException("The backup manifest is empty.");

    public static void EnsureInspectable(ReadOnlySpan<byte> manifestBytes)
    {
        if (manifestBytes.Length > MaximumSerializedBytes)
        {
            throw new UserDataBackupException(
                "backup.manifest_too_large",
                "The backup manifest exceeds the inspection size limit.");
        }
    }
}

public static class UserDataBackupManifestValidator
{
    public static IReadOnlyList<string> Validate(
        UserDataBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var errors = new List<string>();
        UserDataBackupRootMapping[] roots = manifest.RootMappings ?? [];
        UserDataBackupOriginalMember[] originals = manifest.Originals ?? [];
        UserDataBackupOriginalIssue[] originalIssues =
            manifest.OriginalIssues ?? [];
        UserDataBackupTaskStateSummary[] taskSummary =
            manifest.TaskStateSummary ?? [];
        UserDataBackupDurableMember[] durableMembers =
            manifest.DurableMembers ?? [];
        if (manifest.RootMappings is null)
        {
            errors.Add("manifest.roots_collection");
        }

        if (manifest.Originals is null)
        {
            errors.Add("manifest.originals_collection");
        }

        if (!manifest.OriginalsIncluded && originalIssues.Length != 0)
        {
            errors.Add("manifest.original_issues_without_originals");
        }

        if ((manifest.Completeness is
                UserDataBackupCompleteness.CompletePersistentMetadata
                or UserDataBackupCompleteness.PartialPersistentMetadata
                or UserDataBackupCompleteness.CompleteWithOriginals)
            && originalIssues.Length != 0)
        {
            errors.Add("manifest.original_issues_incomplete_completeness");
        }

        if (manifest.ExcludedScopes is null
            || manifest.ExcludedScopes.Any(string.IsNullOrWhiteSpace)
            || manifest.ExcludedScopes
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != manifest.ExcludedScopes.Length)
        {
            errors.Add("manifest.excluded_scopes");
        }

        if (manifest.TaskStateSummary is null)
        {
            errors.Add("manifest.task_summary_collection");
        }

        if (!StringComparer.Ordinal.Equals(manifest.Schema, UserDataBackupSchema.Name))
        {
            errors.Add("manifest.schema");
        }

        if (manifest.SchemaVersion is not
            (UserDataBackupSchema.LegacyVersion
                or UserDataBackupSchema.Version))
        {
            errors.Add("manifest.schema_version");
        }

        if (manifest.BackupId == Guid.Empty)
        {
            errors.Add("manifest.backup_id");
        }

        bool knownCompleteness =
            manifest.Completeness is
                UserDataBackupCompleteness.CompletePersistentMetadata
                or UserDataBackupCompleteness.PartialPersistentMetadata
                or UserDataBackupCompleteness.CompleteWithOriginals
                or UserDataBackupCompleteness.PartialWithOriginals;
        if (!knownCompleteness)
        {
            errors.Add("manifest.completeness");
        }

        if (manifest.Completeness == UserDataBackupCompleteness.CompletePersistentMetadata
            && (manifest.OriginalsIncluded || originals.Length != 0))
        {
            errors.Add("manifest.metadata_only_originals");
        }

        if (manifest.Completeness == UserDataBackupCompleteness.PartialPersistentMetadata
            && (manifest.OriginalsIncluded || originals.Length != 0))
        {
            errors.Add("manifest.partial_metadata_originals");
        }

        if (manifest.Completeness is
                UserDataBackupCompleteness.CompleteWithOriginals
                or UserDataBackupCompleteness.PartialWithOriginals
            && !manifest.OriginalsIncluded)
        {
            errors.Add("manifest.originals_flag");
        }

        if (manifest.Completeness
                == UserDataBackupCompleteness.CompleteWithOriginals
            && originals.Length == 0)
        {
            errors.Add("manifest.originals_required");
        }

        if (manifest.CreatedAtUtc == default)
        {
            errors.Add("manifest.created_at");
        }

        RequireNotBlank(manifest.ToolVersion, "manifest.tool_version", errors);
        RequireNotBlank(manifest.ProductVersion, "manifest.product_version", errors);

        if (StringComparer.Ordinal.Equals(
                manifest.SourceSpaceState,
                "legacy-unassigned"))
        {
            if (manifest.SourceSpaceId is not null)
            {
                errors.Add("manifest.legacy_space_id");
            }
        }
        else if (StringComparer.Ordinal.Equals(
                     manifest.SourceSpaceState,
                     "assigned"))
        {
            if (!Guid.TryParse(manifest.SourceSpaceId, out Guid spaceId)
                || spaceId == Guid.Empty)
            {
                errors.Add("manifest.space_id");
            }
        }
        else
        {
            errors.Add("manifest.space_state");
        }

        if (manifest.Database is null)
        {
            errors.Add("manifest.database");
        }
        else
        {
            ValidateDatabase(manifest, errors);
        }

        ValidateRoots(roots, manifest.SchemaVersion, errors);
        ValidateOriginals(originals, errors);
        ValidateOriginalIssues(originalIssues, errors);
        ValidateDurableMembers(manifest, durableMembers, errors);
        ValidateChecks(manifest, errors);
        ValidateSchemaSpecificCoverage(manifest, errors);

        foreach (UserDataBackupTaskStateSummary summary in taskSummary)
        {
            if (summary is null
                || string.IsNullOrWhiteSpace(summary.Area)
                || string.IsNullOrWhiteSpace(summary.State)
                || summary.Count < 0)
            {
                errors.Add("manifest.task_summary");
                break;
            }
        }

        return errors;
    }

    private static void ValidateDatabase(
        UserDataBackupManifest manifest,
        ICollection<string> errors)
    {
        UserDataBackupDatabaseManifest database = manifest.Database;
        string[] tableNames = database.TableNames ?? [];
        string[] appliedMigrations = database.AppliedMigrations ?? [];

        string expectedPath =
            manifest.SchemaVersion == UserDataBackupSchema.Version
            && StringComparer.Ordinal.Equals(
                manifest.SourceSpaceState,
                "assigned")
                ? SpaceDescriptorContract.DatabaseRelativePath
                : "database/media-desktop.db";
        if (!StringComparer.Ordinal.Equals(
                database.RelativePath,
                expectedPath))
        {
            errors.Add("manifest.database_path");
        }

        if (database.ByteLength <= 0 || !IsSha256(database.Sha256))
        {
            errors.Add("manifest.database_identity");
        }

        if (database.TableNames is null
            || tableNames.Any(string.IsNullOrWhiteSpace)
            || tableNames.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != tableNames.Length)
        {
            errors.Add("manifest.database_tables");
        }

        if (database.AppliedMigrations is null
            || appliedMigrations.Any(string.IsNullOrWhiteSpace)
            || appliedMigrations
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != appliedMigrations.Length)
        {
            errors.Add("manifest.database_migrations");
        }
    }

    private static void ValidateDurableMembers(
        UserDataBackupManifest manifest,
        UserDataBackupDurableMember[] members,
        ICollection<string> errors)
    {
        if (manifest.SchemaVersion != UserDataBackupSchema.Version)
        {
            if (manifest.DurableMembers is not null && members.Length != 0)
            {
                errors.Add("manifest.legacy_durable_members");
            }

            return;
        }

        if (manifest.DurableMembers is null)
        {
            errors.Add("manifest.durable_members_collection");
            return;
        }

        var roles = new HashSet<string>(StringComparer.Ordinal);
        var storedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restorePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (UserDataBackupDurableMember member in members)
        {
            if (member is null
                || member.Role is not
                    (UserDataBackupDurableRole.UiPreferences
                        or UserDataBackupDurableRole.SpaceDescriptor)
                || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(
                    member.StoredRelativePath)
                || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(
                    member.RestoreRelativePath)
                || member.ByteLength < 0
                || !IsSha256(member.Sha256))
            {
                errors.Add("manifest.durable_member");
                continue;
            }

            if (!roles.Add(member.Role)
                || !storedPaths.Add(member.StoredRelativePath)
                || !restorePaths.Add(member.RestoreRelativePath))
            {
                errors.Add("manifest.durable_member_duplicate");
            }

            bool expectedPaths = member.Role switch
            {
                UserDataBackupDurableRole.UiPreferences =>
                    StringComparer.Ordinal.Equals(
                        member.StoredRelativePath,
                        UserDataBackupDurableStoredPath.UiPreferences)
                    && StringComparer.Ordinal.Equals(
                        member.RestoreRelativePath,
                        UserDataBackupDurableRestorePath.UiPreferences),
                UserDataBackupDurableRole.SpaceDescriptor =>
                    StringComparer.Ordinal.Equals(
                        member.StoredRelativePath,
                        UserDataBackupDurableStoredPath.SpaceDescriptor)
                    && StringComparer.Ordinal.Equals(
                        member.RestoreRelativePath,
                        UserDataBackupDurableRestorePath.SpaceDescriptor),
                _ => false
            };
            if (!expectedPaths)
            {
                errors.Add("manifest.durable_member_path");
            }
        }

        UserDataBackupDurableMember? uiPreferences = members
            .OfType<UserDataBackupDurableMember>()
            .FirstOrDefault(member =>
                member.Role == UserDataBackupDurableRole.UiPreferences);
        if (manifest.UiPreferences is null)
        {
            errors.Add("manifest.durable_ui_preferences");
        }
        else if (manifest.UiPreferences.State
                 == UserDataBackupUiPreferencesState.Included)
        {
            if (uiPreferences is null
                || uiPreferences.ByteLength
                    != manifest.UiPreferences.ByteLength
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    uiPreferences.Sha256,
                    manifest.UiPreferences.Sha256))
            {
                errors.Add("manifest.durable_ui_preferences");
            }
        }
        else if (uiPreferences is not null)
        {
            errors.Add("manifest.durable_ui_preferences");
        }

        UserDataBackupDurableMember? descriptor = members
            .OfType<UserDataBackupDurableMember>()
            .FirstOrDefault(member =>
                member.Role == UserDataBackupDurableRole.SpaceDescriptor);
        if (StringComparer.Ordinal.Equals(
                manifest.SourceSpaceState,
                "assigned"))
        {
            if (descriptor is null)
            {
                errors.Add("manifest.durable_space_descriptor");
            }
        }
        else if (descriptor is not null)
        {
            errors.Add("manifest.durable_space_descriptor");
        }
    }

    private static void ValidateRoots(
        UserDataBackupRootMapping[] roots,
        int schemaVersion,
        ICollection<string> errors)
    {
        if (roots.Length == 0)
        {
            errors.Add("manifest.roots");
            return;
        }

        var rootKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (UserDataBackupRootMapping root in roots)
        {
            if (root is null)
            {
                errors.Add("manifest.root_member");
                continue;
            }

            if (!UserDataBackupOwnedPathPolicy.IsSafeRootKey(root.RootKey))
            {
                errors.Add("manifest.root_key");
            }

            if (!rootKeys.Add(root.RootKey))
            {
                errors.Add("manifest.root_duplicate");
            }

            if (root.NormalizedPath is not null
                && !Path.IsPathFullyQualified(root.NormalizedPath))
            {
                errors.Add("manifest.root_path");
            }

            if (root.NormalizedPath is null
                && root.State is not
                    (UserDataBackupRootState.NotConfigured
                        or UserDataBackupRootState.Unknown))
            {
                errors.Add("manifest.root_path_state");
            }

            if (root.NormalizedPath is not null
                && root.State == UserDataBackupRootState.NotConfigured)
            {
                errors.Add("manifest.root_path_state");
            }

            if (root.State == UserDataBackupRootState.NotConfigured
                && schemaVersion == UserDataBackupSchema.LegacyVersion)
            {
                errors.Add("manifest.root_path_state");
            }

            bool knownState =
                root.State is
                    UserDataBackupRootState.Available
                    or UserDataBackupRootState.Missing
                    or UserDataBackupRootState.Unreadable
                    or UserDataBackupRootState.ReparsePoint
                    or UserDataBackupRootState.Unknown
                    or UserDataBackupRootState.NotConfigured;
            if (!knownState)
            {
                errors.Add("manifest.root_state");
            }
        }
    }

    private static void ValidateOriginals(
        UserDataBackupOriginalMember[] originals,
        ICollection<string> errors)
    {
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (UserDataBackupOriginalMember original in originals)
        {
            if (original is null)
            {
                errors.Add("manifest.original_member");
                continue;
            }

            if (!UserDataBackupOwnedPathPolicy.IsSafeRootKey(original.RootKey)
                || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(
                    original.RelativePath)
                || original.ByteLength < 0
                || !IsSha256(original.Sha256))
            {
                errors.Add("manifest.original_member");
            }

            string identity = $"{original.RootKey}\u001f{original.RelativePath}";
            if (!identities.Add(identity))
            {
                errors.Add("manifest.original_duplicate");
            }
        }
    }

    private static void ValidateOriginalIssues(
        UserDataBackupOriginalIssue[] issues,
        ICollection<string> errors)
    {
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (UserDataBackupOriginalIssue issue in issues)
        {
            if (issue is null
                || !UserDataBackupOwnedPathPolicy.IsSafeRootKey(issue.RootKey)
                || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(
                    issue.RelativePath)
                || string.IsNullOrWhiteSpace(issue.Code)
                || string.IsNullOrWhiteSpace(issue.Details))
            {
                errors.Add("manifest.original_issue");
                continue;
            }

            string identity =
                $"{issue.RootKey}\u001f{issue.RelativePath}\u001f{issue.Code}";
            if (!identities.Add(identity))
            {
                errors.Add("manifest.original_issue_duplicate");
            }
        }
    }

    private static void ValidateChecks(
        UserDataBackupManifest manifest,
        ICollection<string> errors)
    {
        if (manifest.IntegrityCheck is null
            || !StringComparer.Ordinal.Equals(
                manifest.IntegrityCheck.Name,
                "integrity_check")
            || !manifest.IntegrityCheck.Passed)
        {
            errors.Add("manifest.integrity_check");
        }

        if (manifest.ForeignKeyCheck is null
            || !StringComparer.Ordinal.Equals(
                manifest.ForeignKeyCheck.Name,
                "foreign_key_check")
            || !manifest.ForeignKeyCheck.Passed)
        {
            errors.Add("manifest.foreign_key_check");
        }
    }

    private static void ValidateSchemaSpecificCoverage(
        UserDataBackupManifest manifest,
        ICollection<string> errors)
    {
        if (manifest.SchemaVersion == UserDataBackupSchema.LegacyVersion)
        {
            if (manifest.UiPreferences is not null)
            {
                errors.Add("manifest.legacy_ui_preferences");
            }

            if (manifest.Completeness
                == UserDataBackupCompleteness.PartialPersistentMetadata)
            {
                errors.Add("manifest.legacy_partial_metadata");
            }

            return;
        }

        if (manifest.UiPreferences is null)
        {
            errors.Add("manifest.ui_preferences");
            return;
        }

        UserDataBackupUiPreferencesManifest preferences =
            manifest.UiPreferences;
        if (!StringComparer.Ordinal.Equals(
                preferences.RelativePath,
                UserDataBackupUiPreferencesStoredPath.RelativePath))
        {
            errors.Add("manifest.ui_preferences_path");
        }

        bool validState = preferences.State is
            UserDataBackupUiPreferencesState.Missing
            or UserDataBackupUiPreferencesState.Included
            or UserDataBackupUiPreferencesState.Unreadable
            or UserDataBackupUiPreferencesState.Oversized;
        if (!validState)
        {
            errors.Add("manifest.ui_preferences_state");
        }

        bool validValidity = preferences.Validity is
            UserDataBackupUiPreferencesValidity.Defaults
            or UserDataBackupUiPreferencesValidity.Valid
            or UserDataBackupUiPreferencesValidity.Invalid
            or UserDataBackupUiPreferencesValidity.Unsupported
            or UserDataBackupUiPreferencesValidity.Unknown;
        if (!validValidity)
        {
            errors.Add("manifest.ui_preferences_validity");
        }

        if (preferences.State == UserDataBackupUiPreferencesState.Missing)
        {
            if (preferences.Validity
                    != UserDataBackupUiPreferencesValidity.Defaults
                || preferences.ByteLength is not null
                || preferences.Sha256 is not null)
            {
                errors.Add("manifest.ui_preferences_missing");
            }
        }
        else if (preferences.State
                 == UserDataBackupUiPreferencesState.Included)
        {
            if (preferences.Validity is not
                    (UserDataBackupUiPreferencesValidity.Valid
                        or UserDataBackupUiPreferencesValidity.Invalid
                        or UserDataBackupUiPreferencesValidity.Unsupported)
                || preferences.ByteLength is null
                || preferences.ByteLength < 0
                || !IsSha256(preferences.Sha256))
            {
                errors.Add("manifest.ui_preferences_included");
            }
        }
        else if (preferences.Validity
                     != UserDataBackupUiPreferencesValidity.Unknown
                 || preferences.ByteLength is not null
                 || preferences.Sha256 is not null)
        {
            errors.Add("manifest.ui_preferences_unavailable");
        }

        if ((preferences.State is
                    UserDataBackupUiPreferencesState.Unreadable
                    or UserDataBackupUiPreferencesState.Oversized)
            && !(
                (manifest.Completeness
                        == UserDataBackupCompleteness.PartialPersistentMetadata
                    && !manifest.OriginalsIncluded)
                || (manifest.Completeness
                        == UserDataBackupCompleteness.PartialWithOriginals
                    && manifest.OriginalsIncluded)))
        {
            errors.Add("manifest.ui_preferences_partial");
        }
    }

    private static void RequireNotBlank(
        string value,
        string error,
        ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(error);
        }
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
