using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class UserDataBackupFileInspector
{
    private const long MaximumManifestBytes =
        UserDataBackupManifestJson.MaximumSerializedBytes;
    private const long MaximumChecksumBytes = 256;

    private readonly SqliteStagedBackupValidator _validator;

    public UserDataBackupFileInspector(
        SqliteStagedBackupValidator? validator = null)
    {
        _validator = validator ?? new SqliteStagedBackupValidator();
    }

    public async Task<UserDataBackupInspection> InspectAsync(
        string backupManifestPath,
        CancellationToken cancellationToken)
    {
        string manifestPath = RequireManifestPath(backupManifestPath);
        string backupDirectory = Path.GetDirectoryName(manifestPath)
            ?? throw Invalid(
                "backup.inspect_manifest_parent",
                "The backup manifest has no parent directory.");
        RejectReparseAncestors(
            manifestPath,
            "backup.inspect_manifest_reparse");
        RejectReparseAncestors(
            backupDirectory,
            "backup.inspect_backup_reparse");
        if (!File.Exists(manifestPath))
        {
            throw Invalid(
                "backup.inspect_manifest_missing",
                "The backup manifest does not exist.");
        }

        byte[] manifestBytes = await ReadBoundedFileAsync(
            manifestPath,
            MaximumManifestBytes,
            "backup.inspect_manifest_size",
            cancellationToken);
        string manifestSha256 = Convert.ToHexString(
            SHA256.HashData(manifestBytes));
        string checksumPath = Path.Combine(
            backupDirectory,
            "manifest.sha256");
        await VerifyManifestChecksumAsync(
            checksumPath,
            manifestSha256,
            cancellationToken);

        UserDataBackupManifest manifest;
        try
        {
            manifest = UserDataBackupManifestJson.Deserialize(manifestBytes);
        }
        catch (JsonException exception)
        {
            throw new UserDataBackupException(
                "backup.inspect_manifest_json",
                "The backup manifest is not valid JSON.",
                exception);
        }

        IReadOnlyList<string> manifestErrors =
            UserDataBackupManifestValidator.Validate(manifest);
        if (manifestErrors.Count != 0)
        {
            throw Invalid(
                "backup.inspect_manifest_invalid",
                string.Join(", ", manifestErrors));
        }

        string databasePath = UserDataBackupOwnedPathPolicy.RequireContainedFile(
            backupDirectory,
            Path.Combine(
                backupDirectory,
                manifest.Database.RelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)),
            nameof(manifest.Database.RelativePath));
        RejectReparseAncestors(
            databasePath,
            "backup.inspect_database_reparse");
        if (!File.Exists(databasePath))
        {
            throw Invalid(
                "backup.inspect_database_missing",
                "The manifest database does not exist.");
        }

        StagedBackupValidation validation;
        try
        {
            validation = await _validator.ValidateAsync(
                databasePath,
                cancellationToken);
        }
        catch (UserDataBackupException)
        {
            throw;
        }
        catch (SqliteException exception)
        {
            throw new UserDataBackupException(
                "backup.inspect_database_invalid",
                "The manifest database cannot be validated.",
                exception);
        }

        VerifyDatabaseIdentity(manifest.Database, validation);
        var checks = new List<UserDataBackupCheckResult>
        {
            new("manifest_sha256", true, "ok"),
            new("database_sha256", true, "ok"),
            new("database_catalog", true, "ok"),
            validation.IntegrityCheck,
            validation.ForeignKeyCheck
        };
        checks.Add(await VerifyUiPreferencesAsync(
            backupDirectory,
            manifest.SchemaVersion,
            manifest.UiPreferences,
            cancellationToken));
        checks.Add(await VerifyDurableMembersAsync(
            backupDirectory,
            manifest,
            cancellationToken));
        if (manifest.OriginalsIncluded)
        {
            checks.Add(await VerifyOriginalsAsync(
                backupDirectory,
                manifest.Completeness,
                manifest.Originals,
                cancellationToken));
        }

        return new UserDataBackupInspection(
            backupDirectory,
            manifestPath,
            checksumPath,
            manifestSha256,
            manifest,
            databasePath,
            manifest.Database,
            checks.ToArray());
    }

    private static string RequireManifestPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw Invalid(
                "backup.inspect_manifest_path",
                "The backup manifest path must be fully qualified.");
        }

        string manifestPath = Path.GetFullPath(path);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFileName(manifestPath),
                "manifest.json"))
        {
            throw Invalid(
                "backup.inspect_manifest_name",
                "The inspection target must be manifest.json.");
        }

        return manifestPath;
    }

    private static async Task VerifyManifestChecksumAsync(
        string checksumPath,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        RejectReparseAncestors(
            checksumPath,
            "backup.inspect_checksum_reparse");
        if (!File.Exists(checksumPath))
        {
            throw Invalid(
                "backup.inspect_checksum_missing",
                "The manifest checksum does not exist.");
        }

        byte[] checksumBytes = await ReadBoundedFileAsync(
            checksumPath,
            MaximumChecksumBytes,
            "backup.inspect_checksum_size",
            cancellationToken);
        string checksum = Encoding.UTF8.GetString(checksumBytes).Trim();
        if (checksum.Length != 64 || !checksum.All(Uri.IsHexDigit))
        {
            throw Invalid(
                "backup.inspect_checksum_invalid",
                "The manifest checksum is not a SHA-256 value.");
        }

        if (!StringComparer.OrdinalIgnoreCase.Equals(
                checksum,
                expectedSha256))
        {
            throw Invalid(
                "backup.inspect_checksum_mismatch",
                "The manifest checksum does not match manifest.json.");
        }
    }

    private static void VerifyDatabaseIdentity(
        UserDataBackupDatabaseManifest expected,
        StagedBackupValidation actual)
    {
        if (actual.ByteLength != expected.ByteLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                actual.Sha256,
                expected.Sha256))
        {
            throw Invalid(
                "backup.inspect_database_identity",
                "The database length or SHA-256 does not match the manifest.");
        }

        if (!actual.TableNames.SequenceEqual(
                expected.TableNames,
                StringComparer.OrdinalIgnoreCase))
        {
            throw Invalid(
                "backup.inspect_database_tables",
                "The database table inventory does not match the manifest.");
        }

        if (!actual.AppliedMigrations.SequenceEqual(
                expected.AppliedMigrations,
                StringComparer.OrdinalIgnoreCase))
        {
            throw Invalid(
                "backup.inspect_database_migrations",
                "The applied migration inventory does not match the manifest.");
        }
    }

    private static async Task<UserDataBackupCheckResult> VerifyOriginalsAsync(
        string backupDirectory,
        string completeness,
        IReadOnlyList<UserDataBackupOriginalMember> originals,
        CancellationToken cancellationToken)
    {
        if (originals.Count == 0)
        {
            if (StringComparer.Ordinal.Equals(
                    completeness,
                    UserDataBackupCompleteness.CompleteWithOriginals))
            {
                throw Invalid(
                    "backup.inspect_originals_empty",
                    "A complete-with-originals manifest has no original members.");
            }

            return new UserDataBackupCheckResult(
                "originals",
                true,
                "partial; 0 members validated");
        }

        foreach (UserDataBackupOriginalMember original in originals)
        {
            string storedRelativePath =
                UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                    original.RootKey,
                    original.RelativePath);
            string originalPath =
                UserDataBackupOwnedPathPolicy.RequireContainedFile(
                    backupDirectory,
                    Path.Combine(
                        backupDirectory,
                        storedRelativePath.Replace(
                            '/',
                            Path.DirectorySeparatorChar)),
                    nameof(original.RelativePath));
            RejectReparseAncestors(
                originalPath,
                "backup.inspect_original_reparse");
            if (!File.Exists(originalPath))
            {
                throw Invalid(
                    "backup.inspect_original_missing",
                    "An original listed by the manifest does not exist.");
            }

            var info = new FileInfo(originalPath);
            string sha256 = await ComputeSha256Async(
                originalPath,
                cancellationToken);
            if (info.Length != original.ByteLength
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    sha256,
                    original.Sha256))
            {
                throw Invalid(
                    "backup.inspect_original_identity",
                    "An original listed by the manifest has changed.");
            }
        }

        return new UserDataBackupCheckResult(
            "originals",
            Passed: true,
            $"{originals.Count} verified");
    }

    private static async Task<UserDataBackupCheckResult> VerifyUiPreferencesAsync(
        string backupDirectory,
        int schemaVersion,
        UserDataBackupUiPreferencesManifest? preferences,
        CancellationToken cancellationToken)
    {
        if (schemaVersion == UserDataBackupSchema.LegacyVersion)
        {
            return new UserDataBackupCheckResult(
                "ui_preferences",
                Passed: false,
                "legacy v2 coverage; UI preferences were not captured");
        }

        if (preferences is null)
        {
            throw Invalid(
                "backup.inspect_ui_preferences_missing_contract",
                "The v3 manifest has no UI preferences record.");
        }

        string path = UserDataBackupOwnedPathPolicy.RequireContainedFile(
            backupDirectory,
            Path.Combine(
                backupDirectory,
                preferences.RelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)),
            nameof(preferences.RelativePath));
        RejectReparseAncestors(
            path,
            "backup.inspect_ui_preferences_reparse");

        if (preferences.State is
                UserDataBackupUiPreferencesState.Unreadable
                or UserDataBackupUiPreferencesState.Oversized)
        {
            if (File.Exists(path))
            {
                throw Invalid(
                    "backup.inspect_ui_preferences_unexpected_file",
                    "An unavailable UI preferences state unexpectedly contains a file.");
            }

            return new UserDataBackupCheckResult(
                "ui_preferences",
                Passed: false,
                $"partial; state={preferences.State}");
        }

        if (preferences.State
            == UserDataBackupUiPreferencesState.Missing)
        {
            if (File.Exists(path))
            {
                throw Invalid(
                    "backup.inspect_ui_preferences_unexpected_file",
                    "A missing UI preferences state unexpectedly contains a file.");
            }

            return new UserDataBackupCheckResult(
                "ui_preferences",
                Passed: true,
                "missing; application defaults");
        }

        byte[] bytes = await ReadBoundedFileAsync(
            path,
            64 * 1024,
            "backup.inspect_ui_preferences_size",
            cancellationToken,
            allowEmpty: true);
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        if (bytes.LongLength != preferences.ByteLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                sha256,
                preferences.Sha256))
        {
            throw Invalid(
                "backup.inspect_ui_preferences_identity",
                "The backed-up UI preferences file does not match its manifest identity.");
        }

        string actualValidity =
            UiPreferencesDocumentCodec.Classify(bytes) switch
            {
                UiPreferencesDocumentClassification.Valid =>
                    UserDataBackupUiPreferencesValidity.Valid,
                UiPreferencesDocumentClassification.UnsupportedSchema =>
                    UserDataBackupUiPreferencesValidity.Unsupported,
                _ => UserDataBackupUiPreferencesValidity.Invalid
            };
        if (!StringComparer.Ordinal.Equals(
                actualValidity,
                preferences.Validity))
        {
            throw Invalid(
                "backup.inspect_ui_preferences_validity",
                "The UI preferences validity does not match its manifest record.");
        }

        return new UserDataBackupCheckResult(
            "ui_preferences",
            Passed: true,
            $"storage-integrity; validity={preferences.Validity}; "
                + "preferences usability is not asserted");
    }

    private static async Task<UserDataBackupCheckResult>
        VerifyDurableMembersAsync(
            string backupDirectory,
            UserDataBackupManifest manifest,
            CancellationToken cancellationToken)
    {
        foreach (UserDataBackupDurableMember member
                 in manifest.DurableMembers ?? [])
        {
            string memberPath =
                UserDataBackupOwnedPathPolicy.RequireContainedFile(
                    backupDirectory,
                    Path.Combine(
                        backupDirectory,
                        member.StoredRelativePath.Replace(
                            '/',
                            Path.DirectorySeparatorChar)),
                    nameof(member.StoredRelativePath));
            RejectReparseAncestors(
                memberPath,
                "backup.inspect_durable_member_reparse");
            if (!File.Exists(memberPath))
            {
                throw Invalid(
                    "backup.inspect_durable_member_missing",
                    "A durable member listed by the manifest does not exist.");
            }

            long maximumBytes =
                member.Role == UserDataBackupDurableRole.SpaceDescriptor
                    ? SpaceDescriptorContract.MaximumByteLength
                    : 64 * 1024;
            byte[] bytes = await ReadBoundedFileAsync(
                memberPath,
                maximumBytes,
                "backup.inspect_durable_member_size",
                cancellationToken,
                allowEmpty: member.Role
                    == UserDataBackupDurableRole.UiPreferences);
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            if (bytes.LongLength != member.ByteLength
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    sha256,
                    member.Sha256))
            {
                throw Invalid(
                    "backup.inspect_durable_member_identity",
                    "A durable member does not match its manifest identity.");
            }

            if (member.Role == UserDataBackupDurableRole.SpaceDescriptor)
            {
                SpaceDescriptor descriptor;
                try
                {
                    descriptor = SpaceDescriptorCodec.Deserialize(bytes);
                }
                catch (InvalidDataException exception)
                {
                    throw new UserDataBackupException(
                        "backup.inspect_space_descriptor",
                        "The backed-up space descriptor is invalid.",
                        exception);
                }

                if (!StringComparer.Ordinal.Equals(
                        manifest.SourceSpaceState,
                        "assigned")
                    || !SpaceId.TryParse(
                        manifest.SourceSpaceId,
                        out SpaceId sourceSpaceId)
                    || descriptor.SpaceId != sourceSpaceId)
                {
                    throw Invalid(
                        "backup.inspect_space_descriptor_identity",
                        "The backed-up space descriptor does not match the manifest SpaceId.");
                }
            }
        }

        return new UserDataBackupCheckResult(
            "durable_members",
            Passed: true,
            $"{manifest.DurableMembers?.Length ?? 0} verified");
    }

    private static async Task<byte[]> ReadBoundedFileAsync(
        string path,
        long maximumBytes,
        string errorCode,
        CancellationToken cancellationToken,
        bool allowEmpty = false)
    {
        await using var stream = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            });
        if ((!allowEmpty && stream.Length == 0)
            || stream.Length < 0
            || stream.Length > maximumBytes)
        {
            throw Invalid(
                errorCode,
                "The inspected file has an invalid size.");
        }

        byte[] content = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(content, cancellationToken);
        if (await stream.ReadAsync(
                new byte[1],
                cancellationToken) != 0)
        {
            throw Invalid(
                errorCode,
                "The inspected file changed size while being read.");
        }

        return content;
    }

    private static void RejectReparseAncestors(string path, string errorCode)
    {
        try
        {
            if (HasReparsePoint(path))
            {
                throw Invalid(
                    errorCode,
                    "The inspected backup path has a reparse-point ancestor.");
            }
        }
        catch (UserDataBackupException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new UserDataBackupException(
                errorCode,
                "The inspected backup path is unavailable.",
                exception);
        }
    }

    private static bool HasReparsePoint(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? volumeRoot = Path.GetPathRoot(fullPath);
        string? current = fullPath;
        while (current is not null)
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                if (File.GetAttributes(current)
                    .HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }

            if (volumeRoot is not null
                && StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(current),
                    Path.TrimEndingDirectorySeparator(volumeRoot)))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        return false;
    }

    private static async Task<string> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            });
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static UserDataBackupException Invalid(
        string code,
        string message) =>
        new(code, message);
}
