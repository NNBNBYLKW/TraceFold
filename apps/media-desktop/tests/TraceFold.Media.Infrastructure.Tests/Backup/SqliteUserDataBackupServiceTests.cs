using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteUserDataBackupServiceTests
{
    [Fact]
    public async Task Backup_creates_complete_metadata_manifest_while_source_is_open()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string inbox = Path.Combine(root.Path, "inbox");
        string library = Path.Combine(root.Path, "library");
        string work = Path.Combine(sourceRoot, "work");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(inbox);
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(work);

        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            inbox,
            library,
            work);
        await using var sourceConnection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourceDatabase,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await sourceConnection.OpenAsync(TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult result = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "metadata-backup",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(backupParent, "metadata-backup"), result.BackupDirectory);
        Assert.True(File.Exists(result.ManifestPath));
        Assert.True(File.Exists(result.ManifestChecksumPath));
        Assert.Empty(Directory.GetDirectories(backupParent, "*.partial"));

        byte[] manifestBytes = await File.ReadAllBytesAsync(
            result.ManifestPath,
            TestContext.Current.CancellationToken);
        UserDataBackupManifest manifest =
            UserDataBackupManifestJson.Deserialize(manifestBytes);
        Assert.Empty(UserDataBackupManifestValidator.Validate(manifest));
        Assert.Equal(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            manifest.Completeness);
        Assert.False(manifest.OriginalsIncluded);
        Assert.Null(manifest.SourceSpaceId);
        Assert.Equal("legacy-unassigned", manifest.SourceSpaceState);
        Assert.Contains("app_settings", manifest.Database.TableNames);
        Assert.NotNull(manifest.UiPreferences);
        Assert.Equal(
            UserDataBackupUiPreferencesState.Missing,
            manifest.UiPreferences.State);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Defaults,
            manifest.UiPreferences.Validity);
        Assert.Contains(
            "20260821121109_InitialDesktopSettings",
            manifest.Database.AppliedMigrations);

        string checksumText = await File.ReadAllTextAsync(
            result.ManifestChecksumPath,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(manifestBytes)),
            checksumText.Trim());
        Assert.Equal(1, await CountProbeRowsAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken));

        string stagedDatabase = Path.Combine(
            result.BackupDirectory,
            "database",
            "media-desktop.db");
        Assert.Equal(
            1,
            await CountProbeRowsAsync(
                stagedDatabase,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Root_inventory_distinguishes_not_configured_missing_and_unknown()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string missingRoot = Path.Combine(root.Path, "missing-root");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "root-state-backup",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots:
                [
                    new UserDataBackupRootReference("optional", string.Empty),
                    new UserDataBackupRootReference("relative", "relative/path"),
                    new UserDataBackupRootReference("missing", missingRoot)
                ]),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);
        UserDataBackupManifest manifest = inspected.Manifest;

        Assert.Equal(
            UserDataBackupRootState.NotConfigured,
            Assert.Single(
                manifest.RootMappings,
                mapping => mapping.RootKey == "optional").State);
        Assert.Null(Assert.Single(
            manifest.RootMappings,
            mapping => mapping.RootKey == "optional").NormalizedPath);
        Assert.Equal(
            UserDataBackupRootState.Unknown,
            Assert.Single(
                manifest.RootMappings,
                mapping => mapping.RootKey == "relative").State);
        Assert.Equal(
            UserDataBackupRootState.Missing,
            Assert.Single(
                manifest.RootMappings,
                mapping => mapping.RootKey == "missing").State);
        Assert.Equal(
            missingRoot,
            Assert.Single(
                manifest.RootMappings,
                mapping => mapping.RootKey == "missing").NormalizedPath);
        Assert.Empty(
            UserDataBackupManifestValidator.Validate(manifest));
    }

    [Fact]
    public async Task Assigned_backup_captures_raw_space_descriptor_and_uses_managed_database()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string sourceDatabaseDirectory = Path.Combine(
            sourceRoot,
            SpaceDescriptorContract.DatabaseDirectory);
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceDatabaseDirectory);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(
            sourceDatabaseDirectory,
            "space.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);
        SpaceId spaceId = new(Guid.NewGuid());
        SpaceDescriptor descriptor = new(spaceId, "Assigned test");
        byte[] canonical =
            SpaceDescriptorCodec.Serialize(descriptor);
        byte[] rawDescriptor = Encoding.UTF8.GetBytes(
            " \n"
            + Encoding.UTF8.GetString(canonical)
            + "\n ");
        await File.WriteAllBytesAsync(
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.RelativeFileName),
            rawDescriptor,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "assigned-backup",
                UserDataBackupSourceSpaceState.Assigned,
                SourceSpaceId: spaceId.ToString(),
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);

        Assert.Equal("assigned", created.Manifest.SourceSpaceState);
        Assert.Equal(spaceId.ToString(), created.Manifest.SourceSpaceId);
        Assert.Equal(
            SpaceDescriptorContract.DatabaseRelativePath,
            created.Manifest.Database.RelativePath);
        UserDataBackupDurableMember member = Assert.Single(
            created.Manifest.DurableMembers ?? [],
            durable => durable.Role
                == UserDataBackupDurableRole.SpaceDescriptor);
        Assert.Equal(
            UserDataBackupDurableStoredPath.SpaceDescriptor,
            member.StoredRelativePath);
        Assert.Equal(
            SpaceDescriptorContract.RelativeFileName,
            member.RestoreRelativePath);
        Assert.Equal(
            SpaceDescriptorCodec.ComputeRawSha256(rawDescriptor),
            member.Sha256);
        Assert.Equal(
            rawDescriptor,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    created.BackupDirectory,
                    UserDataBackupDurableStoredPath.SpaceDescriptor.Replace(
                        '/',
                        Path.DirectorySeparatorChar)),
                TestContext.Current.CancellationToken));

        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);
        Assert.Contains(
            inspected.Checks,
            check => check.Name == "durable_members" && check.Passed);
    }

    [Fact]
    public async Task Assigned_backup_rejects_mismatched_descriptor_identity()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string sourceDatabaseDirectory = Path.Combine(
            sourceRoot,
            SpaceDescriptorContract.DatabaseDirectory);
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceDatabaseDirectory);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(
            sourceDatabaseDirectory,
            "space.db");
        await CreateEmptyDatabaseAsync(
            sourceDatabase,
            TestContext.Current.CancellationToken);
        SpaceId descriptorId = new(Guid.NewGuid());
        await File.WriteAllBytesAsync(
            Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.RelativeFileName),
            SpaceDescriptorCodec.Serialize(
                new SpaceDescriptor(descriptorId, "Descriptor")),
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.CreateAsync(
                    new UserDataBackupCreateRequest(
                        sourceDatabase,
                        sourceRoot,
                        backupParent,
                        "mismatched-assigned",
                        UserDataBackupSourceSpaceState.Assigned,
                        SourceSpaceId: Guid.NewGuid().ToString("D"),
                        ProductVersion: "test-product",
                        AdditionalRoots: []),
                    TestContext.Current.CancellationToken));

        Assert.Equal("backup.space_descriptor_identity", exception.Code);
        Assert.False(Directory.Exists(Path.Combine(
            backupParent,
            "mismatched-assigned")));
    }

    [Fact]
    public async Task Backup_preserves_invalid_ui_preferences_raw_bytes()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        byte[] invalidPreferences =
            Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"language\":\"zh-CN\"}");
        string sourcePreferences = Path.Combine(
            sourceRoot,
            UiPreferencesContract.RelativeFileName);
        await File.WriteAllBytesAsync(
            sourcePreferences,
            invalidPreferences,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult result = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "invalid-ui-preferences",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            result.Manifest.Completeness);
        Assert.NotNull(result.Manifest.UiPreferences);
        Assert.Equal(
            UserDataBackupUiPreferencesState.Included,
            result.Manifest.UiPreferences.State);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Invalid,
            result.Manifest.UiPreferences.Validity);
        Assert.Equal(
            "ui_preferences.invalid",
            result.Manifest.UiPreferences.ErrorCode);
        string backedUpPreferences = Path.Combine(
            result.BackupDirectory,
            "preferences",
            UiPreferencesContract.RelativeFileName);
        Assert.Equal(
            invalidPreferences,
            await File.ReadAllBytesAsync(
                backedUpPreferences,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            invalidPreferences,
            await File.ReadAllBytesAsync(
                sourcePreferences,
                TestContext.Current.CancellationToken));

        UserDataBackupInspection inspection = await service.InspectAsync(
            result.ManifestPath,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Invalid,
            inspection.Manifest.UiPreferences?.Validity);
        Assert.Contains(
            inspection.Checks,
            check => check.Name == "ui_preferences" && check.Passed);
    }

    [Fact]
    public async Task Valid_ui_preferences_round_trip_through_create_and_inspect()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        byte[] validPreferences = UiPreferencesDocumentCodec.Serialize(
            new UiPreferencesDocument(
                UiPreferencesSchema.Version,
                UiPreferencesLanguage.English,
                UiPreferencesAppearance.Dark,
                new DateTimeOffset(
                    2026,
                    10,
                    25,
                    0,
                    0,
                    0,
                    TimeSpan.Zero)));
        string sourcePreferences = Path.Combine(
            sourceRoot,
            UiPreferencesContract.RelativeFileName);
        await File.WriteAllBytesAsync(
            sourcePreferences,
            validPreferences,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "valid-ui-preferences",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.NotNull(inspected.Manifest.UiPreferences);
        Assert.Equal(
            UserDataBackupUiPreferencesState.Included,
            inspected.Manifest.UiPreferences.State);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Valid,
            inspected.Manifest.UiPreferences.Validity);
        Assert.Equal(
            validPreferences.LongLength,
            inspected.Manifest.UiPreferences.ByteLength);
        Assert.Contains(
            inspected.Checks,
            check => check.Name == "ui_preferences" && check.Passed);
        string backedUpPreferences = Path.Combine(
            created.BackupDirectory,
            "preferences",
            UiPreferencesContract.RelativeFileName);
        Assert.Equal(
            validPreferences,
            await File.ReadAllBytesAsync(
                backedUpPreferences,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            validPreferences,
            await File.ReadAllBytesAsync(
                sourcePreferences,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unsupported_ui_preferences_schema_round_trip_preserves_raw_bytes()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        byte[] unsupportedPreferences = Encoding.UTF8.GetBytes(
            """
            {
              "schemaVersion": 2,
              "language": "system",
              "appearance": "system",
              "updatedAt": "2026-10-25T00:00:00Z"
            }
            """);
        string sourcePreferences = Path.Combine(
            sourceRoot,
            UiPreferencesContract.RelativeFileName);
        await File.WriteAllBytesAsync(
            sourcePreferences,
            unsupportedPreferences,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "unsupported-ui-preferences",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            inspected.Manifest.Completeness);
        Assert.NotNull(inspected.Manifest.UiPreferences);
        Assert.Equal(
            UserDataBackupUiPreferencesState.Included,
            inspected.Manifest.UiPreferences.State);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Unsupported,
            inspected.Manifest.UiPreferences.Validity);
        Assert.Equal(
            "ui_preferences.unsupported_schema",
            inspected.Manifest.UiPreferences.ErrorCode);
        Assert.Equal(
            unsupportedPreferences.LongLength,
            inspected.Manifest.UiPreferences.ByteLength);
        UserDataBackupCheckResult preferencesCheck = Assert.Single(
            inspected.Checks,
            check => check.Name == "ui_preferences");
        Assert.True(preferencesCheck.Passed);
        Assert.Contains(
            "storage-integrity",
            preferencesCheck.Details,
            StringComparison.Ordinal);
        Assert.Contains(
            "usability is not asserted",
            preferencesCheck.Details,
            StringComparison.Ordinal);
        string backedUpPreferences = Path.Combine(
            created.BackupDirectory,
            "preferences",
            UiPreferencesContract.RelativeFileName);
        Assert.Equal(
            unsupportedPreferences,
            await File.ReadAllBytesAsync(
                backedUpPreferences,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            unsupportedPreferences,
            await File.ReadAllBytesAsync(
                sourcePreferences,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Oversized_ui_preferences_are_partial_and_not_copied()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        byte[] oversizedPreferences = new byte[(64 * 1024) + 1];
        Array.Fill(oversizedPreferences, (byte)' ');
        await File.WriteAllBytesAsync(
            Path.Combine(sourceRoot, UiPreferencesContract.RelativeFileName),
            oversizedPreferences,
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "oversized-ui-preferences",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataBackupCompleteness.PartialPersistentMetadata,
            inspected.Manifest.Completeness);
        Assert.NotNull(inspected.Manifest.UiPreferences);
        Assert.Equal(
            UserDataBackupUiPreferencesState.Oversized,
            inspected.Manifest.UiPreferences.State);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Unknown,
            inspected.Manifest.UiPreferences.Validity);
        Assert.Null(inspected.Manifest.UiPreferences.ByteLength);
        Assert.Null(inspected.Manifest.UiPreferences.Sha256);
        Assert.Equal(
            "ui_preferences.too_large",
            inspected.Manifest.UiPreferences.ErrorCode);
        Assert.Contains(
            inspected.Checks,
            check => check.Name == "ui_preferences" && !check.Passed);
        string backedUpPreferences = Path.Combine(
            created.BackupDirectory,
            "preferences",
            UiPreferencesContract.RelativeFileName);
        Assert.False(File.Exists(backedUpPreferences));
        Assert.True(File.Exists(Path.Combine(
            sourceRoot,
            UiPreferencesContract.RelativeFileName)));
    }

    [Fact]
    public async Task Empty_ui_preferences_round_trip_through_create_and_inspect()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        await File.WriteAllBytesAsync(
            Path.Combine(sourceRoot, UiPreferencesContract.RelativeFileName),
            [],
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "empty-ui-preferences",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.NotNull(inspected.Manifest.UiPreferences);
        Assert.Equal(
            UserDataBackupUiPreferencesState.Included,
            inspected.Manifest.UiPreferences.State);
        Assert.Equal(
            UserDataBackupUiPreferencesValidity.Invalid,
            inspected.Manifest.UiPreferences.Validity);
        Assert.Equal(0, inspected.Manifest.UiPreferences.ByteLength);
        Assert.Contains(
            inspected.Checks,
            check => check.Name == "ui_preferences" && check.Passed);
    }

    [Fact]
    public async Task Originals_request_copies_selected_files_and_inspects_complete_backup()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(library);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            library,
            Path.Combine(root.Path, "work"));
        byte[] originalBytes = Encoding.UTF8.GetBytes("selected original");
        await File.WriteAllBytesAsync(
            Path.Combine(library, "cover.jpg"),
            originalBytes,
            TestContext.Current.CancellationToken);
        var selection = new UserDataBackupOriginalSelection(
            "library",
            "cover.jpg",
            "v1",
            originalBytes.LongLength,
            Convert.ToHexString(SHA256.HashData(originalBytes)));

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "with-originals",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: [],
                IncludeOriginals: true,
                OriginalSelections: [selection]),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataBackupCompleteness.CompleteWithOriginals,
            inspected.Manifest.Completeness);
        Assert.True(inspected.Manifest.OriginalsIncluded);
        Assert.Single(inspected.Manifest.Originals);
        Assert.Empty(inspected.Manifest.OriginalIssues ?? []);
        Assert.True(Assert.Single(
            inspected.Manifest.RootMappings,
            mapping => mapping.RootKey == "library").OriginalsIncluded);
        Assert.DoesNotContain("originals", inspected.Manifest.ExcludedScopes);
        Assert.Equal(
            originalBytes,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    created.BackupDirectory,
                    "originals",
                    "library",
                    "cover.jpg"),
                TestContext.Current.CancellationToken));
        Assert.Contains(
            inspected.Checks,
            check => check.Name == "originals" && check.Passed);
    }

    [Fact]
    public async Task Originals_request_records_partial_issue_without_copying_missing_file()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(library);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            library,
            Path.Combine(root.Path, "work"));
        byte[] originalBytes = Encoding.UTF8.GetBytes("copied original");
        await File.WriteAllBytesAsync(
            Path.Combine(library, "present.jpg"),
            originalBytes,
            TestContext.Current.CancellationToken);
        var present = new UserDataBackupOriginalSelection(
            "library",
            "present.jpg",
            "v1",
            originalBytes.LongLength,
            Convert.ToHexString(SHA256.HashData(originalBytes)));
        var missing = new UserDataBackupOriginalSelection(
            "library",
            "missing.jpg",
            "v1",
            12,
            new string('A', 64));

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "partial-originals",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: [],
                IncludeOriginals: true,
                OriginalSelections: [present, missing]),
            TestContext.Current.CancellationToken);
        UserDataBackupInspection inspected = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataBackupCompleteness.PartialWithOriginals,
            inspected.Manifest.Completeness);
        Assert.True(inspected.Manifest.OriginalsIncluded);
        Assert.Single(inspected.Manifest.Originals);
        UserDataBackupOriginalIssue issue = Assert.Single(
            inspected.Manifest.OriginalIssues ?? []);
        Assert.Equal("library", issue.RootKey);
        Assert.Equal("missing.jpg", issue.RelativePath);
        Assert.Equal("backup.original_missing", issue.Code);
        Assert.False(File.Exists(Path.Combine(
            created.BackupDirectory,
            "originals",
            "library",
            "missing.jpg")));
        Assert.Contains(
            inspected.Checks,
            check => check.Name == "originals" && check.Passed);
    }

    [Fact]
    public async Task Originals_selection_requires_the_include_flag()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));

        var service = new SqliteUserDataBackupService();
        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.CreateAsync(
                    new UserDataBackupCreateRequest(
                        sourceDatabase,
                        sourceRoot,
                        backupParent,
                        "originals-without-flag",
                        UserDataBackupSourceSpaceState.LegacyUnassigned,
                        SourceSpaceId: null,
                        ProductVersion: "test-product",
                        AdditionalRoots: [],
                        OriginalSelections:
                        [
                            new UserDataBackupOriginalSelection(
                                "library",
                                "cover.jpg",
                                "v1",
                                1,
                                new string('A', 64))
                        ]),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "backup.originals_selection_without_flag",
            exception.Code);
        Assert.False(Directory.Exists(
            Path.Combine(backupParent, "originals-without-flag")));
    }

    [Fact]
    public async Task Inspect_verifies_a_published_metadata_backup()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));

        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "inspectable-backup",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);

        UserDataBackupInspection inspection = await service.InspectAsync(
            created.ManifestPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(created.ManifestPath, inspection.ManifestPath);
        Assert.Equal(
            created.ManifestChecksumPath,
            inspection.ManifestChecksumPath);
        Assert.Equal(created.ManifestSha256, inspection.ManifestSha256);
        Assert.Equal(
            UserDataBackupCompleteness.CompletePersistentMetadata,
            inspection.Manifest.Completeness);
        Assert.False(inspection.Manifest.OriginalsIncluded);
        Assert.Equal(
            Path.Combine(created.BackupDirectory, "database", "media-desktop.db"),
            inspection.DatabasePath);
        Assert.Equal(
            inspection.Database,
            inspection.Manifest.Database);
        Assert.All(inspection.Checks, check => Assert.True(check.Passed));
    }

    [Fact]
    public async Task Inspect_rejects_a_manifest_hash_mismatch()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "tampered-manifest",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(
            created.ManifestPath,
            " ",
            TestContext.Current.CancellationToken);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.InspectAsync(
                    created.ManifestPath,
                    TestContext.Current.CancellationToken));

        Assert.Equal("backup.inspect_checksum_mismatch", exception.Code);
    }

    [Fact]
    public async Task Inspect_rejects_a_database_hash_mismatch()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await CreateSourceDatabaseAsync(
            sourceDatabase,
            Path.Combine(root.Path, "inbox"),
            Path.Combine(root.Path, "library"),
            Path.Combine(root.Path, "work"));
        var service = new SqliteUserDataBackupService();
        UserDataBackupCreationResult created = await service.CreateAsync(
            new UserDataBackupCreateRequest(
                sourceDatabase,
                sourceRoot,
                backupParent,
                "tampered-database",
                UserDataBackupSourceSpaceState.LegacyUnassigned,
                SourceSpaceId: null,
                ProductVersion: "test-product",
                AdditionalRoots: []),
            TestContext.Current.CancellationToken);
        string stagedDatabase = Path.Combine(
            created.BackupDirectory,
            "database",
            "media-desktop.db");
        await using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = stagedDatabase,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()))
        {
            await connection.OpenAsync(
                TestContext.Current.CancellationToken);
            await ExecuteAsync(
                connection,
                "UPDATE backup_probe SET Value = 'tampered' WHERE Id = 1");
        }

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.InspectAsync(
                    created.ManifestPath,
                    TestContext.Current.CancellationToken));

        Assert.Equal("backup.inspect_database_identity", exception.Code);
    }

    [Fact]
    public async Task Failed_backup_preserves_owned_staging_and_failure_receipt()
    {
        using TestDirectory root = TestDirectory.Create();
        string sourceRoot = Path.Combine(root.Path, "source");
        string backupParent = Path.Combine(root.Path, "backups");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        string sourceDatabase = Path.Combine(sourceRoot, "media-desktop.db");
        await File.WriteAllTextAsync(
            sourceDatabase,
            "not a sqlite database",
            TestContext.Current.CancellationToken);

        var service = new SqliteUserDataBackupService();
        Exception? failure = null;
        try
        {
            _ = await service.CreateAsync(
                new UserDataBackupCreateRequest(
                    sourceDatabase,
                    sourceRoot,
                    backupParent,
                    "failed-backup",
                    UserDataBackupSourceSpaceState.LegacyUnassigned,
                    SourceSpaceId: null,
                    ProductVersion: "test-product",
                    AdditionalRoots: []),
                TestContext.Current.CancellationToken);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        Assert.NotNull(failure);
        string[] stagingDirectories =
            Directory.GetDirectories(backupParent, "*.partial");
        string stagingDirectory = Assert.Single(stagingDirectories);
        Assert.True(
            UserDataBackupWriteFailureData.TryGet(
                failure,
                out UserDataBackupWriteFailure? writeFailure));
        UserDataBackupWriteFailure actualWriteFailure =
            Assert.IsType<UserDataBackupWriteFailure>(writeFailure);
        Assert.Equal(
            backupParent,
            actualWriteFailure.OuterRootDirectory);
        Assert.Equal(
            stagingDirectory,
            actualWriteFailure.StagingDirectory);
        Assert.Equal(
            Path.Combine(backupParent, "failed-backup"),
            actualWriteFailure.FinalDirectory);
        Assert.True(actualWriteFailure.StagingDirectoryCreated);
        Assert.False(actualWriteFailure.FinalPublished);
        Assert.False(string.IsNullOrWhiteSpace(actualWriteFailure.Phase));
        string receiptPath = Path.Combine(stagingDirectory, "failure.json");
        Assert.True(File.Exists(receiptPath));
        Assert.False(Directory.Exists(
            Path.Combine(backupParent, "failed-backup")));

        using JsonDocument receipt = JsonDocument.Parse(
            await File.ReadAllBytesAsync(
                receiptPath,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            "failed-before-publish",
            receipt.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "backup.unhandled_failure",
            receipt.RootElement.GetProperty("errorCode").GetString());
    }

    private static async Task CreateSourceDatabaseAsync(
        string databasePath,
        string inbox,
        string library,
        string work)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await ExecuteAsync(connection, "PRAGMA journal_mode = WAL");
        await ExecuteAsync(connection, """
            CREATE TABLE "__EFMigrationsHistory" (
                "MigrationId" TEXT NOT NULL PRIMARY KEY,
                "ProductVersion" TEXT NOT NULL
            );
            CREATE TABLE app_settings (
                Id INTEGER NOT NULL PRIMARY KEY,
                InboxDirectory TEXT NOT NULL,
                LibraryDirectory TEXT NOT NULL,
                WorkDirectory TEXT NOT NULL
            );
            CREATE TABLE processing_jobs (
                Id TEXT NOT NULL PRIMARY KEY,
                status TEXT NOT NULL
            );
            CREATE TABLE ingest_operations (
                Id TEXT NOT NULL PRIMARY KEY,
                stage TEXT NOT NULL
            );
            CREATE TABLE conflict_cases (
                Id TEXT NOT NULL PRIMARY KEY,
                status TEXT NOT NULL
            );
            CREATE TABLE ingest_cleanup_entries (
                Id TEXT NOT NULL PRIMARY KEY
            );
            CREATE TABLE backup_probe (
                Id INTEGER NOT NULL PRIMARY KEY,
                Value TEXT NOT NULL
            );
            """);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO "__EFMigrationsHistory" (MigrationId, ProductVersion)
            VALUES ('20260821121109_InitialDesktopSettings', '10.0.11');
            """);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO app_settings
                    (Id, InboxDirectory, LibraryDirectory, WorkDirectory)
                VALUES (1, $inbox, $library, $work);
                INSERT INTO processing_jobs (Id, status)
                VALUES ('job-1', 'queued');
                INSERT INTO ingest_operations (Id, stage)
                VALUES ('ingest-1', 'cleanuppending');
                INSERT INTO conflict_cases (Id, status)
                VALUES ('conflict-1', 'open');
                INSERT INTO ingest_cleanup_entries (Id)
                VALUES ('cleanup-1');
                INSERT INTO backup_probe (Id, Value)
                VALUES (1, 'present');
                """;
            command.Parameters.AddWithValue("$inbox", inbox);
            command.Parameters.AddWithValue("$library", library);
            command.Parameters.AddWithValue("$work", work);
            await command.ExecuteNonQueryAsync(
                TestContext.Current.CancellationToken);
        }
    }

    private static async Task CreateEmptyDatabaseAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
    }

    private static async Task<int> CountProbeRowsAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM backup_probe";
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        string commandText)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = commandText;
        await command.ExecuteNonQueryAsync(
            TestContext.Current.CancellationToken);
    }
}
