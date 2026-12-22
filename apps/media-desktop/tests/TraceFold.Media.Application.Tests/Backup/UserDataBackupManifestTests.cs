using System.Text;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Backup;

public sealed class UserDataBackupManifestTests
{
    [Fact]
    public void Metadata_only_manifest_is_complete_and_preserves_legacy_unknown_identity()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null);

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Empty(errors);
        Assert.Equal("legacy-unassigned", manifest.SourceSpaceState);
        Assert.Null(manifest.SourceSpaceId);
        Assert.False(manifest.OriginalsIncluded);
    }

    [Fact]
    public void Legacy_state_rejects_a_fabricated_space_id()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: Guid.NewGuid().ToString("D"))
            with
            {
                SourceSpaceState = "legacy-unassigned"
            };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.legacy_space_id", errors);
    }

    [Fact]
    public void Originals_manifest_distinguishes_complete_and_partial_guarantees()
    {
        UserDataBackupOriginalMember member = new(
            "library",
            "asset.jpg",
            "v1",
            3,
            new string('A', 64));
        UserDataBackupManifest complete = CreateManifest(
            UserDataBackupCompleteness.CompleteWithOriginals,
            originalsIncluded: true,
            originals: [member],
            sourceSpaceId: Guid.NewGuid().ToString("D"));
        UserDataBackupManifest partial = complete with
        {
            Completeness = UserDataBackupCompleteness.PartialWithOriginals
        };

        Assert.Empty(UserDataBackupManifestValidator.Validate(complete));
        Assert.Empty(UserDataBackupManifestValidator.Validate(partial));
        Assert.NotEqual(complete.Completeness, partial.Completeness);
    }

    [Fact]
    public void Manifest_json_round_trips_without_casting_unknown_legacy_identity()
    {
        UserDataBackupManifest original = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null);

        byte[] json = UserDataBackupManifestJson.Serialize(original);
        UserDataBackupManifest restored =
            UserDataBackupManifestJson.Deserialize(json);

        Assert.Equal(
            UserDataBackupSchema.Name,
            restored.Schema);
        Assert.Null(restored.SourceSpaceId);
        Assert.Equal(
            original.Database.Sha256,
            restored.Database.Sha256);
        Assert.DoesNotContain(
            "00000000-0000-0000-0000-000000000000",
            Encoding.UTF8.GetString(json));
    }

    [Fact]
    public void Missing_database_catalog_arrays_are_rejected_without_throwing()
    {
        UserDataBackupManifest original = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null);
        UserDataBackupManifest manifest = original with
        {
            Database = original.Database with
            {
                TableNames = null!,
                AppliedMigrations = null!
            }
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.database_tables", errors);
        Assert.Contains("manifest.database_migrations", errors);
    }

    [Fact]
    public void Missing_required_collections_are_rejected_without_throwing()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            RootMappings = null!,
            Originals = null!,
            ExcludedScopes = null!,
            TaskStateSummary = null!
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.roots_collection", errors);
        Assert.Contains("manifest.originals_collection", errors);
        Assert.Contains("manifest.excluded_scopes", errors);
        Assert.Contains("manifest.task_summary_collection", errors);
    }

    [Theory]
    [InlineData(UserDataBackupRootState.NotConfigured, true)]
    [InlineData(UserDataBackupRootState.Unknown, true)]
    [InlineData(UserDataBackupRootState.Missing, false)]
    [InlineData(UserDataBackupRootState.Available, false)]
    public void Null_root_path_requires_explicit_state(
        string state,
        bool accepted)
    {
        UserDataBackupManifest original = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null);
        UserDataBackupManifest manifest = original with
        {
            RootMappings =
            [
                original.RootMappings[0] with
                {
                    NormalizedPath = null,
                    State = state
                }
            ]
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Equal(accepted, errors.Count == 0);
        if (!accepted)
        {
            Assert.Contains("manifest.root_path_state", errors);
        }
    }

    [Fact]
    public void Configured_root_state_requires_a_normalized_path()
    {
        UserDataBackupManifest original = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null);
        UserDataBackupManifest manifest = original with
        {
            RootMappings =
            [
                original.RootMappings[0] with
                {
                    State = UserDataBackupRootState.NotConfigured
                }
            ]
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.root_path_state", errors);
    }

    [Fact]
    public void Legacy_schema_rejects_the_not_configured_wire_state()
    {
        UserDataBackupManifest original = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null);
        UserDataBackupManifest manifest = original with
        {
            SchemaVersion = UserDataBackupSchema.LegacyVersion,
            UiPreferences = null,
            RootMappings =
            [
                original.RootMappings[0] with
                {
                    NormalizedPath = null,
                    State = UserDataBackupRootState.NotConfigured
                }
            ]
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.root_path_state", errors);
    }

    [Fact]
    public void Assigned_v3_requires_a_space_descriptor_and_space_database()
    {
        Guid spaceId = Guid.NewGuid();
        UserDataBackupManifest valid = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: spaceId.ToString("D")) with
        {
            Database = new UserDataBackupDatabaseManifest(
                "database/space.db",
                1024,
                new string('A', 64),
                ["__EFMigrationsHistory"],
                ["20260821121109_InitialDesktopSettings"]),
            DurableMembers =
            [
                new UserDataBackupDurableMember(
                    UserDataBackupDurableRole.SpaceDescriptor,
                    UserDataBackupDurableStoredPath.SpaceDescriptor,
                    UserDataBackupDurableRestorePath.SpaceDescriptor,
                    128,
                    new string('B', 64))
            ]
        };

        Assert.Empty(UserDataBackupManifestValidator.Validate(valid));
        UserDataBackupManifest missingDescriptor = valid with
        {
            DurableMembers = []
        };
        Assert.Contains(
            "manifest.durable_space_descriptor",
            UserDataBackupManifestValidator.Validate(missingDescriptor));
        UserDataBackupManifest legacyDatabasePath = valid with
        {
            Database = valid.Database with
            {
                RelativePath = "database/media-desktop.db"
            }
        };
        Assert.Contains(
            "manifest.database_path",
            UserDataBackupManifestValidator.Validate(legacyDatabasePath));
    }

    [Fact]
    public void Durable_member_null_element_is_reported_without_throwing()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            DurableMembers = [null!]
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.durable_member", errors);
        Assert.DoesNotContain("manifest.durable_member_duplicate", errors);
    }

    [Fact]
    public void Legacy_v3_rejects_a_space_descriptor_member()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            DurableMembers =
            [
                new UserDataBackupDurableMember(
                    UserDataBackupDurableRole.SpaceDescriptor,
                    UserDataBackupDurableStoredPath.SpaceDescriptor,
                    UserDataBackupDurableRestorePath.SpaceDescriptor,
                    128,
                    new string('B', 64))
            ]
        };

        Assert.Contains(
            "manifest.durable_space_descriptor",
            UserDataBackupManifestValidator.Validate(manifest));
    }

    [Fact]
    public void Null_hashes_are_rejected_without_defaulting_to_valid()
    {
        UserDataBackupManifest original = CreateManifest(
            UserDataBackupCompleteness.CompleteWithOriginals,
            originalsIncluded: true,
            originals:
            [
                new UserDataBackupOriginalMember(
                    "library",
                    "asset.jpg",
                    "v1",
                    3,
                    new string('A', 64))
            ],
            sourceSpaceId: null);
        UserDataBackupManifest manifest = original with
        {
            Database = original.Database with
            {
                Sha256 = null!
            },
            Originals =
            [
                original.Originals[0] with
                {
                    Sha256 = null!
                }
            ]
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.database_identity", errors);
        Assert.Contains("manifest.original_member", errors);
    }

    [Fact]
    public void Complete_with_originals_requires_at_least_one_member()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompleteWithOriginals,
            originalsIncluded: true,
            originals: [],
            sourceSpaceId: null);

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.originals_required", errors);
    }

    [Fact]
    public void Partial_with_originals_allows_no_copied_members()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.PartialWithOriginals,
            originalsIncluded: true,
            originals: [],
            sourceSpaceId: null);

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Empty(errors);
    }

    [Fact]
    public void Partial_originals_persist_issue_details_but_complete_does_not()
    {
        UserDataBackupOriginalMember member = new(
            "library",
            "present.jpg",
            "v1",
            3,
            new string('A', 64));
        UserDataBackupOriginalIssue issue = new(
            "library",
            "missing.jpg",
            "backup.original_missing",
            "The selected original is not a regular file.");
        UserDataBackupManifest partial = CreateManifest(
            UserDataBackupCompleteness.PartialWithOriginals,
            originalsIncluded: true,
            originals: [member],
            sourceSpaceId: null) with
        {
            OriginalIssues = [issue]
        };

        Assert.Empty(UserDataBackupManifestValidator.Validate(partial));

        UserDataBackupManifest falselyComplete = partial with
        {
            Completeness = UserDataBackupCompleteness.CompleteWithOriginals
        };
        Assert.Contains(
            "manifest.original_issues_incomplete_completeness",
            UserDataBackupManifestValidator.Validate(falselyComplete));
    }

    [Fact]
    public void Version_three_requires_ui_preferences_coverage()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            UiPreferences = null
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.ui_preferences", errors);
    }

    [Fact]
    public void Version_two_retains_explicit_legacy_coverage()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            SchemaVersion = UserDataBackupSchema.LegacyVersion,
            UiPreferences = null
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Empty(errors);
    }

    [Fact]
    public void Unavailable_ui_preferences_require_partial_metadata()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            UiPreferences = UnavailableUiPreferences(
                UserDataBackupUiPreferencesState.Unreadable,
                "ui_preferences.unreadable")
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Contains("manifest.ui_preferences_partial", errors);
    }

    [Theory]
    [InlineData(
        UserDataBackupUiPreferencesState.Unreadable,
        "ui_preferences.unreadable")]
    [InlineData(
        UserDataBackupUiPreferencesState.Oversized,
        "ui_preferences.too_large")]
    public void Unavailable_preferences_follow_the_partial_originals_mode(
        string state,
        string errorCode)
    {
        UserDataBackupUiPreferencesManifest unavailable =
            UnavailableUiPreferences(state, errorCode);
        UserDataBackupOriginalMember member = new(
            "library",
            "present.jpg",
            "v1",
            3,
            new string('A', 64));
        UserDataBackupManifest metadataOnly = CreateManifest(
            UserDataBackupCompleteness.PartialPersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            UiPreferences = unavailable
        };
        UserDataBackupManifest withOriginals = CreateManifest(
            UserDataBackupCompleteness.PartialWithOriginals,
            originalsIncluded: true,
            originals: [member],
            sourceSpaceId: null) with
        {
            UiPreferences = unavailable
        };
        UserDataBackupManifest falselyComplete = withOriginals with
        {
            Completeness = UserDataBackupCompleteness.CompleteWithOriginals
        };

        Assert.Empty(UserDataBackupManifestValidator.Validate(metadataOnly));
        Assert.Empty(UserDataBackupManifestValidator.Validate(withOriginals));
        Assert.Contains(
            "manifest.ui_preferences_partial",
            UserDataBackupManifestValidator.Validate(falselyComplete));
    }

    [Fact]
    public void Unsupported_ui_preferences_schema_remains_complete_byte_coverage()
    {
        UserDataBackupManifest manifest = CreateManifest(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            originalsIncluded: false,
            originals: [],
            sourceSpaceId: null) with
        {
            UiPreferences = new UserDataBackupUiPreferencesManifest(
                UserDataBackupUiPreferencesStoredPath.RelativePath,
                UserDataBackupUiPreferencesState.Included,
                UserDataBackupUiPreferencesValidity.Unsupported,
                ByteLength: 64,
                Sha256: new string('B', 64),
                ErrorCode: "ui_preferences.unsupported_schema"),
            DurableMembers =
            [
                new UserDataBackupDurableMember(
                    UserDataBackupDurableRole.UiPreferences,
                    UserDataBackupDurableStoredPath.UiPreferences,
                    UserDataBackupDurableRestorePath.UiPreferences,
                    64,
                    new string('B', 64))
            ]
        };

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(manifest);

        Assert.Empty(errors);
        Assert.Equal(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            manifest.Completeness);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Unsupported,
            manifest.UiPreferences.Validity);
    }

    [Fact]
    public void Manifest_size_guard_matches_the_inspection_limit()
    {
        byte[] maximum = new byte[
            UserDataBackupManifestJson.MaximumSerializedBytes];
        byte[] overLimit = new byte[
            UserDataBackupManifestJson.MaximumSerializedBytes + 1];

        UserDataBackupManifestJson.EnsureInspectable(maximum);
        UserDataBackupException exception =
            Assert.Throws<UserDataBackupException>(() =>
                UserDataBackupManifestJson.EnsureInspectable(overLimit));

        Assert.Equal("backup.manifest_too_large", exception.Code);
    }

    private static UserDataBackupManifest CreateManifest(
        string completeness,
        bool originalsIncluded,
        UserDataBackupOriginalMember[] originals,
        string? sourceSpaceId) =>
        new(
            UserDataBackupSchema.Name,
            UserDataBackupSchema.Version,
            Guid.NewGuid(),
            completeness,
            originalsIncluded,
            DateTimeOffset.Parse("2026-10-25T00:00:00Z"),
            "test-tool",
            "test-product",
            sourceSpaceId is null ? "legacy-unassigned" : "assigned",
            sourceSpaceId,
            new UserDataBackupDatabaseManifest(
                sourceSpaceId is null
                    ? "database/media-desktop.db"
                    : SpaceDescriptorContract.DatabaseRelativePath,
                1024,
                new string('A', 64),
                ["__EFMigrationsHistory", "app_settings"],
                ["20260821121109_InitialDesktopSettings"]),
            [
                new UserDataBackupRootMapping(
                    "data",
                    @"C:\data",
                    UserDataBackupRootState.Available,
                    OriginalsIncluded: originalsIncluded),
                new UserDataBackupRootMapping(
                    "library",
                    @"C:\library",
                    UserDataBackupRootState.Available,
                    OriginalsIncluded: originalsIncluded)
            ],
            originals,
            ["originals", "credentials-and-secrets"],
            [],
            new UserDataBackupCheckResult("integrity_check", true, "ok"),
            new UserDataBackupCheckResult("foreign_key_check", true, "ok"),
            new UserDataBackupUiPreferencesManifest(
                UserDataBackupUiPreferencesStoredPath.RelativePath,
                UserDataBackupUiPreferencesState.Missing,
                UserDataBackupUiPreferencesValidity.Defaults,
                ByteLength: null,
                Sha256: null,
                ErrorCode: "ui_preferences.missing"),
            DurableMembers: sourceSpaceId is null
                ? []
                :
                [
                    new UserDataBackupDurableMember(
                        UserDataBackupDurableRole.SpaceDescriptor,
                        UserDataBackupDurableStoredPath.SpaceDescriptor,
                        UserDataBackupDurableRestorePath.SpaceDescriptor,
                        128,
                        new string('B', 64))
                ]);

    private static UserDataBackupUiPreferencesManifest UnavailableUiPreferences(
        string state,
        string errorCode) =>
        new(
            UserDataBackupUiPreferencesStoredPath.RelativePath,
            state,
            UserDataBackupUiPreferencesValidity.Unknown,
            ByteLength: null,
            Sha256: null,
            errorCode);
}
