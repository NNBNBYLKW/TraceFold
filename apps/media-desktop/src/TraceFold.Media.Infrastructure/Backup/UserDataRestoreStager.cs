using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class UserDataRestoreStager : IUserDataRestoreStager
{
    private const long MaximumChecksumBytes = 256;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    private readonly IUserDataBackupService _backupService;
    private readonly SqliteStagedBackupValidator _validator;
    private readonly IUserDataRestoreSanitizer _sanitizer;
    private readonly IRootIdentityProbe _rootIdentityProbe;

    public UserDataRestoreStager(
        IUserDataBackupService backupService,
        SqliteStagedBackupValidator? validator = null,
        IRootIdentityProbe? rootIdentityProbe = null,
        IUserDataRestoreSanitizer? sanitizer = null)
    {
        _backupService = backupService
            ?? throw new ArgumentNullException(nameof(backupService));
        _validator = validator ?? new SqliteStagedBackupValidator();
        _sanitizer = sanitizer ?? new SqliteStagedRestoreSanitizer();
        _rootIdentityProbe =
            rootIdentityProbe ?? new Win32RootIdentityResolver();
    }

    public async Task<UserDataRestorePreview> StageAsync(
        UserDataRestoreStageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        UserDataBackupInspection inspection =
            await _backupService.InspectAsync(
                request.BackupManifestPath,
                cancellationToken);
        string stagingParent =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                request.StagingParentDirectory,
                nameof(request.StagingParentDirectory));
        if (!Directory.Exists(stagingParent))
        {
            throw Invalid(
                "restore.staging_parent_missing",
                "The restore staging parent does not exist.");
        }

        RejectReparseAncestors(
            stagingParent,
            "restore.staging_parent_reparse");
        string stagingDirectory =
            UserDataBackupOwnedPathPolicy.RequireDirectChild(
                stagingParent,
                request.StagingDirectoryName,
                nameof(request.StagingDirectoryName));
        using PhysicalBoundaryGuard physicalBoundary =
            AcquirePhysicalBoundary(
                inspection,
                stagingParent,
                request.StagingDirectoryName,
                await ProveLegacyNotConfiguredRootsAsync(
                    inspection,
                    cancellationToken));
        if (UserDataBackupOwnedPathPolicy.IsWithin(
                inspection.BackupDirectory,
                stagingDirectory)
            || inspection.Manifest.RootMappings
                .Where(mapping => mapping.NormalizedPath is not null)
                .Any(mapping => UserDataBackupOwnedPathPolicy.IsWithin(
                    mapping.NormalizedPath!,
                    stagingDirectory)))
        {
            throw Invalid(
                "restore.staging_inside_live_or_backup",
                "Restore staging must be outside the backup and every mapped live root.");
        }

        bool stagingOwned = false;
        string phase = "staging-created";
        try
        {
            var durableMemberMappings =
                new List<UserDataRestoreDurableMember>();
            RejectReparseAncestors(
                stagingDirectory,
                "restore.staging_reparse");
            CreateOwnedDirectoryExclusive(stagingDirectory);
            stagingOwned = true;
            RejectReparseAncestors(
                stagingDirectory,
                "restore.staging_reparse");

            phase = "manifest-copy";
            string stagedManifestPath = CopyIntoStaging(
                inspection.ManifestPath,
                stagingDirectory,
                "backup/manifest.json");
            await CopyAndVerifyAsync(
                inspection.ManifestPath,
                stagedManifestPath,
                new FileInfo(inspection.ManifestPath).Length,
                inspection.ManifestSha256,
                cancellationToken);
            string stagedChecksumPath = CopyIntoStaging(
                inspection.ManifestChecksumPath,
                stagingDirectory,
                "backup/manifest.sha256");
            await CopyAndVerifyAsync(
                inspection.ManifestChecksumPath,
                stagedChecksumPath,
                expectedByteLength: null,
                expectedSha256: null,
                cancellationToken: cancellationToken);

            phase = "database-copy";
            string stagedDatabasePath = CopyIntoStaging(
                inspection.DatabasePath,
                stagingDirectory,
                inspection.Manifest.Database.RelativePath);
            await CopyAndVerifyAsync(
                inspection.DatabasePath,
                stagedDatabasePath,
                inspection.Manifest.Database.ByteLength,
                inspection.Manifest.Database.Sha256,
                cancellationToken);

            phase = "durable-member-copy";
            foreach (UserDataBackupDurableMember member
                     in inspection.Manifest.DurableMembers ?? [])
            {
                string sourceMember = Path.Combine(
                    inspection.BackupDirectory,
                    member.StoredRelativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar));
                string stagedRelativePath =
                    $"restore/{member.RestoreRelativePath}";
                string stagedMember = CopyIntoStaging(
                    sourceMember,
                    stagingDirectory,
                    stagedRelativePath);
                await CopyAndVerifyAsync(
                    sourceMember,
                    stagedMember,
                    member.ByteLength,
                    member.Sha256,
                    cancellationToken);
                durableMemberMappings.Add(
                    new UserDataRestoreDurableMember(
                        member.Role,
                        member.StoredRelativePath,
                        member.RestoreRelativePath,
                        stagedMember,
                        member.ByteLength,
                        member.Sha256));
            }

            phase = "originals-copy";
            foreach (UserDataBackupOriginalMember original
                     in inspection.Manifest.Originals)
            {
                string storedRelativePath =
                    UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                        original.RootKey,
                        original.RelativePath);
                string sourceOriginal = Path.Combine(
                    inspection.BackupDirectory,
                    storedRelativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar));
                string stagedOriginal = CopyIntoStaging(
                    sourceOriginal,
                    stagingDirectory,
                    storedRelativePath);
                await CopyAndVerifyAsync(
                    sourceOriginal,
                    stagedOriginal,
                    original.ByteLength,
                    original.Sha256,
                    cancellationToken);
            }

            phase = "database-migrate";
            await MigrateStagedDatabaseAsync(
                stagedDatabasePath,
                cancellationToken);
            await NormalizeStagedJournalAsync(
                stagedDatabasePath,
                cancellationToken);
            RejectStagedSidecars(stagedDatabasePath);

            phase = "database-validate-migrated";
            StagedBackupValidation migratedValidation =
                await _validator.ValidateAsync(
                    stagedDatabasePath,
                    cancellationToken);
            RejectStagedSidecars(stagedDatabasePath);
            if (!migratedValidation.IntegrityCheck.Passed
                || !migratedValidation.ForeignKeyCheck.Passed)
            {
                throw Invalid(
                    "restore.staged_database_invalid",
                    "The migrated restore database did not pass validation.");
            }

            phase = "database-sanitize";
            string managedSpaceRoot = Path.Combine(
                stagingDirectory,
                "restore");
            UserDataRestoreSanitizationResult sanitization =
                await _sanitizer.SanitizeAsync(
                    stagedDatabasePath,
                    managedSpaceRoot,
                    cancellationToken);
            RejectStagedSidecars(stagedDatabasePath);

            phase = "database-validate-final";
            StagedBackupValidation validation =
                await _validator.ValidateAsync(
                    stagedDatabasePath,
                    cancellationToken);
            RejectStagedSidecars(stagedDatabasePath);
            if (!validation.IntegrityCheck.Passed
                || !validation.ForeignKeyCheck.Passed)
            {
                throw Invalid(
                    "restore.staged_database_invalid",
                    "The sanitized restore database did not pass validation.");
            }

            phase = "manifest-checksum";
            string stagedManifestSha256 = await ComputeSha256Async(
                stagedManifestPath,
                cancellationToken);
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    stagedManifestSha256,
                    inspection.ManifestSha256))
            {
                throw Invalid(
                    "restore.staged_manifest_identity",
                    "The staged manifest no longer matches the inspected manifest.");
            }

            await VerifyManifestChecksumAsync(
                stagedChecksumPath,
                stagedManifestSha256,
                cancellationToken);

            return new UserDataRestorePreview(
                UserDataRestoreStageState.PreviewReady,
                stagingDirectory,
                stagedManifestPath,
                stagedChecksumPath,
                stagedDatabasePath,
                inspection.Manifest.Database.Sha256,
                inspection.Manifest.Database.ByteLength,
                validation.Sha256,
                validation.ByteLength,
                inspection.Manifest,
                [
                    .. inspection.Checks,
                    new UserDataBackupCheckResult(
                        "restore_database_copy",
                        true,
                        "copy identity verified"),
                    new UserDataBackupCheckResult(
                        "restore_manifest_checksum",
                        true,
                        "staged checksum matches the staged manifest"),
                    new UserDataBackupCheckResult(
                        "restore_durable_members",
                        true,
                        $"{durableMemberMappings.Count} copied with explicit restore mapping"),
                    new UserDataBackupCheckResult(
                        "restore_database_sanitization",
                        true,
                        sanitization.RequiresReconfirmation.Length == 0
                            ? "executable state neutralized; no legacy intent remained"
                            : "executable state neutralized; explicit reconfirmation required"),
                    validation.IntegrityCheck,
                    validation.ForeignKeyCheck
                ],
                RequiresSanitization: false,
                ApplyBlocked: true,
                SanitizationDetails:
                    "The staged database is sanitized. Restored automatic scanning is disabled; "
                    + "task, ingest, cleanup, and conflict intents require explicit reconfirmation. "
                    + $"Reconfirmation records: {sanitization.RequiresReconfirmation.Length}.",
                DurableMembers: durableMemberMappings.ToArray(),
                ManagedSpaceRoot: managedSpaceRoot,
                SanitizationState: sanitization.State,
                RequiresReconfirmation:
                    sanitization.RequiresReconfirmation.Length > 0,
                Sanitization: sanitization);
        }
        catch (Exception exception)
        {
            if (stagingOwned)
            {
                await TryWriteFailureReceiptAsync(
                    stagingDirectory,
                    phase,
                    exception);
            }

            throw;
        }
    }

    private static string CopyIntoStaging(
        string sourcePath,
        string stagingDirectory,
        string relativePath)
    {
        string destinationPath =
            UserDataBackupOwnedPathPolicy.RequireContainedFile(
                stagingDirectory,
                Path.Combine(
                    stagingDirectory,
                    relativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar)),
                nameof(relativePath));
        string? destinationDirectory =
            Path.GetDirectoryName(destinationPath)
            ?? throw Invalid(
                "restore.staging_destination",
                "The restore staging destination has no parent directory.");
        RejectReparseAncestors(
            destinationDirectory,
            "restore.staging_destination_reparse");
        Directory.CreateDirectory(destinationDirectory);
        RejectReparseAncestors(
            destinationDirectory,
            "restore.staging_destination_reparse");
        return destinationPath;
    }

    private static void CreateOwnedDirectoryExclusive(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw Invalid(
                "restore.staging_platform",
                "Exclusive restore staging requires Windows.");
        }

        if (!CreateDirectoryW(path, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is ErrorAlreadyExists or ErrorFileExists)
            {
                throw Invalid(
                    "restore.staging_exists",
                    "The restore staging directory already exists.");
            }

            throw new UserDataBackupException(
                "restore.staging_create",
                $"The restore staging directory could not be created (Win32 {error}).");
        }
    }

    private async Task<IReadOnlySet<string>>
        ProveLegacyNotConfiguredRootsAsync(
            UserDataBackupInspection inspection,
            CancellationToken cancellationToken)
    {
        if (inspection.Manifest.SchemaVersion
            != UserDataBackupSchema.LegacyVersion)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        string[] candidates = inspection.Manifest.RootMappings
            .Where(mapping =>
                mapping.NormalizedPath is null
                && mapping.State == UserDataBackupRootState.Unknown)
            .Select(mapping => mapping.RootKey)
            .ToArray();
        if (candidates.Length == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        await using FileStream evidenceGuard =
            AcquireLegacyRootEvidenceGuard(inspection.DatabasePath);
        StagedBackupValidation evidence =
            await _validator.ValidateAsync(
                inspection.DatabasePath,
                cancellationToken);
        if (evidence.ByteLength != inspection.Manifest.Database.ByteLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                evidence.Sha256,
                inspection.Manifest.Database.Sha256))
        {
            throw Invalid(
                "restore.legacy_root_evidence_identity",
                "The legacy root evidence does not match the inspected database.");
        }

        Dictionary<string, string> rawRoots = evidence.SettingsRoots
            .ToDictionary(
                root => root.RootKey,
                root => root.Path,
                StringComparer.OrdinalIgnoreCase);
        return candidates
            .Where(rootKey =>
                rawRoots.TryGetValue(rootKey, out string? rawPath)
                && StringComparer.Ordinal.Equals(
                    rawPath,
                    string.Empty))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static FileStream AcquireLegacyRootEvidenceGuard(
        string databasePath)
    {
        try
        {
            return new FileStream(
                databasePath,
                new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.Read,
                    Options = FileOptions.RandomAccess
                });
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new UserDataBackupException(
                "restore.legacy_root_evidence_guard",
                "The legacy root evidence database could not be held read-only.",
                exception);
        }
    }

    private PhysicalBoundaryGuard AcquirePhysicalBoundary(
        UserDataBackupInspection inspection,
        string stagingParent,
        string stagingDirectoryName,
        IReadOnlySet<string> provenLegacyNotConfiguredRoots)
    {
        var probes = new List<RootIdentityProbeResult>();
        try
        {
            RootIdentitySnapshot stagingParentSnapshot =
                ResolveVerifiedDirectory(stagingParent, probes);
            RootIdentitySnapshot backupSnapshot =
                ResolveVerifiedDirectory(
                    inspection.BackupDirectory,
                    probes);
            string canonicalStagingLeaf = Path.Combine(
                stagingParentSnapshot.CanonicalPath,
                stagingDirectoryName);
            if (PathsOverlap(
                    backupSnapshot.CanonicalPath,
                    canonicalStagingLeaf))
            {
                throw Invalid(
                    "restore.staging_physically_inside_live_or_backup",
                    "The restore staging leaf overlaps the backup by physical identity.");
            }

            foreach (UserDataBackupRootMapping mapping
                     in inspection.Manifest.RootMappings)
            {
                if (mapping.NormalizedPath is null)
                {
                    if ((inspection.Manifest.SchemaVersion
                            == UserDataBackupSchema.Version
                            && mapping.State
                                == UserDataBackupRootState.NotConfigured)
                        || (inspection.Manifest.SchemaVersion
                                == UserDataBackupSchema.LegacyVersion
                            && provenLegacyNotConfiguredRoots.Contains(
                                mapping.RootKey)))
                    {
                        continue;
                    }

                    throw Invalid(
                        "restore.physical_identity_unknown",
                        "A mapped live root has no path but is not explicitly not-configured.");
                }

                string rootPath = ResolveLiveRootBoundary(
                    mapping.NormalizedPath,
                    probes);
                if (PathsOverlap(rootPath, canonicalStagingLeaf))
                {
                    throw Invalid(
                        "restore.staging_physically_inside_live_or_backup",
                        "The restore staging leaf overlaps a mapped live root by physical identity.");
                }
            }

            return new PhysicalBoundaryGuard(probes);
        }
        catch (UserDataBackupException)
        {
            DisposeProbes(probes);
            throw;
        }
        catch (SpaceClaimException exception)
        {
            DisposeProbes(probes);
            throw new UserDataBackupException(
                "restore.physical_identity_unavailable",
                "The restore physical-path boundary could not be proven.",
                exception);
        }
        catch
        {
            DisposeProbes(probes);
            throw;
        }
    }

    private RootIdentitySnapshot ResolveVerifiedDirectory(
        string path,
        ICollection<RootIdentityProbeResult> probes)
    {
        RootIdentityProbeResult probe = _rootIdentityProbe.Probe(path);
        if (probe.State == RootIdentityProbeState.VerifiedExistingDirectory
            && probe.Handle is { Snapshot.AncestryVerified: true })
        {
            probes.Add(probe);
            return probe.Handle.Snapshot;
        }

        Exception? error = probe.Error;
        RootIdentityProbeState state = probe.State;
        probe.Dispose();
        throw new UserDataBackupException(
            state == RootIdentityProbeState.NotFound
                ? "restore.physical_identity_unavailable"
                : "restore.physical_identity_unknown",
            "An existing restore boundary directory has no verified identity.",
            error ?? new InvalidOperationException(
                "space.identity_probe_missing_evidence"));
    }

    private string ResolveLiveRootBoundary(
        string path,
        ICollection<RootIdentityProbeResult> probes)
    {
        string current =
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string missingSuffix = string.Empty;
        Exception? firstNotFound = null;
        while (true)
        {
            RootIdentityProbeResult probe = _rootIdentityProbe.Probe(current);
            if (probe.State
                == RootIdentityProbeState.VerifiedExistingDirectory)
            {
                if (probe.Handle is not { Snapshot.AncestryVerified: true })
                {
                    Exception? ancestryError = probe.Error;
                    probe.Dispose();
                    throw new UserDataBackupException(
                        "restore.physical_identity_unknown",
                        "The nearest existing live-root ancestor has no verified identity.",
                        ancestryError ?? new InvalidOperationException(
                            "space.identity_probe_missing_ancestry"));
                }

                probes.Add(probe);
                return missingSuffix.Length == 0
                    ? probe.Handle.Snapshot.CanonicalPath
                    : Path.Combine(
                        probe.Handle.Snapshot.CanonicalPath,
                        missingSuffix);
            }

            if (probe.State != RootIdentityProbeState.NotFound)
            {
                Exception? error = probe.Error;
                probe.Dispose();
                throw new UserDataBackupException(
                    "restore.physical_identity_unknown",
                    "The restore live-root identity could not be classified.",
                    error ?? new InvalidOperationException(
                        "space.identity_probe_missing_evidence"));
            }

            firstNotFound ??= probe.Error;
            probe.Dispose();
            string? parent =
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            string component = Path.GetFileName(current);
            if (string.IsNullOrWhiteSpace(parent)
                || string.IsNullOrEmpty(component)
                || StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(parent),
                    Path.TrimEndingDirectorySeparator(current)))
            {
                throw new UserDataBackupException(
                    "restore.physical_identity_root_not_found",
                    "No existing ancestor identity was found for a mapped live root.",
                    firstNotFound ?? new InvalidOperationException(
                        "space.identity_probe_not_found"));
            }

            missingSuffix = missingSuffix.Length == 0
                ? component
                : Path.Combine(component, missingSuffix);
            current = parent;
        }
    }

    private static bool PathsOverlap(
        string rootDirectory,
        string candidatePath)
    {
        string normalizedRoot =
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        string normalizedCandidate =
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        return StringComparer.OrdinalIgnoreCase.Equals(
                normalizedRoot,
                normalizedCandidate)
            || UserDataBackupOwnedPathPolicy.IsWithin(
                normalizedRoot,
                normalizedCandidate)
            || UserDataBackupOwnedPathPolicy.IsWithin(
                normalizedCandidate,
                normalizedRoot);
    }

    private static void DisposeProbes(
        IEnumerable<RootIdentityProbeResult> probes)
    {
        foreach (RootIdentityProbeResult probe in probes)
        {
            probe.Dispose();
        }
    }

    private static async Task CopyAndVerifyAsync(
        string sourcePath,
        string destinationPath,
        long? expectedByteLength,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        RejectReparseAncestors(
            sourcePath,
            "restore.source_reparse");
        var sourceInfo = new FileInfo(sourcePath);
        if (!sourceInfo.Exists
            || sourceInfo.Attributes.HasFlag(FileAttributes.Directory))
        {
            throw Invalid(
                "restore.source_missing",
                "A restore source member is missing.");
        }

        if (expectedByteLength is not null
            && sourceInfo.Length != expectedByteLength.Value)
        {
            throw Invalid(
                "restore.source_size",
                "A restore source member changed size.");
        }

        string sourceSha256 = await ComputeSha256Async(
            sourcePath,
            cancellationToken);
        if (expectedSha256 is not null
            && !StringComparer.OrdinalIgnoreCase.Equals(
                sourceSha256,
                expectedSha256))
        {
            throw Invalid(
                "restore.source_identity",
                "A restore source member does not match its manifest identity.");
        }

        bool destinationCreated = false;
        try
        {
            await using var source = new FileStream(
                sourcePath,
                new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.Read,
                    Options = FileOptions.Asynchronous
                        | FileOptions.SequentialScan
                });
            await using var destination = new FileStream(
                destinationPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous
                        | FileOptions.SequentialScan
                });
            destinationCreated = true;
            await source.CopyToAsync(destination, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }
        catch
        {
            if (destinationCreated)
            {
                TryDelete(destinationPath);
            }

            throw;
        }

        var destinationInfo = new FileInfo(destinationPath);
        string destinationSha256 = await ComputeSha256Async(
            destinationPath,
            cancellationToken);
        if (destinationInfo.Length != sourceInfo.Length
            || !StringComparer.OrdinalIgnoreCase.Equals(
                destinationSha256,
                sourceSha256))
        {
            TryDelete(destinationPath);
            throw Invalid(
                "restore.copy_identity",
                "A copied restore member does not match its source.");
        }
    }

    private static async Task MigrateStagedDatabaseAsync(
        string stagedDatabasePath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = stagedDatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);
        await context.Database.MigrateAsync(cancellationToken);
    }

    private static async Task NormalizeStagedJournalAsync(
        string stagedDatabasePath,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = stagedDatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = DELETE";
        object? journalMode =
            await command.ExecuteScalarAsync(cancellationToken);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Convert.ToString(
                    journalMode,
                    System.Globalization.CultureInfo.InvariantCulture),
                "delete"))
        {
            throw Invalid(
                "restore.staged_journal_mode",
                "The restore database could not be normalized to standalone mode.");
        }
    }

    private static void RejectStagedSidecars(string stagedDatabasePath)
    {
        if (File.Exists($"{stagedDatabasePath}-wal")
            || File.Exists($"{stagedDatabasePath}-shm")
            || File.Exists($"{stagedDatabasePath}-journal"))
        {
            throw Invalid(
                "restore.staged_database_sidecar",
                "The restore database unexpectedly has a journal sidecar.");
        }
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
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static async Task VerifyManifestChecksumAsync(
        string checksumPath,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            checksumPath,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        if (stream.Length <= 0 || stream.Length > MaximumChecksumBytes)
        {
            throw Invalid(
                "restore.manifest_checksum_size",
                "The staged manifest checksum has an invalid size.");
        }

        byte[] bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        if (await stream.ReadAsync(
                new byte[1],
                cancellationToken) != 0)
        {
            throw Invalid(
                "restore.manifest_checksum_size",
                "The staged manifest checksum changed while it was read.");
        }

        string checksum = Encoding.UTF8.GetString(bytes).Trim();
        if (checksum.Length != 64
            || !checksum.All(Uri.IsHexDigit)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                checksum,
                expectedSha256))
        {
            throw Invalid(
                "restore.manifest_checksum_identity",
                "The staged checksum does not identify the staged manifest.");
        }
    }

    private async Task TryWriteFailureReceiptAsync(
        string stagingDirectory,
        string phase,
        Exception exception)
    {
        try
        {
            if (!Directory.Exists(stagingDirectory))
            {
                return;
            }

            RejectReparseAncestors(
                stagingDirectory,
                "restore.staging_reparse");
            var receipt = new
            {
                schema = "tracefold-user-data-restore-failure",
                schemaVersion = 1,
                status = exception is OperationCanceledException
                    ? "cancelled-before-switch"
                    : "failed-before-switch",
                phase,
                errorCode = exception is UserDataBackupException backupException
                    ? backupException.Code
                    : "restore.unhandled_failure",
                errorType = exception.GetType().FullName,
                createdAtUtc = DateTimeOffset.UtcNow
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
        }
    }

    private static void RejectReparseAncestors(
        string path,
        string errorCode)
    {
        try
        {
            if (HasReparsePoint(path))
            {
                throw Invalid(
                    errorCode,
                    "The restore path has a reparse-point ancestor.");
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
                "The restore path is unavailable.",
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

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new UserDataBackupException(
                "restore.copy_cleanup",
                "A failed restore copy could not be removed from staging.",
                exception);
        }
    }

    private static UserDataBackupException Invalid(
        string code,
        string message) =>
        new(code, message);

    private sealed class PhysicalBoundaryGuard(
        List<RootIdentityProbeResult> probes) : IDisposable
    {
        public void Dispose() =>
            DisposeProbes(probes);
    }

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateDirectoryW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(
        string pathName,
        IntPtr securityAttributes);
}
