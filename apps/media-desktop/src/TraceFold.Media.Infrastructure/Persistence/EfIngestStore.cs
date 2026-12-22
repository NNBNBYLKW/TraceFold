using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Comics;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfIngestStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory,
    ICbzArchiveReader? comicArchiveReader = null,
    IComicSourceReader? comicSourceReader = null)
    : IIngestStore, IIngestCleanupWorkStore,
        IExplicitComicFolderImportStore
{
    private const int ComicManifestVersion = 1;
    private const int MaximumPersistedMappingCandidates = 16_384;
    private const int MaximumCandidatesPerPreviousPage = 64;

    public async Task<IngestCandidate?> LoadCandidateAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        InboxItemRow? item = await context.InboxItems
            .AsNoTracking()
            .Include(row => row.SourceFiles)
            .Include(row => row.MetadataDraft)
            .SingleOrDefaultAsync(row => row.Id == inboxItemId, cancellationToken);
        if (item?.MetadataDraft is null)
        {
            return null;
        }

        Guid[] authors = await context.InboxDraftAuthors
            .AsNoTracking()
            .Where(row => row.InboxItemId == inboxItemId)
            .OrderBy(row => row.Ordinal)
            .Select(row => row.AuthorId)
            .ToArrayAsync(cancellationToken);
        Guid[] tags = await context.InboxDraftTags
            .AsNoTracking()
            .Where(row => row.InboxItemId == inboxItemId)
            .OrderBy(row => row.Ordinal)
            .Select(row => row.TagId)
            .ToArrayAsync(cancellationToken);
        return new IngestCandidate(
            item.Id,
            item.State,
            item.MediaKind,
            item.ActualFilename,
            item.RequiredCapability,
            item.SourceFiles
                .OrderByDescending(row => row.IsPrimary)
                .ThenBy(row => row.Filename, StringComparer.OrdinalIgnoreCase)
                .Select(row => new IngestSourceRecord(
                    row.NormalizedPath,
                    row.Size,
                    row.LastWriteTimeUtc,
                    row.IsPresent,
                    row.IsPrimary))
                .ToArray(),
            MetadataSelection.Create(
                item.MetadataDraft.DisplayName,
                authors,
                item.MetadataDraft.SeriesId,
                tags),
            item.MetadataDraft.Version);
    }

    public async Task<IngestOperationRecord?> FindActiveAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow[] rows = await context.IngestOperations
            .AsNoTracking()
            .Where(row => row.InboxItemId == inboxItemId)
            .ToArrayAsync(cancellationToken);
        IngestOperationRow? row = rows
            .OrderByDescending(item => item.ActiveInboxItemId.HasValue)
            .ThenByDescending(item => item.CreatedAtUtc)
            .FirstOrDefault();
        return row is null
            ? null
            : ToRecord(row);
    }

    public async Task<IngestOperationRecord> CreateAsync(
        IngestPreparation preparation,
        IngestExecutionPlan plan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        ArgumentNullException.ThrowIfNull(plan);
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        IngestOperationRow? existing = await context.IngestOperations
            .SingleOrDefaultAsync(
                row => row.ActiveInboxItemId == preparation.InboxItemId,
                cancellationToken);
        if (existing is not null)
        {
            return ToRecord(existing);
        }

        InboxItemRow item = await context.InboxItems.SingleAsync(
            row => row.Id == preparation.InboxItemId,
            cancellationToken);
        ConflictCaseRow? conflict = null;
        if (plan.Disposition == IngestDisposition.Create)
        {
            if (item.State != InboxItemState.ReadyToTag
                || plan.ConflictCaseId is not null
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    plan.RequestedTargetFilename,
                    preparation.TargetFilename))
            {
                throw new InvalidOperationException(
                    "Only a ready inbox item can begin an ordinary ingest operation.");
            }
        }
        else
        {
            if (item.State != InboxItemState.ConflictBlocked
                || plan.ConflictCaseId is not Guid conflictCaseId)
            {
                throw new InvalidOperationException(
                    "A resolved ingest requires one blocked conflict case.");
            }

            conflict = await context.ConflictCases
                .Include(row => row.Matches)
                .SingleOrDefaultAsync(
                    row => row.Id == conflictCaseId
                        && row.ActiveInboxItemId == preparation.InboxItemId
                        && row.OperationId == null,
                    cancellationToken);
            ValidateChosenPlan(conflict, plan);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? oldAssetSnapshotJson = null;
        if (plan.Disposition == IngestDisposition.ReplaceRegistered)
        {
            long expectedLifecycleVersion =
                plan.ReplacementLifecycleVersion
                ?? throw new InvalidOperationException(
                    "A registered replacement requires a lifecycle version.");
            if (expectedLifecycleVersion <= 0)
            {
                throw new InvalidOperationException(
                    "A registered replacement requires a positive lifecycle version.");
            }
            MediaAssetRow asset = await context.MediaAssets
                .AsNoTracking()
                .Include(row => row.Authors)
                .Include(row => row.Tags)
                .SingleAsync(
                    row => row.Id == plan.ReplacementAssetId,
                    cancellationToken);
            if (asset.LifecycleState != LibraryLifecycleState.Active
                || asset.MetadataVersion != plan.ReplacementMetadataVersion
                || asset.LifecycleVersion != expectedLifecycleVersion
                || plan.Target is null
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    asset.RelativePath,
                    plan.Target.RelativePath))
            {
                throw new InvalidOperationException(
                    "The registered replacement asset changed before ingest creation.");
            }

            oldAssetSnapshotJson = JsonSerializer.Serialize(
                OldAssetSnapshot.From(asset));
        }

        var row = new IngestOperationRow
        {
            Id = Guid.NewGuid(),
            InboxItemId = preparation.InboxItemId,
            InboxItem = item,
            ActiveInboxItemId = preparation.InboxItemId,
            Stage = IngestOperationStage.Created,
            Disposition = plan.Disposition,
            ConflictCaseId = plan.ConflictCaseId,
            SourcePath = preparation.Input.FullPath,
            SourceSize = preparation.Input.Size,
            SourceLastWriteTimeUtc = preparation.Input.LastWriteTimeUtc,
            SourceSha256 = preparation.Input.Sha256,
            TargetFilename = plan.RequestedTargetFilename,
            ReplacementAssetId = plan.ReplacementAssetId,
            ReplacementAssetMetadataVersion = plan.ReplacementMetadataVersion,
            ReplacementAssetLifecycleVersion =
                plan.ReplacementLifecycleVersion,
            ExpectedTargetRelativePath = plan.Target?.RelativePath,
            ExpectedTargetSize = plan.Target?.Size,
            ExpectedTargetLastWriteTimeUtc = plan.Target?.LastWriteTimeUtc,
            ExpectedTargetSha256 = plan.Target?.Sha256,
            BackupState = plan.Target is null
                ? IngestBackupState.NotRequired
                : IngestBackupState.Pending,
            OldAssetSnapshotJson = oldAssetSnapshotJson,
            CleanupAttemptCount = 0,
            MetadataSnapshotJson = JsonSerializer.Serialize(
                MetadataSnapshot.From(preparation)),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        item.State = InboxItemState.Ingesting;
        item.RequiredCapability = null;
        item.ErrorCode = null;
        item.IsRetryable = false;
        item.UpdatedAtUtc = now;
        SourceFileRow[] sources = await context.SourceFiles
            .Where(source => source.InboxItemId == preparation.InboxItemId)
            .ToArrayAsync(cancellationToken);
        foreach (IngestCleanupFile cleanupFile in preparation.Input.CleanupFiles
                     .Where(file => file.Kind == IngestCleanupKind.InboxSource))
        {
            SourceFileRow? source = sources.SingleOrDefault(row =>
                StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFullPath(row.NormalizedPath),
                    Path.GetFullPath(cleanupFile.FullPath)));
            if (source is not null)
            {
                source.Sha256 = cleanupFile.Sha256;
            }
        }

        context.IngestOperations.Add(row);
        context.IngestCleanupEntries.AddRange(
            preparation.Input.CleanupFiles.Select(
                (file, ordinal) => new IngestCleanupEntryRow
                {
                    Id = Guid.NewGuid(),
                    OperationId = row.Id,
                    Operation = row,
                    Ordinal = ordinal,
                    CleanupKind = file.Kind.ToString().ToLowerInvariant(),
                    ControlledPath = file.FullPath,
                    Size = file.Size,
                    Sha256 = file.Sha256.ToUpperInvariant()
                }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ToRecord(row);
        }
        catch (DbUpdateException error) when (IsUniqueConstraint(error))
        {
            await transaction.RollbackAsync(cancellationToken);
            await using MediaDesktopDbContext reload =
                await contextFactory.CreateDbContextAsync(cancellationToken);
            IngestOperationRow raced = await reload.IngestOperations
                .AsNoTracking()
                .SingleAsync(
                    operation => operation.ActiveInboxItemId == preparation.InboxItemId,
                    cancellationToken);
            return ToRecord(raced);
        }
    }

    public async Task<Guid> CreateDraftAsync(
        string displayName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(displayName)
            || displayName is "." or ".."
            || Path.IsPathRooted(displayName)
            || !StringComparer.Ordinal.Equals(
                Path.GetFileName(displayName),
                displayName)
            || displayName.IndexOfAny(
                Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(
                "A safe explicit comic display name is required.",
                nameof(displayName));
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var item = new InboxItemRow
        {
            Id = Guid.NewGuid(),
            State = InboxItemState.ReadyToTag,
            MediaKind = MediaKind.Comic,
            ActualFilename = displayName,
            GroupingRule =
                ExplicitComicFolderImportIdentity.GroupingRule,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        context.InboxItems.Add(item);
        context.MetadataDrafts.Add(new MetadataDraftRow
        {
            InboxItemId = item.Id,
            InboxItem = item,
            DisplayName = displayName,
            Version = 0,
            UpdatedAtUtc = now
        });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return item.Id;
    }

    public async Task DiscardDraftAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        if (inboxItemId == Guid.Empty)
            throw new ArgumentException(
                "An explicit comic draft id is required.",
                nameof(inboxItemId));

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        InboxItemRow? item = await context.InboxItems
            .Include(row => row.IngestOperations)
            .SingleOrDefaultAsync(
                row => row.Id == inboxItemId
                    && row.GroupingRule
                        == ExplicitComicFolderImportIdentity.GroupingRule,
                cancellationToken);
        if (item is null)
            return;
        if (item.IngestOperations.Count != 0)
            throw new InvalidOperationException(
                "An explicit comic draft with an ingest operation cannot be discarded.");

        context.InboxItems.Remove(item);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task MarkStagedAsync(
        Guid operationId,
        StagedFile staged,
        CancellationToken cancellationToken) =>
        AdvanceAsync(
            operationId,
            IngestOperationStage.Created,
            IngestOperationStage.Staged,
            row => row.StagedPath = staged.FullPath,
            cancellationToken);

    public async Task AssignComicSourceStagingAsync(
        Guid operationId,
        Guid stageOperationId,
        ComicSourceStagingKind stagingKind,
        CancellationToken cancellationToken)
    {
        if (stageOperationId == Guid.Empty
            || !Enum.IsDefined(stagingKind))
        {
            throw new ArgumentException(
                "A typed comic staging identity and kind are required.");
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(
                cancellationToken);
        IngestOperationRow operation =
            await context.IngestOperations.SingleAsync(
                row => row.Id == operationId,
                cancellationToken);
        if (operation.Stage != IngestOperationStage.Created)
            throw new InvalidOperationException(
                "A typed comic staging identity can only be assigned while the ingest operation is Created.");
        ComicSourceManifest manifest =
            ReadPersistedComicManifest(
                operation.MetadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The typed comic operation has no persisted manifest.");
        if (manifest.Kind != ComicSourceKind.ImageDirectory)
            throw new InvalidOperationException(
                "Only an image-directory operation can receive its staging identity.");

        Guid? existingStageId =
            ReadPersistedComicSourceStageOperationId(
                operation.MetadataSnapshotJson);
        ComicSourceStagingKind? existingKind =
            ReadPersistedComicSourceStagingKind(
                operation.MetadataSnapshotJson);
        if (existingStageId is not null
            || existingKind is not null)
        {
            if (existingStageId == stageOperationId
                && existingKind == stagingKind)
            {
                return;
            }

            throw new InvalidOperationException(
                "The typed comic operation already has a different staging identity.");
        }

        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                operation.MetadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        operation.MetadataSnapshotJson = JsonSerializer.Serialize(
            snapshot with
            {
                ExpectedComicSourceStageOperationId =
                    stageOperationId,
                ExpectedComicSourceStagingKind =
                    stagingKind.ToString()
            });
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task AssignComicSourceStagingAsync(
        Guid operationId,
        ComicSourcePreCopyRegistration registration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        string payloadRelativePath = Path.GetRelativePath(
            registration.StageRootPath,
            registration.PayloadPath);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                payloadRelativePath,
                "directory-payload"))
        {
            throw new ArgumentException(
                "The pre-copy staging payload must be the direct operation payload.");
        }
        if (registration.IngestOperationId != operationId)
        {
            throw new ArgumentException(
                "The pre-copy registration is not bound to the requested ingest operation.",
                nameof(registration));
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(
                cancellationToken);
        IngestOperationRow operation =
            await context.IngestOperations.SingleAsync(
                row => row.Id == operationId,
                cancellationToken);
        if (operation.Stage != IngestOperationStage.Created)
            throw new InvalidOperationException(
                "A pre-copy comic staging registration requires a Created ingest operation.");
        ComicSourceManifest expected =
            ReadPersistedComicManifest(
                operation.MetadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The typed comic operation has no persisted manifest.");
        if (expected.Kind != ComicSourceKind.ImageDirectory
            || registration.Manifest.Kind
                != ComicSourceKind.ImageDirectory
            || !ManifestPayloadsEqual(
                expected,
                registration.Manifest))
        {
            throw new InvalidOperationException(
                "The pre-copy registration manifest differs from the ingest operation.");
        }

        ComicSourcePreCopyRegistration? existingRegistration =
            ReadPersistedComicSourcePreCopyRegistration(
                operation.MetadataSnapshotJson);
        if (existingRegistration is not null)
        {
            if (PreCopyRegistrationsEqual(
                    existingRegistration,
                    registration))
            {
                return;
            }

            throw new InvalidOperationException(
                "The typed comic operation already has a different pre-copy staging registration.");
        }

        Guid? existingStageId =
            ReadPersistedComicSourceStageOperationId(
                operation.MetadataSnapshotJson);
        ComicSourceStagingKind? existingKind =
            ReadPersistedComicSourceStagingKind(
                operation.MetadataSnapshotJson);
        if (existingStageId is not null
            && existingStageId != registration.StageOperationId
            || existingKind is not null
            && existingKind != registration.StagingKind)
        {
            throw new InvalidOperationException(
                "The pre-copy registration conflicts with the persisted staging identity.");
        }

        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                operation.MetadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        operation.MetadataSnapshotJson = JsonSerializer.Serialize(
            snapshot with
            {
                ExpectedComicSourceStageOperationId =
                    registration.StageOperationId,
                ExpectedComicSourceStagingKind =
                    registration.StagingKind.ToString(),
                ComicSourcePreCopyRegistrationJson =
                    JsonSerializer.Serialize(
                        PersistedComicSourcePreCopyRegistration.From(
                            registration))
            });
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static bool PreCopyRegistrationsEqual(
        ComicSourcePreCopyRegistration first,
        ComicSourcePreCopyRegistration second) =>
        first.IngestOperationId == second.IngestOperationId
        && first.StageOperationId == second.StageOperationId
        && first.StagingKind == second.StagingKind
        && StringComparer.OrdinalIgnoreCase.Equals(
            first.StageRootPath,
            second.StageRootPath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            first.PayloadPath,
            second.PayloadPath)
        && first.StageRootIdentity == second.StageRootIdentity
        && first.PayloadIdentity == second.PayloadIdentity
        && ManifestPayloadsEqual(first.Manifest, second.Manifest);

    public async Task MarkBackupCreatedAsync(
        Guid operationId,
        ReplacementBackup backup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backup);
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.CleanupEntries)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.BackupState == IngestBackupState.Created)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    operation.BackupRelativePath,
                    backup.RelativePath)
                || operation.BackupSize != backup.Size
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    operation.BackupSha256,
                    backup.Sha256))
            {
                throw new InvalidOperationException(
                    "The persisted replacement backup has a different identity.");
            }

            return;
        }

        if (operation.Stage != IngestOperationStage.Staged
            || operation.BackupState != IngestBackupState.Pending)
        {
            throw new InvalidOperationException(
                "Only a staged replacement can persist its backup.");
        }

        operation.BackupState = IngestBackupState.Created;
        operation.BackupRelativePath = backup.RelativePath;
        operation.BackupSize = backup.Size;
        operation.BackupSha256 = backup.Sha256.ToUpperInvariant();
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        int nextOrdinal = operation.CleanupEntries.Count == 0
            ? 0
            : checked(operation.CleanupEntries.Max(entry => entry.Ordinal) + 1);
        var cleanupEntry = new IngestCleanupEntryRow
        {
            Id = Guid.NewGuid(),
            OperationId = operation.Id,
            Operation = operation,
            Ordinal = nextOrdinal,
            CleanupKind = IngestCleanupKind.ReplacementBackup
                .ToString()
                .ToLowerInvariant(),
            ControlledPath = backup.FullPath,
            Size = backup.Size,
            Sha256 = backup.Sha256.ToUpperInvariant()
        };
        context.IngestCleanupEntries.Add(cleanupEntry);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task MarkBackupRestoredAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.BackupState == IngestBackupState.Restored)
        {
            return;
        }

        if (operation.BackupState != IngestBackupState.Created)
        {
            throw new InvalidOperationException(
                "Only a verified replacement backup can be marked restored.");
        }

        operation.BackupState = IngestBackupState.Restored;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkRecoveryBlockedAsync(
        Guid operationId,
        string errorCode,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage == IngestOperationStage.RecoveryBlocked)
        {
            return;
        }

        if (operation.Stage is IngestOperationStage.Completed
            or IngestOperationStage.Failed)
        {
            throw new InvalidOperationException(
                "A terminal ingest operation cannot become recovery blocked.");
        }

        operation.RecoveryBlockedFromStage = operation.Stage;
        operation.Stage = IngestOperationStage.RecoveryBlocked;
        operation.ErrorCode = errorCode;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = InboxItemState.RecoveryBlocked;
        operation.InboxItem.RequiredCapability = null;
        operation.InboxItem.ErrorCode = errorCode;
        operation.InboxItem.IsRetryable = false;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> ReplacementAssetStillMatchesApprovalAsync(
        Guid operationId,
        IngestExecutionPlan plan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Disposition != IngestDisposition.ReplaceRegistered
            || plan.ConflictCaseId is not Guid conflictCaseId
            || plan.ReplacementAssetId is not Guid assetId
            || plan.ReplacementMetadataVersion is not long metadataVersion
            || plan.ReplacementLifecycleVersion is not long lifecycleVersion
            || lifecycleVersion <= 0
            || plan.Target is not LibraryFileSnapshot target)
        {
            return false;
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow? operation = await context.IngestOperations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.Id == operationId,
                cancellationToken);
        if (operation is null
            || operation.Stage is not
                (IngestOperationStage.Created or IngestOperationStage.Staged)
            || operation.Disposition != IngestDisposition.ReplaceRegistered
            || operation.ConflictCaseId != conflictCaseId
            || operation.ReplacementAssetId != assetId
            || operation.ReplacementAssetMetadataVersion != metadataVersion
            || operation.ReplacementAssetLifecycleVersion
                != lifecycleVersion
            || !StringComparer.OrdinalIgnoreCase.Equals(
                operation.TargetFilename,
                plan.RequestedTargetFilename)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                operation.ExpectedTargetRelativePath,
                target.RelativePath)
            || operation.ExpectedTargetSize != target.Size
            || operation.ExpectedTargetLastWriteTimeUtc
                != target.LastWriteTimeUtc
            || !StringComparer.OrdinalIgnoreCase.Equals(
                operation.ExpectedTargetSha256,
                target.Sha256))
        {
            return false;
        }

        MediaAssetRow? asset = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.Id == assetId,
                cancellationToken);
        return asset is not null
            && asset.LifecycleState == LibraryLifecycleState.Active
            && asset.LifecycleVersion == lifecycleVersion
            && asset.MetadataVersion == metadataVersion
            && StringComparer.OrdinalIgnoreCase.Equals(
                asset.RelativePath,
                target.RelativePath);
    }

    public async Task<bool> ReplacementDatabaseMatchesExpectedAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .AsNoTracking()
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage != IngestOperationStage.FileCommitted
            || operation.AssetId is not null
            || operation.BackupState != IngestBackupState.Created
            || string.IsNullOrWhiteSpace(operation.ExpectedTargetRelativePath))
        {
            return false;
        }

        if (operation.Disposition == IngestDisposition.ReplaceRegistered)
        {
            MediaAssetRow? asset = await context.MediaAssets
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.Id == operation.ReplacementAssetId,
                    cancellationToken);
            return asset is not null
                && operation.ReplacementAssetLifecycleVersion is > 0
                && asset.LifecycleState
                    == LibraryLifecycleState.Active
                && asset.LifecycleVersion
                    == operation.ReplacementAssetLifecycleVersion
                && asset.MetadataVersion
                    == operation.ReplacementAssetMetadataVersion
                && StringComparer.OrdinalIgnoreCase.Equals(
                    asset.RelativePath,
                    operation.ExpectedTargetRelativePath);
        }

        if (operation.Disposition != IngestDisposition.ReplaceUnregistered)
        {
            return false;
        }

        string normalized = operation.ExpectedTargetRelativePath.ToUpperInvariant();
        return !await context.MediaAssets
            .AsNoTracking()
            .AnyAsync(
                asset => asset.NormalizedRelativePath == normalized,
                cancellationToken);
    }

    public async Task<bool> OperationDatabaseHasNewVersionAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .AsNoTracking()
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.AssetId is not Guid assetId)
        {
            return false;
        }

        MediaAssetRow? asset = await context.MediaAssets
            .AsNoTracking()
            .Include(row => row.Authors)
            .Include(row => row.Tags)
            .SingleOrDefaultAsync(row => row.Id == assetId, cancellationToken);
        if (asset is null)
        {
            return false;
        }

        MetadataSnapshot? snapshot = JsonSerializer.Deserialize<MetadataSnapshot>(
            operation.MetadataSnapshotJson);
        if (snapshot is null)
        {
            return false;
        }

        long expectedMetadataVersion = operation.Disposition
            == IngestDisposition.ReplaceRegistered
                ? checked((operation.ReplacementAssetMetadataVersion ?? -2) + 1)
                : snapshot.MetadataVersion;
        return (operation.Disposition != IngestDisposition.ReplaceRegistered
                || operation.ReplacementAssetId == asset.Id)
            && (operation.Disposition != IngestDisposition.ReplaceRegistered
                || operation.ReplacementAssetLifecycleVersion is > 0
                    && asset.LifecycleState
                        == LibraryLifecycleState.Active
                    && asset.LifecycleVersion
                        == operation.ReplacementAssetLifecycleVersion)
            && StringComparer.OrdinalIgnoreCase.Equals(
                asset.RelativePath,
                operation.TargetFilename)
            && StringComparer.OrdinalIgnoreCase.Equals(
                asset.ActualFilename,
                operation.TargetFilename)
            && asset.Size == operation.SourceSize
            && StringComparer.OrdinalIgnoreCase.Equals(
                asset.Sha256,
                operation.SourceSha256)
            && asset.DisplayName == snapshot.DisplayName
            && asset.SeriesId == snapshot.SeriesId
            && asset.MetadataVersion == expectedMetadataVersion
            && asset.Authors
                .OrderBy(link => link.Ordinal)
                .Select(link => link.AuthorId)
                .SequenceEqual(snapshot.AuthorIds)
            && asset.Tags
                .OrderBy(link => link.Ordinal)
                .Select(link => link.TagId)
                .SequenceEqual(snapshot.TagIds);
    }

    public async Task ResumeRecoveryAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage != IngestOperationStage.RecoveryBlocked
            || operation.RecoveryBlockedFromStage is not IngestOperationStage resumed)
        {
            throw new InvalidOperationException(
                "Only a recovery-blocked operation can resume.");
        }

        operation.Stage = resumed;
        operation.RecoveryBlockedFromStage = null;
        operation.ErrorCode = null;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = resumed switch
        {
            IngestOperationStage.CleanupPending => InboxItemState.CleanupPending,
            IngestOperationStage.DatabaseCommitted => InboxItemState.Completed,
            _ => InboxItemState.Ingesting
        };
        operation.InboxItem.ErrorCode = null;
        operation.InboxItem.IsRetryable = false;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task AbandonForRetryAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage is not
            (IngestOperationStage.Created or IngestOperationStage.Staged))
        {
            throw new InvalidOperationException(
                "Only an uncommitted operation can be abandoned for retry.");
        }

        operation.Stage = IngestOperationStage.Failed;
        operation.ActiveInboxItemId = null;
        operation.ErrorCode = "recovery.abandoned_for_retry";
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = InboxItemState.ReadyToTag;
        operation.InboxItem.RequiredCapability = null;
        operation.InboxItem.ErrorCode = null;
        operation.InboxItem.IsRetryable = false;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task MarkFileCommittedAsync(
        Guid operationId,
        CommittedFile committed,
        CancellationToken cancellationToken) =>
        AdvanceAsync(
            operationId,
            IngestOperationStage.Staged,
            IngestOperationStage.FileCommitted,
            row =>
            {
                row.TargetTemporaryPath = committed.FullPath;
                row.TargetFilename = committed.RelativePath;
            },
            cancellationToken);

    public Task<Guid> CommitAssetAsync(
        Guid operationId,
        CommittedFile committed,
        CancellationToken cancellationToken) =>
        CommitAssetCoreAsync(
            operationId,
            committed,
            explicitComicManifest: null,
            explicitStageOperationId: null,
            audioMetadata: null,
            cancellationToken);

    public Task<Guid> CommitAssetWithAudioMetadataAsync(
        Guid operationId,
        CommittedFile committed,
        AudioTechnicalMetadata? audioMetadata,
        CancellationToken cancellationToken) =>
        CommitAssetCoreAsync(
            operationId,
            committed,
            explicitComicManifest: null,
            explicitStageOperationId: null,
            audioMetadata,
            cancellationToken);

    public Task<Guid> CommitComicSourceAsync(
        Guid operationId,
        CommittedComicSource committed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(committed);
        if (committed.Kind != ComicSourceKind.ImageDirectory)
            throw new InvalidOperationException(
                "The typed comic commit entry accepts directory sources.");
        return CommitAssetCoreAsync(
            operationId,
            committed.AsCommittedFile(),
            committed.ExpectedManifest,
            committed.StageOperationId,
            audioMetadata: null,
            cancellationToken);
    }

    private async Task<Guid> CommitAssetCoreAsync(
        Guid operationId,
        CommittedFile committed,
        ComicSourceManifest? explicitComicManifest,
        Guid? explicitStageOperationId,
        AudioTechnicalMetadata? audioMetadata,
        CancellationToken cancellationToken)
    {
        CommitPreflight? preflightOperation;
        ComicSourceManifest? comicManifest = explicitComicManifest;
        await using (MediaDesktopDbContext preflight =
                     await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            preflightOperation = await preflight.IngestOperations
                .AsNoTracking()
                .Where(row => row.Id == operationId)
                .Select(row => new CommitPreflight(
                    row.Stage,
                    row.AssetId,
                    row.ReplacementAssetId,
                    row.ReplacementAssetMetadataVersion,
                    row.ReplacementAssetLifecycleVersion,
                    row.InboxItem.MediaKind,
                    row.SourceSize,
                    row.SourceSha256,
                    row.TargetFilename,
                    row.MetadataSnapshotJson))
                .SingleAsync(cancellationToken);
            if (preflightOperation.Stage is IngestOperationStage.DatabaseCommitted
                or IngestOperationStage.CleanupPending
                or IngestOperationStage.Completed)
            {
                return preflightOperation.AssetId
                    ?? throw new InvalidOperationException(
                        "Committed operation has no asset id.");
            }

            if (preflightOperation.Stage != IngestOperationStage.FileCommitted)
            {
                throw new InvalidOperationException(
                    "The file must be committed before the asset can be created.");
            }
            RequireAudioCommitKind(
                preflightOperation.MediaKind,
                audioMetadata);

            RequireCommittedIdentity(preflightOperation, committed);
            ComicSourceManifest? persistedComicManifest =
                ReadPersistedComicManifest(
                    preflightOperation.MetadataSnapshotJson);
            Guid? persistedStageOperationId =
                ReadPersistedComicSourceStageOperationId(
                    preflightOperation.MetadataSnapshotJson);
            if (preflightOperation.MediaKind == MediaKind.Comic)
            {
                if (explicitComicManifest is null)
                {
                    if (persistedComicManifest is null)
                    {
                        ComicArchiveManifest archiveManifest =
                            await RequireComicArchiveReader().IndexAsync(
                                committed.FullPath,
                                preflightOperation.SourceSha256,
                                committed.Size,
                                cancellationToken);
                        comicManifest =
                            ComicSourceManifest.FromArchive(
                                archiveManifest);
                    }
                    else
                    {
                        comicManifest =
                            await VerifyExplicitComicManifestAsync(
                                committed,
                                persistedComicManifest,
                                cancellationToken);
                    }
                }
                else
                {
                    if (persistedComicManifest is null
                        || explicitStageOperationId is null
                        || persistedStageOperationId
                            != explicitStageOperationId
                        || !ManifestPayloadsEqual(
                            persistedComicManifest,
                            explicitComicManifest))
                    {
                        throw new InvalidOperationException(
                            "The typed comic manifest differs from the persisted ingest operation.");
                    }

                    comicManifest =
                        await VerifyExplicitComicManifestAsync(
                            committed,
                            explicitComicManifest,
                            cancellationToken);
                }

                RequireComicManifestIdentity(comicManifest, committed);
            }
            else if (explicitComicManifest is not null)
            {
                throw new InvalidOperationException(
                    "Only a comic ingest operation can commit a comic manifest.");
            }
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
                .ThenInclude(row => row.SourceFiles)
            .Include(row => row.CleanupEntries)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage is IngestOperationStage.DatabaseCommitted
            or IngestOperationStage.CleanupPending
            or IngestOperationStage.Completed)
        {
            return operation.AssetId
                ?? throw new InvalidOperationException(
                    "Committed operation has no asset id.");
        }

        if (operation.Stage != IngestOperationStage.FileCommitted)
        {
            throw new InvalidOperationException(
                "The file must be committed before the asset can be created.");
        }
        var persistedIdentity = new CommitPreflight(
            operation.Stage,
            operation.AssetId,
            operation.ReplacementAssetId,
            operation.ReplacementAssetMetadataVersion,
            operation.ReplacementAssetLifecycleVersion,
            operation.InboxItem.MediaKind,
            operation.SourceSize,
            operation.SourceSha256,
            operation.TargetFilename,
            operation.MetadataSnapshotJson);
        if (persistedIdentity.MediaKind != preflightOperation!.MediaKind
            || persistedIdentity.ReplacementAssetId
                != preflightOperation.ReplacementAssetId
            || persistedIdentity.ReplacementAssetMetadataVersion
                != preflightOperation.ReplacementAssetMetadataVersion
            || persistedIdentity.ReplacementAssetLifecycleVersion
                != preflightOperation.ReplacementAssetLifecycleVersion
            || !StringComparer.OrdinalIgnoreCase.Equals(
                persistedIdentity.TargetFilename,
                preflightOperation.TargetFilename)
            || !StringComparer.Ordinal.Equals(
                persistedIdentity.MetadataSnapshotJson,
                preflightOperation.MetadataSnapshotJson))
        {
            throw new InvalidOperationException(
                "The ingest operation changed before database commit.");
        }
        RequireCommittedIdentity(persistedIdentity, committed);
        if (operation.InboxItem.MediaKind == MediaKind.Comic)
        {
            if (comicManifest is null)
            {
                throw new InvalidOperationException(
                    "The committed comic manifest is unavailable.");
            }

            RequireComicManifestIdentity(comicManifest, committed);
        }

        MetadataSnapshot snapshot = JsonSerializer.Deserialize<MetadataSnapshot>(
                operation.MetadataSnapshotJson)
            ?? throw new InvalidOperationException("The metadata snapshot is invalid.");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        MediaAssetRow asset;
        if (operation.Disposition == IngestDisposition.ReplaceRegistered)
        {
            asset = await context.MediaAssets
                .Include(row => row.Authors)
                .Include(row => row.Tags)
                .SingleAsync(
                    row => row.Id == operation.ReplacementAssetId,
                    cancellationToken);
            RequireAudioCommitKind(
                operation.InboxItem.MediaKind,
                audioMetadata);
            if (audioMetadata is not null
                && asset.MediaKind != MediaKind.Audio)
            {
                throw new InvalidOperationException(
                    "Audio technical metadata requires an existing audio asset.");
            }
            if (asset.MetadataVersion
                    != operation.ReplacementAssetMetadataVersion
                || operation.ReplacementAssetLifecycleVersion is null
                || operation.ReplacementAssetLifecycleVersion <= 0
                || asset.LifecycleVersion
                    != operation.ReplacementAssetLifecycleVersion
                || asset.LifecycleState
                    != LibraryLifecycleState.Active
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    asset.RelativePath,
                    operation.ExpectedTargetRelativePath)
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    asset.RelativePath,
                    committed.RelativePath))
            {
                throw new InvalidOperationException(
                    "The registered replacement asset changed before commit.");
            }

            context.MediaAssetAuthors.RemoveRange(asset.Authors);
            context.MediaAssetTags.RemoveRange(asset.Tags);
            asset.DisplayName = snapshot.DisplayName;
            asset.MediaKind = operation.InboxItem.MediaKind;
            asset.Size = committed.Size;
            asset.Sha256 = committed.Sha256.ToUpperInvariant();
            asset.SeriesId = snapshot.SeriesId;
            asset.MetadataVersion = checked(asset.MetadataVersion + 1);
            asset.UpdatedAtUtc = now;
        }
        else
        {
            asset = new MediaAssetRow
            {
                Id = Guid.NewGuid(),
                MediaKind = operation.InboxItem.MediaKind,
                ActualFilename = committed.RelativePath,
                RelativePath = committed.RelativePath,
                NormalizedRelativePath = committed.RelativePath.ToUpperInvariant(),
                DisplayName = snapshot.DisplayName,
                Size = committed.Size,
                Sha256 = committed.Sha256.ToUpperInvariant(),
                SeriesId = snapshot.SeriesId,
                MetadataVersion = snapshot.MetadataVersion,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            context.MediaAssets.Add(asset);
        }

        AudioMetadataRow? persistedAudioMetadata = await context.AudioMetadata
            .SingleOrDefaultAsync(
                item => item.MediaAssetId == asset.Id,
                cancellationToken);
        if (audioMetadata is null)
        {
            if (persistedAudioMetadata is not null)
            {
                // Replacement changes source identity. Old technical facts must
                // not survive when the new bytes could not be probed.
                context.AudioMetadata.Remove(persistedAudioMetadata);
            }
        }
        else
        {
            if (persistedAudioMetadata is null)
            {
                persistedAudioMetadata = new AudioMetadataRow
                {
                    MediaAssetId = asset.Id
                };
                context.AudioMetadata.Add(persistedAudioMetadata);
            }

            ApplyAudioMetadata(persistedAudioMetadata, audioMetadata, now);
        }

        context.MediaAssetAuthors.AddRange(snapshot.AuthorIds.Select(
            (id, index) => new MediaAssetAuthorRow
            {
                MediaAssetId = asset.Id,
                MediaAsset = asset,
                AuthorId = id,
                Ordinal = index
            }));
        context.MediaAssetTags.AddRange(snapshot.TagIds.Select(
            (id, index) => new MediaAssetTagRow
            {
                MediaAssetId = asset.Id,
                MediaAsset = asset,
                TagId = id,
                Ordinal = index
            }));
        await SynchronizeComicGraphAsync(
            context,
            asset,
            operation,
            comicManifest,
            now,
            cancellationToken);
        operation.Stage = IngestOperationStage.DatabaseCommitted;
        operation.AssetId = asset.Id;
        operation.ErrorCode = null;
        operation.UpdatedAtUtc = now;
        operation.InboxItem.State = InboxItemState.Completed;
        operation.InboxItem.RequiredCapability = null;
        operation.InboxItem.ErrorCode = null;
        operation.InboxItem.IsRetryable = false;
        operation.InboxItem.UpdatedAtUtc = now;
        if (operation.ConflictCaseId is Guid conflictCaseId)
        {
            ConflictCaseRow conflict = await context.ConflictCases
                .Include(row => row.Matches)
                .SingleAsync(
                    row => row.Id == conflictCaseId
                        && row.ActiveInboxItemId == operation.InboxItemId
                        && row.OperationId == null,
                    cancellationToken);
            ConflictCase aggregate = RehydrateChosenConflict(conflict);
            aggregate.Resolve();
            conflict.Status = aggregate.Status;
            conflict.Resolution = aggregate.Resolution;
            conflict.SelectedMatchId = aggregate.SelectedMatchId;
            conflict.OperationId = operation.Id;
            conflict.ActiveInboxItemId = null;
            conflict.ResolvedAtUtc = now;
            conflict.UpdatedAtUtc = now;
        }

        foreach (SourceFileRow source in operation.InboxItem.SourceFiles)
        {
            source.ActivePathKey = null;
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return asset.Id;
    }

    private static void RequireAudioCommitKind(
        MediaKind mediaKind,
        AudioTechnicalMetadata? audioMetadata)
    {
        if (audioMetadata is not null
            && mediaKind != MediaKind.Audio)
        {
            throw new InvalidOperationException(
                "Audio technical metadata requires an audio ingest operation.");
        }
    }

    private static void ApplyAudioMetadata(
        AudioMetadataRow row,
        AudioTechnicalMetadata metadata,
        DateTimeOffset now)
    {
        row.Album = metadata.Album?.Value;
        row.AlbumOrigin =
            metadata.Album?.Origin ?? AudioMetadataOrigin.Unknown;
        row.AlbumArtist = metadata.AlbumArtist?.Value;
        row.AlbumArtistOrigin =
            metadata.AlbumArtist?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Artist = metadata.Artist?.Value;
        row.ArtistOrigin =
            metadata.Artist?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Track = metadata.Track?.Value;
        row.TrackOrigin =
            metadata.Track?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Disc = metadata.Disc?.Value;
        row.DiscOrigin =
            metadata.Disc?.Origin ?? AudioMetadataOrigin.Unknown;
        row.Year = metadata.Year?.Value;
        row.YearOrigin =
            metadata.Year?.Origin ?? AudioMetadataOrigin.Unknown;
        AudioTagMetadata? title = ValidTitle(metadata.Title);
        row.Title = title?.Value;
        row.TitleOrigin = title?.Origin ?? AudioMetadataOrigin.Unknown;
        row.DurationTicks = metadata.Duration?.Ticks;
        row.Bitrate = metadata.Bitrate;
        row.CodecName = metadata.CodecName;
        row.SampleRate = metadata.SampleRate;
        row.Channels = metadata.Channels;
        row.UpdatedAtUtc = now;
    }

    private static AudioTagMetadata? ValidTitle(
        AudioTagMetadata? title) =>
        title is not null
        && AudioTagMetadata.IsValidTitleValue(title.Value)
        && title.Origin is (
            AudioMetadataOrigin.FfprobeStreamTags
            or AudioMetadataOrigin.FfprobeFormatTags)
                ? title
                : null;

    public async Task MarkCleanupPendingAsync(
        Guid operationId,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        operation.Stage = IngestOperationStage.CleanupPending;
        operation.ErrorCode = errorCode;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = InboxItemState.CleanupPending;
        operation.InboxItem.ErrorCode = errorCode;
        operation.InboxItem.IsRetryable = true;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task CompleteAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
                .ThenInclude(row => row.SourceFiles)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage == IngestOperationStage.Completed)
        {
            return;
        }

        operation.Stage = IngestOperationStage.Completed;
        operation.ActiveInboxItemId = null;
        operation.ErrorCode = null;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = InboxItemState.Completed;
        operation.InboxItem.ErrorCode = null;
        operation.InboxItem.IsRetryable = false;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        foreach (SourceFileRow source in operation.InboxItem.SourceFiles)
        {
            source.IsPresent = false;
            source.ActivePathKey = null;
        }

        ProcessedOutputRow[] processedOutputs = await context.ProcessedOutputs
            .Where(output => output.ActiveInboxItemId == operation.InboxItemId)
            .ToArrayAsync(cancellationToken);
        foreach (ProcessedOutputRow output in processedOutputs)
        {
            output.IsValid = false;
            output.ActiveInboxItemId = null;
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkCleanupEntryCompletedAsync(
        Guid operationId,
        Guid entryId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestCleanupEntryRow? entry = await context.IngestCleanupEntries
            .SingleOrDefaultAsync(
                row => row.Id == entryId && row.OperationId == operationId,
                cancellationToken);
        if (entry is null || entry.CompletedAtUtc.HasValue)
        {
            return;
        }

        entry.CompletedAtUtc = DateTimeOffset.UtcNow;
        entry.LastAttemptAtUtc = entry.CompletedAtUtc;
        entry.LastErrorCode = null;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IngestCleanupEntryRecord>> LoadCleanupEntriesAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestCleanupEntryRow[] entries = await context.IngestCleanupEntries
            .AsNoTracking()
            .Where(row => row.OperationId == operationId)
            .OrderBy(row => row.Ordinal)
            .ToArrayAsync(cancellationToken);
        return entries.Select(row => new IngestCleanupEntryRecord(
            row.Id,
            row.OperationId,
            new IngestCleanupFile(
                Enum.Parse<IngestCleanupKind>(row.CleanupKind, ignoreCase: true),
                row.ControlledPath,
                row.Size,
                row.Sha256),
            row.CompletedAtUtc.HasValue,
            row.RetainedForReconciliationId)).ToArray();
    }

    public async Task FailAsync(
        Guid operationId,
        string errorCode,
        bool isRetryable,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow? operation = await context.IngestOperations
            .Include(row => row.InboxItem)
            .SingleOrDefaultAsync(row => row.Id == operationId, cancellationToken);
        if (operation is null || operation.Stage == IngestOperationStage.Completed)
        {
            return;
        }

        operation.Stage = IngestOperationStage.Failed;
        operation.ActiveInboxItemId = null;
        operation.ErrorCode = errorCode;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = InboxItemState.Failed;
        operation.InboxItem.RequiredCapability = null;
        operation.InboxItem.ErrorCode = errorCode;
        operation.InboxItem.IsRetryable = isRetryable;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IngestOperationRecord>> LoadDueCleanupAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow[] candidates = await context.IngestOperations
            .AsNoTracking()
            .Where(row => row.Stage == IngestOperationStage.CleanupPending
                && row.NextCleanupAttemptAtUtc != null)
            .ToArrayAsync(cancellationToken);
        return candidates
            .Where(row => row.NextCleanupAttemptAtUtc <= now)
            .OrderBy(row => row.NextCleanupAttemptAtUtc)
            .ThenBy(row => row.CreatedAtUtc)
            .Select(ToRecord)
            .ToArray();
    }

    public async Task<DateTimeOffset?> FindNextCleanupDueAsync(
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        DateTimeOffset?[] dueTimes = await context.IngestOperations
            .AsNoTracking()
            .Where(row => row.Stage == IngestOperationStage.CleanupPending
                && row.NextCleanupAttemptAtUtc != null)
            .Select(row => row.NextCleanupAttemptAtUtc)
            .ToArrayAsync(cancellationToken);
        return dueTimes.Length == 0
            ? null
            : dueTimes.Min();
    }

    public async Task ScheduleCleanupRetryAsync(
        Guid operationId,
        string errorCode,
        int failureCount,
        DateTimeOffset? nextAttemptAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        if (failureCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(failureCount));
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .Include(row => row.InboxItem)
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage is not
            (IngestOperationStage.DatabaseCommitted
                or IngestOperationStage.CleanupPending))
        {
            throw new InvalidOperationException(
                "Only a committed ingest operation can schedule cleanup.");
        }

        operation.Stage = IngestOperationStage.CleanupPending;
        operation.CleanupAttemptCount = failureCount;
        operation.NextCleanupAttemptAtUtc = nextAttemptAtUtc;
        operation.ErrorCode = errorCode;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.InboxItem.State = InboxItemState.CleanupPending;
        operation.InboxItem.ErrorCode = errorCode;
        operation.InboxItem.IsRetryable = true;
        operation.InboxItem.UpdatedAtUtc = operation.UpdatedAtUtc;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task ResetCleanupRetryAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations
            .SingleAsync(row => row.Id == operationId, cancellationToken);
        if (operation.Stage != IngestOperationStage.CleanupPending)
        {
            throw new InvalidOperationException(
                "Only cleanup-pending work can reset its due time.");
        }

        operation.NextCleanupAttemptAtUtc = null;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task ReactivateCleanupForStartupAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow[] exhausted = await context.IngestOperations
            .Where(row => row.Stage == IngestOperationStage.CleanupPending
                && row.CleanupAttemptCount >= 5
                && row.NextCleanupAttemptAtUtc == null)
            .ToArrayAsync(cancellationToken);
        foreach (IngestOperationRow operation in exhausted)
        {
            operation.NextCleanupAttemptAtUtc = now;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IngestOperationRecord>> LoadIncompleteAsync(
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow[] rows = await context.IngestOperations
            .AsNoTracking()
            .Where(row => row.Stage != IngestOperationStage.Completed
                && row.Stage != IngestOperationStage.Failed)
            .ToArrayAsync(cancellationToken);
        return rows
            .OrderBy(item => item.CreatedAtUtc)
            .Select(ToRecord)
            .ToArray();
    }

    private ICbzArchiveReader RequireComicArchiveReader() =>
        comicArchiveReader
        ?? throw new InvalidOperationException(
            "Comic ingest requires the bounded CBZ archive reader.");

    private IComicSourceReader RequireComicSourceReader() =>
        comicSourceReader
        ?? new ComicSourceReader(
            RequireComicArchiveReader(),
            new DirectoryComicSourceReader());

    private static ComicSourceManifest? ReadPersistedComicManifest(
        string metadataSnapshotJson)
    {
        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                metadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        if (snapshot.ComicSourceManifestJson is null)
            return null;
        PersistedDirectorySourceManifest persisted =
            JsonSerializer.Deserialize<
                PersistedDirectorySourceManifest>(
                snapshot.ComicSourceManifestJson)
            ?? throw new InvalidOperationException(
                "The persisted comic source manifest is invalid.");
        return persisted.ToManifest();
    }

    private static Guid? ReadPersistedComicSourceStageOperationId(
        string metadataSnapshotJson)
    {
        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                metadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        return snapshot.ExpectedComicSourceStageOperationId
            is Guid operationId && operationId != Guid.Empty
                ? operationId
                : null;
    }

    private static ComicSourceStagingKind?
        ReadPersistedComicSourceStagingKind(
            string metadataSnapshotJson)
    {
        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                metadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        if (snapshot.ExpectedComicSourceStagingKind
            is not string value)
            return null;
        return Enum.TryParse(
                value,
                ignoreCase: false,
                out ComicSourceStagingKind stagingKind)
            && Enum.IsDefined(stagingKind)
                ? stagingKind
                : null;
    }

    private static ExplicitComicFolderImportIntent?
        ReadPersistedExplicitComicFolderImportIntent(
            string metadataSnapshotJson)
    {
        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                metadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        return snapshot.ExplicitComicFolderImportIntentJson
            is not string json
                ? null
                : RequireValidExplicitComicFolderImportIntent(
                    JsonSerializer.Deserialize<
                        ExplicitComicFolderImportIntent>(json)
                    ?? throw new InvalidOperationException(
                        "The explicit comic import intent is invalid."));
    }

    private static ExplicitComicFolderImportIntent
        RequireValidExplicitComicFolderImportIntent(
            ExplicitComicFolderImportIntent intent)
    {
        bool ownerIsValid = intent.SessionKind switch
        {
            WriterOwnerKind.Legacy =>
                intent.LegacyOwnerInstanceId
                    is Guid legacyOwner
                && legacyOwner != Guid.Empty
                && intent.LegacyLeaseId
                    is Guid legacyLease
                && legacyLease != Guid.Empty
                && intent.ManagedSpaceId is null
                && intent.ManagedClaimId is null
                && intent.ManagedDataRootIdentity is null,
            WriterOwnerKind.Managed =>
                intent.LegacyOwnerInstanceId is null
                && intent.LegacyLeaseId is null
                && intent.ManagedSpaceId
                    is Guid managedSpace
                && managedSpace != Guid.Empty
                && intent.ManagedClaimId
                    is Guid managedClaim
                && managedClaim != Guid.Empty
                && intent.ManagedDataRootIdentity is not null,
            _ => false
        };
        if (intent.ProcessEpoch == Guid.Empty
            || !ownerIsValid)
        {
            throw new IngestInputException(
                "explicit_import.not_ready");
        }

        return intent;
    }

    private static ComicSourcePreCopyRegistration?
        ReadPersistedComicSourcePreCopyRegistration(
            string metadataSnapshotJson)
    {
        MetadataSnapshot snapshot =
            JsonSerializer.Deserialize<MetadataSnapshot>(
                metadataSnapshotJson)
            ?? throw new InvalidOperationException(
                "The metadata snapshot is invalid.");
        return snapshot.ComicSourcePreCopyRegistrationJson
            is not string json
                ? null
                : JsonSerializer.Deserialize<
                    PersistedComicSourcePreCopyRegistration>(json)
                    ?.ToRegistration()
                ?? throw new InvalidOperationException(
                    "The pre-copy comic staging registration is invalid.");
    }

    private static bool ManifestPayloadsEqual(
        ComicSourceManifest left,
        ComicSourceManifest right) =>
        left.Kind == right.Kind
        && StringComparer.OrdinalIgnoreCase.Equals(
            left.SourceSha256,
            right.SourceSha256)
        && left.SourceLength == right.SourceLength
        && left.Pages.SequenceEqual(right.Pages)
        && (left.Archive is null) == (right.Archive is null)
        && (left.DirectoryFiles is null)
            == (right.DirectoryFiles is null)
        && (left.Directories is null)
            == (right.Directories is null)
        && (left.DirectoryFiles is null
            || left.DirectoryFiles.SequenceEqual(
                right.DirectoryFiles!))
        && (left.Directories is null
            || left.Directories.SequenceEqual(
                right.Directories!))
        && left.PageTimes
            .OrderBy(item => item.Key)
            .SequenceEqual(
                right.PageTimes.OrderBy(item => item.Key));

    private async Task<ComicSourceManifest>
        VerifyExplicitComicManifestAsync(
            CommittedFile committed,
            ComicSourceManifest expected,
            CancellationToken cancellationToken)
    {
        if (expected.Kind is not
            (ComicSourceKind.CbzArchive
                or ComicSourceKind.ImageDirectory))
        {
            throw new InvalidOperationException(
                "The explicit comic source kind is unavailable.");
        }

        string[]? importPageOrder =
            expected.Kind == ComicSourceKind.ImageDirectory
                ? expected.Pages
                    .Select(page => page.RelativePath)
                    .ToArray()
                : null;
        ComicSourceManifest actual =
            await RequireComicSourceReader().IndexAsync(
                new ComicSourceLocation(
                    expected.Kind,
                    committed.FullPath,
                    ExpectedSourceSha256: expected.SourceSha256,
                    ExpectedSourceLength: expected.SourceLength,
                    ImportPageOrder: importPageOrder,
                    TimeCapture: ComicSourceTimeCapture.None),
                cancellationToken);
        if (actual.Kind != expected.Kind
            || !StringComparer.OrdinalIgnoreCase.Equals(
                actual.SourceSha256,
                expected.SourceSha256)
            || actual.SourceLength != expected.SourceLength
            || !actual.Pages.SequenceEqual(expected.Pages)
            || (actual.Archive is null) != (expected.Archive is null)
            || (actual.DirectoryFiles is null)
                != (expected.DirectoryFiles is null)
            || (actual.Directories is null)
                != (expected.Directories is null)
            || (actual.DirectoryFiles is not null
                && !actual.DirectoryFiles.SequenceEqual(
                    expected.DirectoryFiles!))
            || (actual.Directories is not null
                && !actual.Directories.SequenceEqual(
                    expected.Directories!)))
        {
            throw new InvalidOperationException(
                "The committed comic source no longer matches its expected manifest.");
        }

        return expected;
    }

    private static void RequireCommittedIdentity(
        CommitPreflight operation,
        CommittedFile committed)
    {
        if (operation.SourceSize != committed.Size
            || !StringComparer.OrdinalIgnoreCase.Equals(
                operation.SourceSha256,
                committed.Sha256)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                operation.TargetFilename,
                committed.RelativePath))
        {
            throw new InvalidOperationException(
                "The committed file no longer matches the ingest operation.");
        }
    }

    private static void RequireComicManifestIdentity(
        ComicSourceManifest manifest,
        CommittedFile committed)
    {
        if (manifest.SourceLength != committed.Size
            || !StringComparer.OrdinalIgnoreCase.Equals(
                manifest.SourceSha256,
                committed.Sha256))
        {
            throw new InvalidOperationException(
                "The comic manifest no longer matches the committed file.");
        }
    }

    private static async Task SynchronizeComicGraphAsync(
        MediaDesktopDbContext context,
        MediaAssetRow asset,
        IngestOperationRow operation,
        ComicSourceManifest? manifest,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ComicVolumeRow? existing = await context.ComicVolumes
            .SingleOrDefaultAsync(
                item => item.AssetId == asset.Id,
                cancellationToken);
        if (operation.InboxItem.MediaKind != MediaKind.Comic)
        {
            if (existing is not null)
            {
                existing.VolumeState = "sourcekindchanged";
                existing.UpdatedAtUtc = now;
            }

            return;
        }

        if (manifest is null)
        {
            throw new InvalidOperationException(
                "A comic asset requires an indexed archive manifest.");
        }

        bool createdVolume = false;
        if (existing is null)
        {
            existing = new ComicVolumeRow
            {
                AssetId = asset.Id,
                Asset = asset,
                VolumeState = "active",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            context.ComicVolumes.Add(existing);
            createdVolume = true;
        }

        if (createdVolume)
        {
            // comic_volumes.active_source_version_id and
            // comic_source_versions.comic_asset_id point at each other.
            // Persist the initially empty volume pointer inside the same
            // transaction so EF can insert the source version before filling it.
            await context.SaveChangesAsync(cancellationToken);
        }

        ComicSourceVersionRow? previous =
            existing.ActiveSourceVersionId is Guid previousId
                ? await context.ComicSourceVersions
                    .Include(item => item.Pages)
                    .Include(item => item.SourceFiles)
                    .Include(item => item.SourceDirectories)
                    .Include(item => item.Progress)
                    .Include(item => item.OrderSnapshots)
                    .SingleOrDefaultAsync(
                        item => item.Id == previousId,
                        cancellationToken)
                : null;
        ComicSourceVersionRow? current = await context.ComicSourceVersions
            .Include(item => item.Pages)
            .Include(item => item.SourceFiles)
            .Include(item => item.SourceDirectories)
            .Include(item => item.Progress)
            .Include(item => item.OrderSnapshots)
            .SingleOrDefaultAsync(item =>
                item.ComicAssetId == asset.Id
                && item.SourceSha256 == manifest.SourceSha256
                && item.SourceLength == manifest.SourceLength
                && item.ManifestVersion == ComicManifestVersion,
                cancellationToken);

        bool createdSourceVersion = false;
        bool metadataComplete = true;
        if (current is null)
        {
            ExplicitComicFolderImportIntent? explicitIntent =
                ReadPersistedExplicitComicFolderImportIntent(
                    operation.MetadataSnapshotJson);
            current = CreateComicSourceVersion(
                asset.Id,
                manifest,
                now,
                preserveManifestOrder:
                    explicitIntent
                        ?.InitialDisplayUsesManifestOrder == true);
            current.ComicVolume = existing;
            context.ComicSourceVersions.Add(current);
            context.ComicPages.AddRange(current.Pages);
            context.ComicOrderSnapshots.AddRange(current.OrderSnapshots);
            context.ComicReadingProgress.Add(current.Progress!);
            createdSourceVersion = true;
        }
        else
        {
            metadataComplete = HasCompleteComicState(current);
            if (!SourceVersionMatchesManifest(current, manifest))
            {
                throw new InvalidOperationException(
                    "The stored comic source version no longer matches its manifest.");
            }
        }

        if (createdSourceVersion)
        {
            await context.SaveChangesAsync(cancellationToken);
            current.CurrentOrderSnapshotId =
                current.OrderSnapshots.Single().Id;
        }
        current.RetiredAtUtc = null;

        bool sourceChanged = previous is not null
            && previous.Id != current.Id;
        if (sourceChanged)
        {
            previous!.RetiredAtUtc = now;
            ComicReconciliationRow reconciliation =
                await CreateOrGetReconciliationAsync(
                    context,
                    existing,
                    previous,
                    current,
                    operation,
                    now,
                    cancellationToken);
            if (StringComparer.Ordinal.Equals(
                    reconciliation.State,
                    "accepted")
                && metadataComplete)
            {
                existing.VolumeState = "active";
            }
            else
            {
                RetainReplacementBackup(
                    operation,
                    reconciliation,
                    now);
                existing.VolumeState = metadataComplete
                    ? "needsreconcile"
                    : "metadataunavailable";
            }
        }
        else if (!metadataComplete)
        {
            existing.VolumeState = "metadataunavailable";
        }
        else if (existing.VolumeState is
                 "sourcekindchanged" or "metadataunavailable")
        {
            existing.VolumeState = "active";
        }

        existing.ActiveSourceVersionId = current.Id;
        existing.ActiveSourceVersion = current;
        existing.UpdatedAtUtc = now;
    }

    private static ComicSourceVersionRow CreateComicSourceVersion(
        Guid assetId,
        ComicSourceManifest manifest,
        DateTimeOffset now,
        bool preserveManifestOrder)
    {
        var sourceVersion = new ComicSourceVersionRow
        {
            Id = Guid.NewGuid(),
            ComicAssetId = assetId,
            SourceSha256 = manifest.SourceSha256,
            SourceLength = manifest.SourceLength,
            SourceKind = manifest.Kind.ToString(),
            ManifestVersion = ComicManifestVersion,
            OrderVersion = 0,
            HistoryVersion = 0,
            CreatedAtUtc = now
        };
        Dictionary<Guid, ComicContentPage> manifestPages =
            manifest.Pages.ToDictionary(page => page.PageId);
        ComicContentPage[] initialDisplayPages = preserveManifestOrder
            ? manifest.Pages.ToArray()
            : manifest.NaturalPageIds
                .Select(pageId => manifestPages[pageId])
                .ToArray();
        foreach ((ComicContentPage page, int displayOrder) in
                 initialDisplayPages.Select(
                     (page, displayOrder) => (page, displayOrder)))
        {
            var row = new ComicPageRow
            {
                Id = page.PageId,
                SourceVersionId = sourceVersion.Id,
                SourceVersion = sourceVersion,
                EntryIndex = page.Zip?.EntryIndex ?? 0,
                ArchiveEntryIndex = page.Zip?.EntryIndex,
                EntryName = page.RelativePath,
                SourceOrder = page.SourceOrder,
                DisplayOrder = displayOrder,
                ImageFormat = page.Format.ToString().ToLowerInvariant(),
                Length = page.ContentLength,
                CompressedLength = page.Zip?.CompressedLength ?? 0,
                ArchiveCompressedLength = page.Zip?.CompressedLength,
                Crc32 = page.Zip?.Crc32 ?? 0,
                ArchiveCrc32 = page.Zip?.Crc32,
                Width = page.Width,
                Height = page.Height,
                ContentSha256 = page.ContentSha256
            };
            ApplySourceTime(row, manifest.GetPageTime(page.PageId));
            sourceVersion.Pages.Add(row);
        }
        foreach (ComicDirectoryFile file in manifest.DirectoryFiles ?? [])
            sourceVersion.SourceFiles.Add(new ComicSourceFileRow
            {
                SourceVersionId = sourceVersion.Id,
                SourceVersion = sourceVersion,
                RelativePath = file.RelativePath,
                Length = file.ContentLength,
                Sha256 = file.ContentSha256
            });
        foreach (string directory in manifest.Directories ?? [])
            sourceVersion.SourceDirectories.Add(new ComicSourceDirectoryRow
            {
                SourceVersionId = sourceVersion.Id,
                SourceVersion = sourceVersion,
                RelativePath = directory
            });

        sourceVersion.OrderSnapshots.Add(new ComicOrderSnapshotRow
        {
            Id = Guid.NewGuid(),
            SourceVersionId = sourceVersion.Id,
            SourceVersion = sourceVersion,
            Sequence = 0,
            DisplayPageIdsJson = JsonSerializer.Serialize(
                initialDisplayPages.Select(page => page.PageId)),
            OrderKind = preserveManifestOrder
                ? "source"
                : "natural",
            CreatedAtUtc = now
        });
        sourceVersion.Progress = new ComicReadingProgressRow
        {
            SourceVersionId = sourceVersion.Id,
            SourceVersion = sourceVersion,
            CurrentPageId = null,
            PageOffset = 0,
            IsCompleted = false,
            ProgressVersion = 0,
            UpdatedAtUtc = now
        };
        return sourceVersion;
    }

    private static void ApplySourceTime(
        ComicPageRow row,
        ComicSourceTimeFacts facts)
    {
        if (facts.Equals(ComicSourceTimeFacts.Unknown))
            return;
        row.SourceTimeOrigin = facts.Origin.ToString();
        row.SourceWallTime = facts.WallTime;
        row.SourceUtcInstant = facts.UtcInstant;
        row.SourceTimeQuality = facts.Quality.ToString();
        row.SourceTimeZoneConfidence = facts.ZoneConfidence.ToString();
        row.SourceTimeResolutionSeconds = facts.ResolutionSeconds;
    }

    private static bool HasCompleteComicState(
        ComicSourceVersionRow sourceVersion)
    {
        if (sourceVersion.Progress is null)
        {
            return false;
        }
        if (!double.IsFinite(sourceVersion.Progress.PageOffset)
            || sourceVersion.Progress.PageOffset is < 0 or > 1
            || (sourceVersion.Progress.CurrentPageId is null
                && (sourceVersion.Progress.PageOffset != 0
                    || sourceVersion.Progress.IsCompleted))
            || (sourceVersion.Progress.CurrentPageId is Guid currentPageId
                && sourceVersion.Pages.All(page =>
                    page.Id != currentPageId)))
        {
            return false;
        }

        ComicOrderSnapshotRow? current = sourceVersion.OrderSnapshots
            .SingleOrDefault(snapshot =>
                snapshot.Id == sourceVersion.CurrentOrderSnapshotId
                && snapshot.SupersededAtUtc is null);
        if (current is null)
        {
            return false;
        }

        ComicPageRow[] display = sourceVersion.Pages
            .OrderBy(page => page.DisplayOrder)
            .ToArray();
        if (display.Length != sourceVersion.Pages.Count
            || display.Where((page, index) =>
                page.DisplayOrder != index).Any())
        {
            return false;
        }

        Guid[]? snapshotOrder;
        try
        {
            snapshotOrder = JsonSerializer.Deserialize<Guid[]>(
                current.DisplayPageIdsJson);
        }
        catch (JsonException)
        {
            return false;
        }

        return snapshotOrder is not null
            && snapshotOrder.SequenceEqual(
                display.Select(page => page.Id));
    }

    private static bool SourceVersionMatchesManifest(
        ComicSourceVersionRow sourceVersion,
        ComicSourceManifest manifest)
    {
        if (!StringComparer.Ordinal.Equals(
                sourceVersion.SourceKind,
                manifest.Kind.ToString())
            || sourceVersion.Pages.Count != manifest.Pages.Count
            || sourceVersion.SourceFiles.Count
                != (manifest.DirectoryFiles?.Count ?? 0)
            || sourceVersion.SourceDirectories.Count
                != (manifest.Directories?.Count ?? 0))
        {
            return false;
        }

        Dictionary<Guid, ComicPageRow> actualPages =
            sourceVersion.Pages.ToDictionary(page => page.Id);
        if (!manifest.Pages.All(expected =>
                actualPages.TryGetValue(expected.PageId, out ComicPageRow? actual)
                && actual.ArchiveEntryIndex == expected.Zip?.EntryIndex
                && actual.SourceOrder == expected.SourceOrder
                && StringComparer.Ordinal.Equals(
                    actual.EntryName,
                    expected.RelativePath)
                && StringComparer.Ordinal.Equals(
                    actual.ImageFormat,
                    expected.Format.ToString().ToLowerInvariant())
                && actual.Length == expected.ContentLength
                && actual.ArchiveCompressedLength
                    == expected.Zip?.CompressedLength
                && actual.ArchiveCrc32 == expected.Zip?.Crc32
                && StringComparer.OrdinalIgnoreCase.Equals(
                    actual.ContentSha256,
                    expected.ContentSha256)
                && actual.Width == expected.Width
                && actual.Height == expected.Height
                && SourceTimeMatches(
                    actual,
                    manifest.GetPageTime(expected.PageId))))
            return false;

        Dictionary<string, ComicSourceFileRow> actualFiles =
            sourceVersion.SourceFiles.ToDictionary(
                file => file.RelativePath,
                StringComparer.Ordinal);
        if ((manifest.DirectoryFiles ?? []).Any(expected =>
                !actualFiles.TryGetValue(
                    expected.RelativePath,
                    out ComicSourceFileRow? actual)
                || actual.Length != expected.ContentLength
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    actual.Sha256,
                    expected.ContentSha256)))
            return false;

        HashSet<string> actualDirectories = sourceVersion.SourceDirectories
            .Select(directory => directory.RelativePath)
            .ToHashSet(StringComparer.Ordinal);
        return (manifest.Directories ?? [])
            .All(actualDirectories.Contains);
    }

    private static bool SourceTimeMatches(
        ComicPageRow row,
        ComicSourceTimeFacts facts)
    {
        if (facts.Equals(ComicSourceTimeFacts.Unknown))
            return row.SourceTimeOrigin is null
                && row.SourceWallTime is null
                && row.SourceUtcInstant is null
                && row.SourceTimeQuality is null
                && row.SourceTimeZoneConfidence is null
                && row.SourceTimeResolutionSeconds is null;
        return row.SourceTimeOrigin == facts.Origin.ToString()
            && row.SourceWallTime == facts.WallTime
            && row.SourceUtcInstant == facts.UtcInstant
            && row.SourceTimeQuality == facts.Quality.ToString()
            && row.SourceTimeZoneConfidence == facts.ZoneConfidence.ToString()
            && row.SourceTimeResolutionSeconds == facts.ResolutionSeconds;
    }

    private static async Task<ComicReconciliationRow>
        CreateOrGetReconciliationAsync(
        MediaDesktopDbContext context,
        ComicVolumeRow volume,
        ComicSourceVersionRow previous,
        ComicSourceVersionRow current,
        IngestOperationRow operation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ComicReconciliationRow? existing =
            await context.ComicReconciliations
                .Include(item => item.PageMappings)
                .SingleOrDefaultAsync(item =>
                    item.ComicAssetId == volume.AssetId
                    && item.PreviousSourceVersionId == previous.Id
                    && item.CurrentSourceVersionId == current.Id
                    && item.IngestOperationId == operation.Id,
                    cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var reconciliation = new ComicReconciliationRow
        {
            Id = Guid.NewGuid(),
            ComicAssetId = volume.AssetId,
            ComicVolume = volume,
            PreviousSourceVersionId = previous.Id,
            PreviousSourceVersion = previous,
            CurrentSourceVersionId = current.Id,
            CurrentSourceVersion = current,
            IngestOperationId = operation.Id,
            IngestOperation = operation,
            State = "needsreconcile",
            DecisionVersion = 0,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        context.ComicReconciliations.Add(reconciliation);

        ComicPageRow[] currentPages = current.Pages
            .OrderBy(page => page.SourceOrder)
            .ToArray();
        Dictionary<string, ComicPageRow[]> currentByName = currentPages
            .GroupBy(
                page => page.EntryName.Normalize(),
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray(),
                StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ComicPageRow[]> currentByStrongContent =
            currentPages
                .Where(page => page.ContentSha256 is not null)
                .GroupBy(
                    page => page.ContentSha256!,
                    StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToArray(),
                    StringComparer.Ordinal);
        Dictionary<ComicWeakFingerprint, ComicPageRow[]> currentByWeak =
            currentPages
                .GroupBy(WeakFingerprint)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToArray());
        int persistedCandidateCount = 0;
        foreach (ComicPageRow previousPage in previous.Pages
                     .OrderBy(page => page.SourceOrder))
        {
            var candidatePages = new HashSet<ComicPageRow>();
            if (previousPage.ContentSha256 is not null
                && currentByStrongContent.TryGetValue(
                    previousPage.ContentSha256,
                    out ComicPageRow[]? sameContent))
            {
                candidatePages.UnionWith(sameContent);
            }

            if (currentByWeak.TryGetValue(
                    WeakFingerprint(previousPage),
                    out ComicPageRow[]? sameWeak))
            {
                candidatePages.UnionWith(sameWeak);
            }

            if (currentByName.TryGetValue(
                    previousPage.EntryName.Normalize(),
                    out ComicPageRow[]? sameName))
            {
                candidatePages.UnionWith(sameName);
            }

            MappingCandidate[] candidates = candidatePages
                .Select(currentPage => Candidate(previousPage, currentPage))
                .Where(candidate => candidate.Score > 0)
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.Page.EntryIndex)
                .ToArray();
            int availableBudget = Math.Max(
                0,
                MaximumPersistedMappingCandidates
                - persistedCandidateCount);
            MappingCandidate[] persistedCandidates = candidates
                .Take(Math.Min(
                    MaximumCandidatesPerPreviousPage,
                    availableBudget))
                .ToArray();
            bool candidatesTruncated =
                persistedCandidates.Length < candidates.Length;
            int topScore = candidates.FirstOrDefault()?.Score ?? 0;
            MappingCandidate[] top = candidates
                .Where(candidate => candidate.Score == topScore)
                .ToArray();
            MappingCandidate? selected = top.Length == 1
                && persistedCandidates.Contains(top[0])
                && StringComparer.Ordinal.Equals(
                    top[0].MatchKind,
                    "exact")
                ? top[0]
                : null;
            string matchKind = selected is null
                ? candidates.Length == 0
                    ? "unmatched"
                    : top.Length == 1
                        ? top[0].MatchKind
                        : "ambiguous"
                : selected.MatchKind;
            var mapping = new ComicPageMappingRow
            {
                ReconciliationId = reconciliation.Id,
                Reconciliation = reconciliation,
                PreviousPageId = previousPage.Id,
                PreviousSourceVersionId = previous.Id,
                PreviousPage = previousPage,
                SelectedCurrentPageId = selected?.Page.Id,
                CurrentSourceVersionId = current.Id,
                SelectedCurrentPage = selected?.Page,
                MatchKind = matchKind,
                Confidence = topScore,
                ReviewState = "proposed",
                CandidatesTruncated = candidatesTruncated
            };
            reconciliation.PageMappings.Add(mapping);
            for (int index = 0;
                 index < persistedCandidates.Length;
                 index++)
            {
                MappingCandidate candidate = persistedCandidates[index];
                mapping.Candidates.Add(new ComicPageMappingCandidateRow
                {
                    ReconciliationId = reconciliation.Id,
                    PreviousPageId = previousPage.Id,
                    CurrentPageId = candidate.Page.Id,
                    CurrentSourceVersionId = current.Id,
                    CurrentPage = candidate.Page,
                    Rank = index,
                    MatchKind = candidate.MatchKind,
                    Confidence = candidate.Score
                });
            }
            persistedCandidateCount += persistedCandidates.Length;
        }

        context.ComicPageMappings.AddRange(reconciliation.PageMappings);
        context.ComicPageMappingCandidates.AddRange(
            reconciliation.PageMappings.SelectMany(mapping => mapping.Candidates));
        return reconciliation;
    }

    private static MappingCandidate Candidate(
        ComicPageRow previous,
        ComicPageRow current)
    {
        bool sameName = StringComparer.OrdinalIgnoreCase.Equals(
            previous.EntryName.Normalize(),
            current.EntryName.Normalize());
        bool sameStrongContent = previous.ContentSha256 is not null
            && current.ContentSha256 is not null
            && StringComparer.Ordinal.Equals(
                previous.ContentSha256,
                current.ContentSha256);
        bool sameWeakFingerprint = previous.Crc32 == current.Crc32
            && previous.Length == current.Length
            && previous.CompressedLength == current.CompressedLength
            && previous.Width == current.Width
            && previous.Height == current.Height
            && StringComparer.Ordinal.Equals(
                previous.ImageFormat,
                current.ImageFormat);
        int score = sameStrongContent
            ? 100
            : sameName && sameWeakFingerprint
                ? 70
                : sameWeakFingerprint
                    ? 50
                : sameName
                    ? 30
                    : 0;
        string matchKind = sameStrongContent
            ? "exact"
            : sameName && sameWeakFingerprint
                ? "nameweak"
                : sameWeakFingerprint
                    ? "weakcontent"
                    : "name";
        return new MappingCandidate(current, score, matchKind);
    }

    private static ComicWeakFingerprint WeakFingerprint(
        ComicPageRow page) =>
        new(
            page.Crc32,
            page.Length,
            page.CompressedLength,
            page.Width,
            page.Height,
            page.ImageFormat);

    private static void RetainReplacementBackup(
        IngestOperationRow operation,
        ComicReconciliationRow reconciliation,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(operation.BackupRelativePath)
            || operation.BackupSize is null
            || string.IsNullOrWhiteSpace(operation.BackupSha256))
        {
            return;
        }

        reconciliation.RetainedBackupRelativePath =
            operation.BackupRelativePath;
        reconciliation.RetainedBackupSize = operation.BackupSize;
        reconciliation.RetainedBackupSha256 = operation.BackupSha256;
        foreach (IngestCleanupEntryRow cleanup in operation.CleanupEntries
                     .Where(item =>
                         StringComparer.OrdinalIgnoreCase.Equals(
                             item.CleanupKind,
                             IngestCleanupKind.ReplacementBackup
                                 .ToString()
                                 .ToLowerInvariant())
                         && item.Size == operation.BackupSize
                         && StringComparer.OrdinalIgnoreCase.Equals(
                             item.Sha256,
                             operation.BackupSha256)))
        {
            cleanup.RetainedForReconciliationId = reconciliation.Id;
            cleanup.RetainedAtUtc = now;
        }
    }

    private async Task AdvanceAsync(
        Guid operationId,
        IngestOperationStage expected,
        IngestOperationStage next,
        Action<IngestOperationRow> update,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IngestOperationRow operation = await context.IngestOperations.SingleAsync(
            row => row.Id == operationId,
            cancellationToken);
        if (operation.Stage == next)
        {
            return;
        }

        if (operation.Stage != expected)
        {
            throw new InvalidOperationException(
                $"Cannot advance an ingest operation from {operation.Stage} to {next}.");
        }

        update(operation);
        operation.Stage = next;
        operation.ErrorCode = null;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    private static IngestOperationRecord ToRecord(IngestOperationRow row) =>
        new(
            row.Id,
            row.InboxItemId,
            row.Stage,
            row.Disposition,
            row.ConflictCaseId,
            row.SourcePath,
            row.SourceSize,
            row.SourceLastWriteTimeUtc,
            row.SourceSha256,
            row.TargetFilename,
            row.StagedPath,
            row.AssetId,
            row.ReplacementAssetId,
            row.ReplacementAssetMetadataVersion,
            row.ExpectedTargetRelativePath,
            row.ExpectedTargetSize,
            row.ExpectedTargetLastWriteTimeUtc,
            row.ExpectedTargetSha256,
            row.BackupState,
            row.BackupRelativePath,
            row.BackupSize,
            row.BackupSha256,
            row.RecoveryBlockedFromStage,
            row.ErrorCode,
            row.CleanupAttemptCount,
            row.NextCleanupAttemptAtUtc,
            row.ReplacementAssetLifecycleVersion,
            ReadPersistedComicManifest(
                row.MetadataSnapshotJson),
            ReadPersistedComicSourceStageOperationId(
                row.MetadataSnapshotJson),
            ReadPersistedComicSourceStagingKind(
                row.MetadataSnapshotJson),
            ReadPersistedExplicitComicFolderImportIntent(
                row.MetadataSnapshotJson),
            ReadPersistedComicSourcePreCopyRegistration(
                row.MetadataSnapshotJson));

    private static bool IsUniqueConstraint(DbUpdateException error) =>
        error.InnerException is SqliteException sqlite
        && sqlite.SqliteErrorCode == 19
        && sqlite.SqliteExtendedErrorCode == 2067;

    private static void ValidateChosenPlan(
        ConflictCaseRow? conflict,
        IngestExecutionPlan plan)
    {
        if (conflict is null || conflict.Status != ConflictCaseStatus.Chosen)
        {
            throw new InvalidOperationException(
                "The conflict case has no persisted resolution.");
        }

        if (!StringComparer.OrdinalIgnoreCase.Equals(
                plan.RequestedTargetFilename,
                plan.Disposition == IngestDisposition.KeepBoth
                    ? conflict.TargetFilename
                    : plan.Target?.RelativePath))
        {
            throw new InvalidOperationException(
                "The execution target filename differs from the persisted choice.");
        }

        if (plan.Disposition == IngestDisposition.KeepBoth)
        {
            if (conflict.Resolution != ConflictResolution.KeepBoth
                || conflict.SelectedMatchId is not null
                || plan.Target is not null)
            {
                throw new InvalidOperationException(
                    "The Keep Both plan does not match the persisted choice.");
            }

            return;
        }

        if (conflict.Resolution != ConflictResolution.Replace
            || conflict.SelectedMatchId is not Guid selectedMatchId
            || plan.Target is null)
        {
            throw new InvalidOperationException(
                "The replacement plan does not match the persisted choice.");
        }

        ConflictMatchRow selected = conflict.Matches.SingleOrDefault(
                match => match.Id == selectedMatchId)
            ?? throw new InvalidOperationException(
                "The persisted replacement target is missing.");
        bool registeredPlan =
            plan.Disposition == IngestDisposition.ReplaceRegistered;
        if (plan.Disposition is not
                (IngestDisposition.ReplaceRegistered
                    or IngestDisposition.ReplaceUnregistered)
            || selected.IsRegistered != registeredPlan
            || selected.AssetId != plan.ReplacementAssetId
            || selected.AssetMetadataVersion
                != plan.ReplacementMetadataVersion
            || selected.AssetLifecycleVersion
                != plan.ReplacementLifecycleVersion
            || !StringComparer.OrdinalIgnoreCase.Equals(
                selected.RelativePath,
                plan.Target.RelativePath)
            || selected.Size != plan.Target.Size
            || selected.LastWriteTimeUtc != plan.Target.LastWriteTimeUtc
            || !StringComparer.OrdinalIgnoreCase.Equals(
                selected.Sha256,
                plan.Target.Sha256))
        {
            throw new InvalidOperationException(
                "The replacement plan target differs from the persisted match.");
        }
    }

    private static ConflictCase RehydrateChosenConflict(ConflictCaseRow row)
    {
        ConflictCase aggregate = ConflictCase.Open(
            row.Id,
            row.InboxItemId,
            row.InputSha256,
            row.TargetFilename,
            row.Matches.Select(match => match.Id).ToArray());
        aggregate.Choose(
            row.Resolution
                ?? throw new InvalidOperationException(
                    "A chosen conflict case has no resolution."),
            row.SelectedMatchId);
        return aggregate;
    }

    private sealed record OldAssetSnapshot(
        Guid Id,
        string ActualFilename,
        string RelativePath,
        MediaKind MediaKind,
        string? DisplayName,
        long Size,
        string Sha256,
        Guid? SeriesId,
        Guid[] AuthorIds,
        Guid[] TagIds,
        long MetadataVersion,
        long LifecycleVersion,
        LibraryLifecycleState LifecycleState,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset UpdatedAtUtc)
    {
        public static OldAssetSnapshot From(MediaAssetRow asset) =>
            new(
                asset.Id,
                asset.ActualFilename,
                asset.RelativePath,
                asset.MediaKind,
                asset.DisplayName,
                asset.Size,
                asset.Sha256,
                asset.SeriesId,
                asset.Authors
                    .OrderBy(link => link.Ordinal)
                    .Select(link => link.AuthorId)
                    .ToArray(),
                asset.Tags
                    .OrderBy(link => link.Ordinal)
                    .Select(link => link.TagId)
                    .ToArray(),
                asset.MetadataVersion,
                asset.LifecycleVersion,
                asset.LifecycleState,
                asset.CreatedAtUtc,
                asset.UpdatedAtUtc);
    }

    private sealed record CommitPreflight(
        IngestOperationStage Stage,
        Guid? AssetId,
        Guid? ReplacementAssetId,
        long? ReplacementAssetMetadataVersion,
        long? ReplacementAssetLifecycleVersion,
        MediaKind MediaKind,
        long SourceSize,
        string SourceSha256,
        string TargetFilename,
        string MetadataSnapshotJson);

    private sealed record MappingCandidate(
        ComicPageRow Page,
        int Score,
        string MatchKind);

    private readonly record struct ComicWeakFingerprint(
        long? Crc32,
        long Length,
        long? CompressedLength,
        int Width,
        int Height,
        string ImageFormat);

    private sealed record MetadataSnapshot(
        string? DisplayName,
        Guid[] AuthorIds,
        Guid? SeriesId,
        Guid[] TagIds,
        long MetadataVersion,
        string? ComicSourceManifestJson = null,
        Guid? ExpectedComicSourceStageOperationId = null,
        string? ExpectedComicSourceStagingKind = null,
        string? ExplicitComicFolderImportIntentJson = null,
        string? ComicSourcePreCopyRegistrationJson = null)
    {
        public static MetadataSnapshot From(
            IngestPreparation preparation)
        {
            string? explicitIntentJson =
                preparation.ExplicitImportIntent is null
                    ? null
                    : JsonSerializer.Serialize(
                        RequireValidExplicitComicFolderImportIntent(
                            preparation.ExplicitImportIntent));
            return new(
                preparation.DisplayName,
                preparation.AuthorIds.ToArray(),
                preparation.SeriesId,
                preparation.TagIds.ToArray(),
                preparation.MetadataVersion,
                preparation.ExpectedComicSourceManifest?.Kind
                    == ComicSourceKind.ImageDirectory
                    ? JsonSerializer.Serialize(
                        PersistedDirectorySourceManifest.From(
                            preparation.ExpectedComicSourceManifest))
                    : null,
                preparation.ExpectedComicSourceStageOperationId
                    is Guid stageOperationId
                    && stageOperationId != Guid.Empty
                        ? stageOperationId
                        : null,
                preparation.ExpectedComicSourceStagingKind
                    is ComicSourceStagingKind stagingKind
                    && Enum.IsDefined(stagingKind)
                        ? stagingKind.ToString()
                        : null,
                explicitIntentJson,
                null);
        }
    }

    private sealed record PersistedDirectorySourceManifest(
        string SourceSha256,
        long SourceLength,
        ComicDirectoryFile[] DirectoryFiles,
        string[] Directories,
        ComicContentPage[] Pages,
        PersistedPageTime[] PageTimes)
    {
        public static PersistedDirectorySourceManifest From(
            ComicSourceManifest manifest)
        {
            if (manifest.Kind != ComicSourceKind.ImageDirectory
                || manifest.DirectoryFiles is null
                || manifest.Directories is null)
                throw new InvalidOperationException(
                    "A directory comic manifest is required.");
            return new(
                manifest.SourceSha256,
                manifest.SourceLength,
                manifest.DirectoryFiles.ToArray(),
                manifest.Directories.ToArray(),
                manifest.Pages.ToArray(),
                manifest.PageTimes
                    .Select(item => new PersistedPageTime(
                        item.Key,
                        item.Value))
                    .ToArray());
        }

        public ComicSourceManifest ToManifest()
        {
            Dictionary<Guid, ComicSourceTimeFacts> times =
                PageTimes.ToDictionary(
                    time => time.PageId,
                    time => time.Facts);
            ComicSourceManifest manifest =
                ComicSourceManifest.FromDirectory(
                    DirectoryFiles,
                    Directories,
                    Pages,
                    times);
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    manifest.SourceSha256,
                    SourceSha256)
                || manifest.SourceLength != SourceLength)
                throw new ComicException(
                    ComicErrorCode.SourceChanged);
            return manifest;
        }
    }

    private sealed record PersistedComicSourcePreCopyRegistration(
        Guid? IngestOperationId,
        Guid StageOperationId,
        string StagingKind,
        string StageRootPath,
        RootIdentity StageRootIdentity,
        string PayloadPath,
        RootIdentity PayloadIdentity,
        PersistedDirectorySourceManifest Manifest)
    {
        public static PersistedComicSourcePreCopyRegistration From(
            ComicSourcePreCopyRegistration registration) =>
            new(
                registration.IngestOperationId,
                registration.StageOperationId,
                registration.StagingKind.ToString(),
                registration.StageRootPath,
                registration.StageRootIdentity,
                registration.PayloadPath,
                registration.PayloadIdentity,
                PersistedDirectorySourceManifest.From(
                    registration.Manifest));

        public ComicSourcePreCopyRegistration ToRegistration()
        {
            if (!Enum.TryParse(
                    StagingKind,
                    ignoreCase: false,
                    out ComicSourceStagingKind kind)
                || !Enum.IsDefined(kind))
            {
                throw new InvalidOperationException(
                    "The pre-copy comic staging kind is invalid.");
            }

            return new ComicSourcePreCopyRegistration(
                StageOperationId,
                kind,
                StageRootPath,
                StageRootIdentity,
                PayloadPath,
                PayloadIdentity,
                Manifest.ToManifest(),
                IngestOperationId);
        }
    }

    private sealed record PersistedPageTime(
        Guid PageId,
        ComicSourceTimeFacts Facts);
}
