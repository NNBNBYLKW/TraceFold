using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class SqliteUserDataBackupService : IUserDataBackupService
{
    public const string StagedDatabaseRelativePath = "database/media-desktop.db";

    private readonly TimeProvider _timeProvider;
    private readonly SqliteStagedBackupValidator _validator;
    private readonly UserDataBackupFileInspector _inspector;
    private readonly UserDataBackupUiPreferencesCapturer _uiPreferencesCapturer;
    private readonly UserDataBackupOriginalFileCollector _originalFileCollector;
    private readonly UserDataBackupSpaceDescriptorCollector
        _spaceDescriptorCollector;
    private readonly IRootIdentityProbe _rootIdentityProbe;

    public SqliteUserDataBackupService(
        TimeProvider? timeProvider = null,
        SqliteStagedBackupValidator? validator = null,
        UserDataBackupFileInspector? inspector = null,
        UserDataBackupUiPreferencesCapturer? uiPreferencesCapturer = null,
        UserDataBackupOriginalFileCollector? originalFileCollector = null,
        UserDataBackupSpaceDescriptorCollector? spaceDescriptorCollector = null,
        IRootIdentityProbe? rootIdentityProbe = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _validator = validator ?? new SqliteStagedBackupValidator();
        _inspector = inspector ?? new UserDataBackupFileInspector(_validator);
        _uiPreferencesCapturer =
            uiPreferencesCapturer ?? new UserDataBackupUiPreferencesCapturer();
        _originalFileCollector =
            originalFileCollector ?? new UserDataBackupOriginalFileCollector();
        _spaceDescriptorCollector =
            spaceDescriptorCollector
            ?? new UserDataBackupSpaceDescriptorCollector();
        _rootIdentityProbe =
            rootIdentityProbe ?? new Win32RootIdentityResolver();
    }

    public async Task<UserDataBackupCreationResult> CreateAsync(
        UserDataBackupCreateRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<UserDataBackupOriginalSelection> originalSelections =
            request.OriginalSelections ?? [];
        if (!request.IncludeOriginals)
        {
            if (originalSelections.Count != 0)
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_without_flag",
                    "Original selections require IncludeOriginals.");
            }
        }
        else
        {
            UserDataBackupOriginalSelectionPolicy.Validate(originalSelections);
        }

        if (string.IsNullOrWhiteSpace(request.ProductVersion))
        {
            throw new UserDataBackupException(
                "backup.product_version_missing",
                "The product version is required.");
        }

        if (request.AdditionalRoots is null)
        {
            throw new UserDataBackupException(
                "backup.additional_roots_missing",
                "The additional root collection is required.");
        }

        string? sourceSpaceId = NormalizeSourceSpaceIdentity(request);
        SpaceId? assignedSpaceId = null;
        if (request.SourceSpaceState == UserDataBackupSourceSpaceState.Assigned)
        {
            assignedSpaceId = SpaceId.Parse(sourceSpaceId!);
        }

        string sourceDatabase = UserDataBackupOwnedPathPolicy.RequireContainedFile(
            request.SourceDataRoot,
            request.SourceDatabasePath,
            nameof(request.SourceDatabasePath));

        if (!File.Exists(sourceDatabase))
        {
            throw new UserDataBackupException(
                "backup.source_database_missing",
                "The source database does not exist.");
        }

        RejectReparseAncestors(
            sourceDatabase,
            "backup.source_database_reparse");
        string sourceDataRoot = UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
            request.SourceDataRoot,
            nameof(request.SourceDataRoot));
        if (!Directory.Exists(sourceDataRoot))
        {
            throw new UserDataBackupException(
                "backup.source_root_missing",
                "The source data root does not exist.");
        }

        RejectReparseAncestors(sourceDataRoot, "backup.source_root_reparse");
        string normalizedDatabaseRelativePath = Path.GetRelativePath(
                sourceDataRoot,
                sourceDatabase)
            .Replace('\\', '/');
        string expectedSourceDatabaseRelativePath =
            request.SourceSpaceState == UserDataBackupSourceSpaceState.Assigned
                ? SpaceDescriptorContract.DatabaseRelativePath
                : "media-desktop.db";
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                normalizedDatabaseRelativePath,
                expectedSourceDatabaseRelativePath))
        {
            throw new UserDataBackupException(
                "backup.source_database_path",
                request.SourceSpaceState
                    == UserDataBackupSourceSpaceState.Assigned
                    ? "An assigned space backup must use database/space.db."
                    : "A legacy backup must use media-desktop.db.");
        }

        string stagedDatabaseRelativePath =
            request.SourceSpaceState == UserDataBackupSourceSpaceState.Assigned
                ? SpaceDescriptorContract.DatabaseRelativePath
                : StagedDatabaseRelativePath;
        string sourceDescriptorPath = Path.Combine(
            sourceDataRoot,
            SpaceDescriptorContract.RelativeFileName);
        if (request.SourceSpaceState
                == UserDataBackupSourceSpaceState.LegacyUnassigned
            && (File.Exists(sourceDescriptorPath)
                || Directory.Exists(sourceDescriptorPath)))
        {
            throw new UserDataBackupException(
                "backup.legacy_descriptor_present",
                "A legacy-unassigned source cannot contain space.json.");
        }

        string destinationParent = UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
            request.DestinationParentDirectory,
            nameof(request.DestinationParentDirectory));
        if (!Directory.Exists(destinationParent))
        {
            throw new UserDataBackupException(
                "backup.destination_parent_missing",
                "The selected backup parent directory does not exist.");
        }

        RejectReparseAncestors(
            destinationParent,
            "backup.destination_parent_reparse");
        string finalDirectory = UserDataBackupOwnedPathPolicy.RequireDirectChild(
            destinationParent,
            request.BackupDirectoryName,
            nameof(request.BackupDirectoryName));
        if (UserDataBackupOwnedPathPolicy.IsWithin(sourceDataRoot, finalDirectory))
        {
            throw new UserDataBackupException(
                "backup.destination_inside_source",
                "The backup destination must be outside the source data root.");
        }

        if (Directory.Exists(finalDirectory) || File.Exists(finalDirectory))
        {
            throw new UserDataBackupException(
                "backup.destination_exists",
                "The selected backup directory already exists.");
        }

        Guid backupId = Guid.NewGuid();
        string stagingName =
            $".{request.BackupDirectoryName}.{backupId:N}.partial";
        string stagingDirectory = UserDataBackupOwnedPathPolicy.RequireDirectChild(
            destinationParent,
            stagingName,
            nameof(stagingName));
        if (Directory.Exists(stagingDirectory) || File.Exists(stagingDirectory))
        {
            throw new UserDataBackupException(
                "backup.staging_exists",
                "The owned backup staging directory already exists.");
        }

        string phase = "staging-create";
        try
        {
            Directory.CreateDirectory(stagingDirectory);
            RejectReparseAncestors(
                stagingDirectory,
                "backup.staging_reparse");
            phase = "preparing";
            var durableMembers =
                new List<UserDataBackupDurableMember>();
            phase = "database-backup";
            string databaseDirectory = Path.Combine(stagingDirectory, "database");
            Directory.CreateDirectory(databaseDirectory);
            string stagedDatabase = Path.Combine(
                stagingDirectory,
                stagedDatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
            stagedDatabase =
                UserDataBackupOwnedPathPolicy.RequireContainedFile(
                    stagingDirectory,
                    stagedDatabase,
                    nameof(stagedDatabaseRelativePath));
            await SqliteDatabaseBackupEngine.CaptureAsync(
                sourceDatabase,
                stagedDatabase,
                cancellationToken);
            RejectStagedSidecars(stagedDatabase);

            phase = "database-validation";
            StagedBackupValidation validation = await _validator.ValidateAsync(
                stagedDatabase,
                cancellationToken);
            phase = "root-inventory";
            UserDataBackupRootMapping[] roots = BuildRootMappings(
                sourceDataRoot,
                validation.SettingsRoots,
                request.AdditionalRoots);
            string[] rootPaths = roots
                .Where(root => root.NormalizedPath is not null)
                .Select(root => root.NormalizedPath!)
                .ToArray();
            RejectDestinationInsideRoots(
                rootPaths,
                finalDirectory,
                stagingDirectory);
            IReadOnlyDictionary<string, string?> availableRoots = roots
                .ToDictionary(
                    root => root.RootKey,
                    root => root.NormalizedPath,
                    StringComparer.OrdinalIgnoreCase);

            phase = "ui-preferences";
            UserDataBackupUiPreferencesManifest uiPreferences =
                await _uiPreferencesCapturer.CaptureAsync(
                    sourceDataRoot,
                    stagingDirectory,
                    cancellationToken);

            phase = "originals";
            UserDataBackupOriginalCollection originalCollection =
                request.IncludeOriginals
                    ? await _originalFileCollector.CollectAsync(
                        stagingDirectory,
                        availableRoots,
                        originalSelections,
                        cancellationToken)
                    : new UserDataBackupOriginalCollection([], []);
            if (request.IncludeOriginals)
            {
                HashSet<string> selectedRootKeys = originalSelections
                    .Select(selection => selection.RootKey)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                roots = roots
                    .Select(root => root with
                    {
                        OriginalsIncluded = selectedRootKeys.Contains(root.RootKey)
                    })
                    .ToArray();
            }

            phase = "manifest";
            string sourceSpaceState = request.SourceSpaceState switch
            {
                UserDataBackupSourceSpaceState.LegacyUnassigned =>
                    "legacy-unassigned",
                UserDataBackupSourceSpaceState.Assigned => "assigned",
                _ => throw new UserDataBackupException(
                    "backup.space_state_invalid",
                    "The backup source space state is invalid.")
            };
            bool metadataComplete =
                uiPreferences.State is not
                    (UserDataBackupUiPreferencesState.Unreadable
                        or UserDataBackupUiPreferencesState.Oversized);
            string completeness = request.IncludeOriginals
                ? metadataComplete && originalCollection.Complete
                    ? UserDataBackupCompleteness.CompleteWithOriginals
                    : UserDataBackupCompleteness.PartialWithOriginals
                : metadataComplete
                    ? UserDataBackupCompleteness.CompletePersistentMetadata
                    : UserDataBackupCompleteness.PartialPersistentMetadata;
            string[] excludedScopes = request.IncludeOriginals
                ? [
                    "logs",
                    "rebuildable-caches",
                    "temporary-processing-files",
                    "ui-automation-evidence",
                    "credentials-and-secrets"
                ]
                : [
                    "logs",
                    "rebuildable-caches",
                    "temporary-processing-files",
                    "ui-automation-evidence",
                    "credentials-and-secrets",
                    "originals"
                ];
            var manifest = new UserDataBackupManifest(
                UserDataBackupSchema.Name,
                UserDataBackupSchema.Version,
                backupId,
                completeness,
                OriginalsIncluded: request.IncludeOriginals,
                _timeProvider.GetUtcNow(),
                typeof(SqliteUserDataBackupService).Assembly
                    .GetName().Version?.ToString() ?? "unknown",
                request.ProductVersion,
                sourceSpaceState,
                sourceSpaceId,
                new UserDataBackupDatabaseManifest(
                    stagedDatabaseRelativePath,
                    validation.ByteLength,
                    validation.Sha256,
                    validation.TableNames,
                    validation.AppliedMigrations),
                roots,
                Originals: originalCollection.Members,
                excludedScopes,
                validation.TaskStateSummary,
                validation.IntegrityCheck,
                validation.ForeignKeyCheck,
                uiPreferences,
                originalCollection.Issues);

            if (request.SourceSpaceState
                == UserDataBackupSourceSpaceState.Assigned)
            {
                phase = "space-descriptor";
                durableMembers.Add(
                    await _spaceDescriptorCollector.CaptureAsync(
                        sourceDataRoot,
                        stagingDirectory,
                        assignedSpaceId!.Value,
                        cancellationToken));
            }

            if (uiPreferences.State
                == UserDataBackupUiPreferencesState.Included)
            {
                durableMembers.Add(
                    new UserDataBackupDurableMember(
                        UserDataBackupDurableRole.UiPreferences,
                        UserDataBackupDurableStoredPath.UiPreferences,
                        UserDataBackupDurableRestorePath.UiPreferences,
                        uiPreferences.ByteLength!.Value,
                        uiPreferences.Sha256!));
            }

            manifest = manifest with
            {
                DurableMembers = durableMembers.ToArray()
            };

            IReadOnlyList<string> manifestErrors =
                UserDataBackupManifestValidator.Validate(manifest);
            if (manifestErrors.Count > 0)
            {
                throw new UserDataBackupException(
                    "backup.manifest_invalid",
                    string.Join(", ", manifestErrors));
            }

            byte[] manifestBytes = UserDataBackupManifestJson.Serialize(manifest);
            UserDataBackupManifestJson.EnsureInspectable(manifestBytes);
            string manifestPath = Path.Combine(stagingDirectory, "manifest.json");
            string checksumPath = Path.Combine(
                stagingDirectory,
                "manifest.sha256");
            string manifestSha256 = Convert.ToHexString(
                SHA256.HashData(manifestBytes));
            await File.WriteAllBytesAsync(
                manifestPath,
                manifestBytes,
                cancellationToken);
            await File.WriteAllTextAsync(
                checksumPath,
                $"{manifestSha256}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);

            phase = "publish";
            RejectReparseAncestors(
                stagingDirectory,
                "backup.staging_reparse");
            RejectReparseAncestors(
                destinationParent,
                "backup.destination_parent_reparse");
            Directory.Move(stagingDirectory, finalDirectory);
            return new UserDataBackupCreationResult(
                finalDirectory,
                Path.Combine(finalDirectory, "manifest.json"),
                Path.Combine(finalDirectory, "manifest.sha256"),
                manifestSha256,
                manifest);
        }
        catch (Exception exception)
        {
            UserDataBackupWriteFailureData.Attach(
                exception,
                new UserDataBackupWriteFailure(
                    phase,
                    backupId,
                    destinationParent,
                    stagingDirectory,
                    finalDirectory,
                    StagingDirectoryCreated:
                        Directory.Exists(stagingDirectory),
                    FinalPublished: false));
            await TryWriteFailureReceiptAsync(
                stagingDirectory,
                backupId,
                phase,
                exception);
            throw;
        }
    }

    public Task<UserDataBackupInspection> InspectAsync(
        string backupManifestPath,
        CancellationToken cancellationToken) =>
        _inspector.InspectAsync(backupManifestPath, cancellationToken);

    private UserDataBackupRootMapping[] BuildRootMappings(
        string sourceDataRoot,
        IReadOnlyList<UserDataBackupRootReference> settingsRoots,
        IReadOnlyList<UserDataBackupRootReference> additionalRoots)
    {
        var roots = new Dictionary<string, string?>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["data"] = sourceDataRoot
        };
        AddRoots(roots, settingsRoots);
        AddRoots(roots, additionalRoots);

        return roots
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair =>
            {
                string? normalizedPath = NormalizeOptionalPath(pair.Value);
                string state = string.IsNullOrWhiteSpace(pair.Value)
                    ? UserDataBackupRootState.NotConfigured
                    : normalizedPath is null
                        ? UserDataBackupRootState.Unknown
                        : ResolveRootState(normalizedPath);
                return new UserDataBackupRootMapping(
                    pair.Key,
                    normalizedPath,
                    state,
                    OriginalsIncluded: false);
            })
            .ToArray();
    }

    private static void AddRoots(
        IDictionary<string, string?> target,
        IReadOnlyList<UserDataBackupRootReference> roots)
    {
        foreach (UserDataBackupRootReference root in roots)
        {
            if (!UserDataBackupOwnedPathPolicy.IsSafeRootKey(root.RootKey))
            {
                throw new UserDataBackupException(
                    "backup.root_key_invalid",
                    $"The backup root key '{root.RootKey}' is invalid.");
            }

            if (!target.TryAdd(root.RootKey, root.Path))
            {
                throw new UserDataBackupException(
                    "backup.root_key_duplicate",
                    $"The backup root key '{root.RootKey}' is duplicated.");
            }
        }
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private string ResolveRootState(string canonicalPath)
    {
        try
        {
            if (HasReparsePoint(canonicalPath))
            {
                return UserDataBackupRootState.ReparsePoint;
            }

            using RootIdentityProbeResult probe =
                _rootIdentityProbe.Probe(canonicalPath);
            return probe.State switch
            {
                RootIdentityProbeState.VerifiedExistingDirectory =>
                    UserDataBackupRootState.Available,
                RootIdentityProbeState.NotFound =>
                    UserDataBackupRootState.Missing,
                _ => UserDataBackupRootState.Unknown
            };
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return UserDataBackupRootState.Unreadable;
        }
    }

    private static string? NormalizeSourceSpaceIdentity(
        UserDataBackupCreateRequest request)
    {
        if (request.SourceSpaceState
            == UserDataBackupSourceSpaceState.LegacyUnassigned)
        {
            if (request.SourceSpaceId is not null)
            {
                throw new UserDataBackupException(
                    "backup.legacy_space_id_forbidden",
                    "A legacy-unassigned backup cannot carry a SpaceId.");
            }

            return null;
        }

        if (!Guid.TryParse(request.SourceSpaceId, out Guid spaceId)
            || spaceId == Guid.Empty)
        {
            throw new UserDataBackupException(
                "backup.space_id_invalid",
                "An assigned space backup requires a non-empty SpaceId.");
        }

        return spaceId.ToString("D");
    }

    private static void RejectDestinationInsideRoots(
        IEnumerable<string> roots,
        params string[] destinations)
    {
        string[] canonicalRoots = roots
            .Select(root => UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                root,
                nameof(roots)))
            .ToArray();
        foreach (string destination in destinations)
        {
            if (canonicalRoots.Any(root =>
                    UserDataBackupOwnedPathPolicy.IsWithin(root, destination)))
            {
                throw new UserDataBackupException(
                    "backup.destination_inside_source",
                    "The backup destination must be outside all source roots.");
            }
        }
    }

    private static void RejectStagedSidecars(string stagedDatabase)
    {
        if (File.Exists($"{stagedDatabase}-wal")
            || File.Exists($"{stagedDatabase}-shm")
            || File.Exists($"{stagedDatabase}-journal"))
        {
            throw new UserDataBackupException(
                "backup.staged_database_sidecar",
                "The staged database unexpectedly has a journal sidecar.");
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

    private static void RejectReparseAncestors(string path, string code)
    {
        try
        {
            if (HasReparsePoint(path))
            {
                throw new UserDataBackupException(
                    code,
                    "The backup path has a reparse-point ancestor.");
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
                code,
                "The backup source path is unavailable.",
                exception);
        }
    }

    private async Task TryWriteFailureReceiptAsync(
        string stagingDirectory,
        Guid backupId,
        string phase,
        Exception exception)
    {
        try
        {
            if (!Directory.Exists(stagingDirectory))
            {
                return;
            }

            RejectReparseAncestors(stagingDirectory, "backup.staging_reparse");
            var receipt = new
            {
                schema = "tracefold-user-data-backup-failure",
                schemaVersion = 1,
                backupId,
                status = exception is OperationCanceledException
                    ? "cancelled-before-publish"
                    : "failed-before-publish",
                phase,
                errorCode = exception is UserDataBackupException backupException
                    ? backupException.Code
                    : "backup.unhandled_failure",
                errorType = exception.GetType().FullName,
                createdAtUtc = _timeProvider.GetUtcNow()
            };
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(
                receipt,
                new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllBytesAsync(
                Path.Combine(stagingDirectory, "failure.json"),
                json,
                CancellationToken.None);
        }
        catch (Exception receiptException) when (
            receiptException is IOException
            or UnauthorizedAccessException
            or UserDataBackupException)
        {
            // The original failure remains primary; the owned staging leaf is retained.
        }
    }
}
