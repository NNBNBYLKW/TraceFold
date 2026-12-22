using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Durable software import ledger and publication registration. This store never
/// performs filesystem IO, adopts a target, or restores a live capability from a row.
/// </summary>
public sealed class EfSoftwareImportStore :
    ISoftwareImportStore,
    ISoftwareSourceCleanupStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;
    private readonly TimeProvider _time;

    public EfSoftwareImportStore(
        IDbContextFactory<MediaDesktopDbContext> contextFactory,
        TimeProvider? timeProvider = null)
    {
        _contexts = contextFactory
            ?? throw new ArgumentNullException(nameof(contextFactory));
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<SoftwareImportReceipt?> GetImportAsync(
        Guid importOperationId,
        CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty)
            throw Invalid(SoftwareImportPhase.ReadOperation);
        return await ExecuteAsync<SoftwareImportReceipt?>(
            SoftwareImportPhase.ReadOperation,
            transactional: false,
            async (context, resources) =>
            {
                SoftwareImportOperationRow? row = await context
                    .SoftwareImportOperations
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        item => item.ImportOperationId
                            == importOperationId,
                        cancellationToken);
                if (row is null) return (null, null);
                SoftwareImportIntent intent = ReadIntent(row);
                SoftwareImportReceipt receipt =
                    BuildCleanupReceipt(row, intent);
                if (receipt.State ==
                    SoftwareImportState.Committed)
                {
                    resources.MarkKnownCommitConfirmed();
                }
                return (receipt, receipt);
            },
            recover: null,
            error => Failure(
                SoftwareImportCode.RecoveryRequired,
                SoftwareImportPhase.ReadOperation,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: false,
            cancellationToken);
    }

    public async Task<SoftwareSourceCleanupObservation?> ReadAsync(
        Guid importOperationId,
        CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty)
            throw Invalid(SoftwareImportPhase.Cleanup);
        return await ExecuteAsync<SoftwareSourceCleanupObservation?>(
            SoftwareImportPhase.Cleanup,
            transactional: false,
            async (context, resources) =>
            {
                SoftwareImportOperationRow? row = await context
                    .SoftwareImportOperations
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        item => item.ImportOperationId
                            == importOperationId,
                        cancellationToken);
                if (row is null) return (null, null);
                SoftwareImportIntent intent = ReadIntent(row);
                SoftwareImportReceipt receipt =
                    BuildCleanupReceipt(row, intent);
                if (row.State == SoftwareImportState.Committed
                    && row.CommitKnowledge
                        == SoftwareImportCommitKnowledge.Confirmed)
                {
                    resources.MarkKnownCommitConfirmed();
                }
                SoftwareSourceCleanupObservation observation =
                    await BuildCleanupObservationAsync(
                        context,
                        row,
                        intent,
                        receipt,
                        cancellationToken);
                return (observation, receipt);
            },
            recover: null,
            error => Failure(
                SoftwareImportCode.RecoveryRequired,
                SoftwareImportPhase.Cleanup,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: false,
            cancellationToken);
    }

    public async Task<SoftwareSourceCleanupObservation> KeepAsync(
        SoftwareSourceKeepRequest request,
        CancellationToken cancellationToken)
    {
        ValidateKeepRequest(request);
        return await ExecuteAsync<SoftwareSourceCleanupObservation>(
            SoftwareImportPhase.Cleanup,
            transactional: true,
            async (context, resources) =>
            {
                SoftwareImportOperationRow row =
                    await RequireRowAsync(
                        context,
                        request.ImportOperationId,
                        SoftwareImportPhase.Cleanup,
                        cancellationToken);
                SoftwareImportIntent intent = ReadIntent(row);
                SoftwareImportReceipt receipt =
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken);
                if (row.PackageId != request.PackageId
                    || !StringComparer.Ordinal.Equals(
                        row.IntentFingerprint,
                        request.ExpectedIntentFingerprint)
                    || receipt.Published is null
                    || receipt.Published != request.ExpectedPublished)
                {
                    throw CleanupConflict(receipt);
                }

                SoftwareSourceCleanupObservation observation =
                    await BuildCleanupObservationAsync(
                        context,
                        row,
                        intent,
                        receipt,
                        cancellationToken);
                if (row.SourceCleanupState
                    == SoftwareSourceCleanupState.Declined)
                {
                    if (request.ExpectedState
                        != SoftwareSourceCleanupState.Declined)
                    {
                        throw CleanupConflict(receipt);
                    }
                    resources.MarkKnownCommitConfirmed();
                    return (observation, receipt);
                }
                if (row.SourceCleanupState
                        != request.ExpectedState
                    || request.ExpectedState
                        != SoftwareSourceCleanupState.Kept)
                {
                    throw CleanupConflict(receipt);
                }
                if (observation.Eligibility
                    != SoftwareSourceCleanupEligibility.Eligible)
                {
                    throw CleanupUnsupported(
                        receipt,
                        observation.IneligibilityCode);
                }

                int changed = await context.SoftwareImportOperations
                    .Where(item =>
                        item.ImportOperationId == row.ImportOperationId
                        && item.PackageId == request.PackageId
                        && item.IntentFingerprint
                            == request.ExpectedIntentFingerprint
                        && item.SourceCleanupState
                            == SoftwareSourceCleanupState.Kept)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(
                                item => item.SourceCleanupState,
                                SoftwareSourceCleanupState.Declined),
                        cancellationToken);
                if (changed == 0)
                {
                    SoftwareImportOperationRow? raced = await context
                        .SoftwareImportOperations
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            item => item.ImportOperationId
                                == request.ImportOperationId,
                            cancellationToken);
                    if (raced is not null
                        && raced.PackageId == request.PackageId
                        && StringComparer.Ordinal.Equals(
                            raced.IntentFingerprint,
                            request.ExpectedIntentFingerprint)
                        && raced.SourceCleanupState
                            == SoftwareSourceCleanupState.Declined)
                    {
                        if (request.ExpectedState
                            != SoftwareSourceCleanupState.Declined)
                        {
                            throw CleanupConflict(receipt);
                        }
                        SoftwareImportIntent racedIntent =
                            ReadIntent(raced);
                        SoftwareImportReceipt racedReceipt =
                            BuildCleanupReceipt(raced, racedIntent);
                        if (racedReceipt.Published
                            == request.ExpectedPublished)
                        {
                            resources.MarkKnownCommitConfirmed();
                            return (
                                await BuildCleanupObservationAsync(
                                    context,
                                    raced,
                                    racedIntent,
                                    racedReceipt,
                                    cancellationToken),
                                racedReceipt);
                        }
                    }
                    throw CleanupConflict(receipt);
                }
                row.SourceCleanupState =
                    SoftwareSourceCleanupState.Declined;
                resources.MarkTransactionCommitAttempted();
                await resources.Transaction.CommitAsync(
                    cancellationToken);
                resources.MarkTransactionCommitted();
                resources.MarkKnownCommitConfirmed();
                observation = await BuildCleanupObservationAsync(
                    context,
                    row,
                    intent,
                    receipt,
                    cancellationToken);
                return (observation, receipt);
            },
            recover: null,
            error => Failure(
                SoftwareImportCode.CleanupUnknown,
                SoftwareImportPhase.Cleanup,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: false,
            cancellationToken);
    }

    public async Task<PreparedImportReceipt> PrepareImportAsync(
        SoftwareImportIntent intent,
        CancellationToken cancellationToken)
    {
        ValidateIntent(intent);
        string intentJson = SerializeIntent(intent);
        DateTimeOffset now = _time.GetUtcNow();
        return await ExecuteAsync<PreparedImportReceipt>(
            SoftwareImportPhase.Prepare,
            transactional: true,
            async (context, resources) =>
            {
                IDbContextTransaction transaction =
                    resources.Transaction;
                SoftwareImportOperationRow? existing =
                    await context.SoftwareImportOperations
                        .SingleOrDefaultAsync(
                            item => item.ImportOperationId
                                == intent.ImportOperationId,
                            cancellationToken);
                if (existing is not null)
                {
                    PreparedImportReceipt previous =
                        await ExistingPreparedAsync(
                            context,
                            existing,
                            intent,
                            cancellationToken);
                    resources.MarkKnownCommitConfirmed();
                    return (previous, previous.Operation);
                }
                if (await context.SoftwareImportOperations.AnyAsync(
                        item => item.PackageId
                            == intent.ProposedPackageId,
                        cancellationToken))
                {
                    throw Conflict(SoftwareImportPhase.Prepare);
                }
                if (await context.MediaAssets.AnyAsync(
                        item => item.Id == intent.ProposedPackageId,
                        cancellationToken))
                {
                    throw Conflict(SoftwareImportPhase.Prepare);
                }

                var row = new SoftwareImportOperationRow
                {
                    ImportOperationId = intent.ImportOperationId,
                    PackageId = intent.ProposedPackageId,
                    IntentFingerprint = intent.Fingerprint,
                    IntentJson = intentJson,
                    State = SoftwareImportState.Prepared,
                    CommitKnowledge =
                        SoftwareImportCommitKnowledge.Confirmed,
                    PayloadVersion = 1,
                    SourceCleanupState =
                        SoftwareSourceCleanupState.Kept,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                };
                context.SoftwareImportOperations.Add(row);
                await context.SaveChangesAsync(cancellationToken);
                resources.MarkTransactionCommitAttempted();
                await transaction.CommitAsync(cancellationToken);
                resources.MarkTransactionCommitted();
                SoftwareImportReceipt receipt =
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken);
                return (
                    new PreparedImportReceipt(
                        receipt,
                        intent,
                        SoftwareImportCommitKnowledge.Confirmed),
                    receipt);
            },
            async _ =>
            {
                PreparedImportReceipt? recovered =
                    await TryRecoverPreparedAsync(
                        intent,
                        cancellationToken);
                return (
                    recovered is not null,
                    recovered!);
            },
            error => Failure(
                SoftwareImportCode.Failed,
                SoftwareImportPhase.Prepare,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: false,
            cancellationToken);
    }

    public async Task<StagingAssociationReceipt>
        RecordStagingAssociationAsync(
            Guid importOperationId,
            SoftwareStagingAssociation association,
            CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty || association is null)
            throw Invalid(SoftwareImportPhase.AssociateStaging);
        return await ExecuteAsync<StagingAssociationReceipt>(
            SoftwareImportPhase.AssociateStaging,
            transactional: true,
            async (context, resources) =>
            {
                SoftwareImportOperationRow row =
                    await RequireRowAsync(
                        context,
                        importOperationId,
                        SoftwareImportPhase.AssociateStaging,
                        cancellationToken);
                SoftwareImportIntent intent = ReadIntent(row);
                ValidateAssociation(row, intent, association);
                if (row.StageOperationId is not null)
                {
                    if (!MatchesStage(row, association))
                    {
                        throw Conflict(
                            SoftwareImportPhase.AssociateStaging,
                            await ToReceiptAsync(
                                context,
                                row,
                                intent,
                                cancellationToken));
                    }
                    SoftwareImportReceipt previous =
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken);
                    resources.MarkKnownCommitConfirmed();
                    return (
                        new StagingAssociationReceipt(
                            previous,
                            SoftwareImportCommitKnowledge.Confirmed),
                        previous);
                }
                if (row.State != SoftwareImportState.Prepared)
                {
                    throw Conflict(
                        SoftwareImportPhase.AssociateStaging,
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken));
                }

                row.StageOperationId = association.OperationId;
                row.StageOperationRootJson =
                    SerializeRootSnapshot(
                        association.OperationRoot);
                row.StagePayloadVolumeSerialNumber =
                    VolumeSerial(association.PayloadIdentity);
                row.StagePayloadFileId =
                    association.PayloadIdentity.FileId;
                row.StagePayloadPath = association.PayloadPath;
                row.State =
                    SoftwareImportState.StagingAssociated;
                row.CommitKnowledge =
                    SoftwareImportCommitKnowledge.Confirmed;
                row.UpdatedAtUtc = _time.GetUtcNow();
                await context.SaveChangesAsync(cancellationToken);
                resources.MarkTransactionCommitAttempted();
                await resources.Transaction.CommitAsync(
                    cancellationToken);
                resources.MarkTransactionCommitted();
                SoftwareImportReceipt receipt =
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken);
                return (
                    new StagingAssociationReceipt(
                        receipt,
                        SoftwareImportCommitKnowledge.Confirmed),
                    receipt);
            },
            async _ =>
            {
                StagingAssociationReceipt? recovered =
                    await TryRecoverStagingAsync(
                        importOperationId,
                        association,
                        cancellationToken);
                return (
                    recovered is not null,
                    recovered!);
            },
            error => Failure(
                SoftwareImportCode.Failed,
                SoftwareImportPhase.AssociateStaging,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: false,
            cancellationToken);
    }

    public async Task<PublicationTargetReceipt>
        RecordPublicationTargetAsync(
            Guid importOperationId,
            SoftwarePublicationTargetBinding target,
            CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty || target is null)
            throw Invalid(SoftwareImportPhase.BindPublicationTarget);
        return await ExecuteAsync<PublicationTargetReceipt>(
            SoftwareImportPhase.BindPublicationTarget,
            transactional: true,
            async (context, resources) =>
            {
                SoftwareImportOperationRow row =
                    await RequireRowAsync(
                        context,
                        importOperationId,
                        SoftwareImportPhase.BindPublicationTarget,
                        cancellationToken);
                SoftwareImportIntent intent = ReadIntent(row);
                ValidateTarget(row, intent, target);
                if (row.PublicationId is not null)
                {
                    if (!MatchesTarget(row, target))
                    {
                        throw Conflict(
                            SoftwareImportPhase
                                .BindPublicationTarget,
                            await ToReceiptAsync(
                                context,
                                row,
                                intent,
                                cancellationToken));
                    }
                    SoftwareImportReceipt previous =
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken);
                    resources.MarkKnownCommitConfirmed();
                    return (
                        new PublicationTargetReceipt(
                            previous,
                            SoftwareImportCommitKnowledge.Confirmed),
                        previous);
                }
                if (row.State
                    != SoftwareImportState.StagingAssociated)
                {
                    throw Conflict(
                        SoftwareImportPhase.BindPublicationTarget,
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken));
                }

                string normalizedTargetPath =
                    NormalizeStoredPath(
                        target.PlannedPayloadRelativePath);
                if (await context.SoftwareImportOperations.AnyAsync(
                        item => item.ImportOperationId
                                != importOperationId
                            && (item.PublicationId
                                    == target.PublicationId
                                || item.NormalizedPayloadRelativePath
                                    == normalizedTargetPath),
                        cancellationToken))
                {
                    throw Conflict(
                        SoftwareImportPhase.BindPublicationTarget,
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken));
                }

                row.PublicationId = target.PublicationId;
                row.ObservedContainerVolumeSerialNumber =
                    VolumeSerial(
                        target.ObservedContainerIdentity);
                row.ObservedContainerFileId =
                    target.ObservedContainerIdentity.FileId;
                row.ExpectedPayloadVolumeSerialNumber =
                    VolumeSerial(
                        target.ExpectedPayloadIdentity);
                row.ExpectedPayloadFileId =
                    target.ExpectedPayloadIdentity.FileId;
                row.ContainerRelativePath =
                    target.ContainerRelativePath;
                row.PlannedPayloadRelativePath =
                    target.PlannedPayloadRelativePath;
                row.NormalizedPayloadRelativePath =
                    normalizedTargetPath;
                row.PayloadSha256 = target.PayloadSha256;
                row.TargetObservedAtUtc =
                    target.ObservedAtUtc;
                row.PayloadVersion = target.PayloadVersion;
                row.State =
                    SoftwareImportState.PublicationTargetBound;
                row.CommitKnowledge =
                    SoftwareImportCommitKnowledge.Confirmed;
                row.UpdatedAtUtc = _time.GetUtcNow();
                await context.SaveChangesAsync(
                    cancellationToken);
                resources.MarkTransactionCommitAttempted();
                await resources.Transaction.CommitAsync(
                    cancellationToken);
                resources.MarkTransactionCommitted();
                SoftwareImportReceipt receipt =
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken);
                return (
                    new PublicationTargetReceipt(
                        receipt,
                        SoftwareImportCommitKnowledge.Confirmed),
                    receipt);
            },
            async _ =>
            {
                PublicationTargetReceipt? recovered =
                    await TryRecoverTargetAsync(
                        importOperationId,
                        target,
                        cancellationToken);
                return (
                    recovered is not null,
                    recovered!);
            },
            error => Failure(
                SoftwareImportCode.Failed,
                SoftwareImportPhase.BindPublicationTarget,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: false,
            cancellationToken);
    }

    public async Task<SoftwareImportReceipt> CommitPublishedAsync(
        Guid importOperationId,
        SoftwarePublishedBinding published,
        CancellationToken cancellationToken)
    {
        if (importOperationId == Guid.Empty || published is null)
            throw Invalid(SoftwareImportPhase.Commit);
        return await ExecuteAsync<SoftwareImportReceipt>(
            SoftwareImportPhase.Commit,
            transactional: true,
            async (context, resources) =>
            {
                SoftwareImportOperationRow row =
                    await RequireRowAsync(
                        context,
                        importOperationId,
                        SoftwareImportPhase.Commit,
                        cancellationToken);
                SoftwareImportIntent intent = ReadIntent(row);
                ValidatePublished(row, intent, published);

                if (row.State == SoftwareImportState.Committed)
                {
                    if (!MatchesPublished(row, published))
                    {
                        throw Conflict(
                            SoftwareImportPhase.Commit,
                            await ToReceiptAsync(
                                context,
                                row,
                                intent,
                                cancellationToken));
                    }
                    SoftwareImportReceipt previous =
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken);
                    resources.MarkKnownCommitConfirmed();
                    return (previous, previous);
                }
                if (row.State
                    != SoftwareImportState.PublicationTargetBound)
                {
                    throw Conflict(
                        SoftwareImportPhase.Commit,
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken));
                }
                if (await context.MediaAssets.AnyAsync(
                        item => item.Id == row.PackageId,
                        cancellationToken))
                {
                    throw Conflict(
                        SoftwareImportPhase.Commit,
                        await ToReceiptAsync(
                            context,
                            row,
                            intent,
                            cancellationToken));
                }

                DateTimeOffset now = _time.GetUtcNow();
                string filename = PackageFilename(intent);
                var asset = new MediaAssetRow
                {
                    Id = row.PackageId,
                    MediaKind = MediaKind.Software,
                    ActualFilename = filename,
                    RelativePath =
                        published.ObservedPayloadRelativePath,
                    NormalizedRelativePath =
                        NormalizeStoredPath(
                            published
                                .ObservedPayloadRelativePath),
                    StorageRoot =
                        LibraryStorageRoot.Software,
                    DisplayName = intent.DisplayName,
                    Size = intent.Payload.TotalFileBytes,
                    Sha256 = intent.Payload.PayloadSha256,
                    MetadataVersion = 0,
                    LifecycleState =
                        LibraryLifecycleState.Active,
                    LifecycleVersion = 1,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                };
                var package = new SoftwarePackageRow
                {
                    AssetId = row.PackageId,
                    ImportOperationId =
                        row.ImportOperationId,
                    StageOperationId =
                        row.StageOperationId!.Value,
                    PublicationId =
                        row.PublicationId!.Value,
                    SourceKind = intent.Source.SourceKind,
                    SourceFullPath =
                        intent.Source.SourceFullPath,
                    SourceLength =
                        intent.Source.SourceLength,
                    SourceSha256 =
                        intent.Source.SourceSha256,
                    SourceInventorySha256 =
                        intent.Source.InventorySha256,
                    TotalCompressedBytes =
                        intent.Source.TotalCompressedBytes,
                    RelativePayloadPath =
                        published.ObservedPayloadRelativePath,
                    NormalizedRelativePath =
                        NormalizeStoredPath(
                            published
                                .ObservedPayloadRelativePath),
                    PayloadSha256 =
                        intent.Payload.PayloadSha256,
                    PayloadVersion = row.PayloadVersion,
                    TotalFileBytes =
                        intent.Payload.TotalFileBytes,
                    FileCount = intent.Payload.FileCount,
                    DirectoryCount =
                        intent.Payload.DirectoryCount,
                    ContainerVolumeSerialNumber =
                        row.ObservedContainerVolumeSerialNumber!,
                    ContainerFileId =
                        row.ObservedContainerFileId!,
                    TargetPayloadVolumeSerialNumber =
                        VolumeSerial(
                            published
                                .ObservedTargetPayloadIdentity),
                    TargetPayloadFileId =
                        published
                            .ObservedTargetPayloadIdentity
                            .FileId,
                    PublishedAtUtc =
                        published.VerifiedAtUtc,
                    Asset = asset,
                };
                context.MediaAssets.Add(asset);
                context.SoftwarePackages.Add(package);
                foreach (SoftwareImportEntry entry
                         in intent.Entries)
                {
                    package.Entries.Add(new()
                    {
                        AssetId = package.AssetId,
                        RawOrdinal = entry.RawOrdinal,
                        RelativePath = entry.RelativePath,
                        CollisionKey =
                            CollisionKey(
                                entry.RelativePath),
                        Kind = entry.Kind,
                        Length = entry.Length,
                        Sha256 = entry.Sha256,
                    });
                }
                for (int ordinal = 0;
                     ordinal < intent.LaunchEntries.Count;
                     ordinal++)
                {
                    SoftwareLaunchEntry launch =
                        intent.LaunchEntries[ordinal];
                    package.LaunchEntries.Add(new()
                    {
                        AssetId = package.AssetId,
                        Ordinal = ordinal,
                        RelativeFile =
                            launch.RelativeFile,
                        ArgumentsJson =
                            JsonSerializer.Serialize(
                                launch.Arguments.ToArray(),
                                JsonOptions),
                        RelativeWorkingDirectory =
                            launch
                                .RelativeWorkingDirectory,
                    });
                }

                row.ObservedTargetPayloadVolumeSerialNumber =
                    VolumeSerial(
                        published
                            .ObservedTargetPayloadIdentity);
                row.ObservedTargetPayloadFileId =
                    published
                        .ObservedTargetPayloadIdentity
                        .FileId;
                row.ObservedPayloadRelativePath =
                    published.ObservedPayloadRelativePath;
                row.PublishedVerifiedAtUtc =
                    published.VerifiedAtUtc;
                row.State = SoftwareImportState.Committed;
                row.CommitKnowledge =
                    SoftwareImportCommitKnowledge.Confirmed;
                row.CommittedAtUtc = now;
                row.UpdatedAtUtc = now;
                await context.SaveChangesAsync(
                    cancellationToken);
                resources.MarkTransactionCommitAttempted();
                await resources.Transaction.CommitAsync(
                    cancellationToken);
                resources.MarkTransactionCommitted();
                SoftwareImportReceipt receipt =
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken);
                return (receipt, receipt);
            },
            async _ =>
            {
                SoftwareImportReceipt? recovered =
                    await TryRecoverCommittedAsync(
                        importOperationId,
                        published);
                return (
                    recovered is not null,
                    recovered!);
            },
            error => Failure(
                SoftwareImportCode.Failed,
                SoftwareImportPhase.Commit,
                SoftwareImportCommitKnowledge.Unknown,
                error),
            recoverCancellation: true,
            cancellationToken);
    }

    private async Task<PreparedImportReceipt> ExistingPreparedAsync(
        MediaDesktopDbContext context,
        SoftwareImportOperationRow row,
        SoftwareImportIntent request,
        CancellationToken cancellationToken)
    {
        if (!StringComparer.Ordinal.Equals(
                row.IntentFingerprint,
                request.Fingerprint))
        {
            throw Conflict(
                SoftwareImportPhase.Prepare);
        }
        SoftwareImportIntent stored = ReadIntent(row);
        if (!StringComparer.Ordinal.Equals(
                stored.Fingerprint,
                request.Fingerprint))
        {
            throw Corrupt(SoftwareImportPhase.Prepare);
        }
        return new(
            await ToReceiptAsync(
                context,
                row,
                stored,
                cancellationToken),
            stored,
            SoftwareImportCommitKnowledge.Confirmed);
    }

    private async Task<PreparedImportReceipt?>
        TryRecoverPreparedAsync(
            SoftwareImportIntent request,
            CancellationToken cancellationToken)
        => await TryReadAsync(
            SoftwareImportPhase.Prepare,
            async context =>
            {
                SoftwareImportOperationRow? row =
                    await context.SoftwareImportOperations
                        .SingleOrDefaultAsync(
                            item => item.ImportOperationId
                                == request.ImportOperationId,
                            cancellationToken);
                return row is null
                    ? null
                    : await ExistingPreparedAsync(
                        context,
                        row,
                        request,
                        cancellationToken);
            },
            value => value.Operation,
            cancellationToken);

    private async Task<StagingAssociationReceipt?>
        TryRecoverStagingAsync(
            Guid importOperationId,
            SoftwareStagingAssociation association,
            CancellationToken cancellationToken)
        => await TryReadAsync(
            SoftwareImportPhase.AssociateStaging,
            async context =>
            {
                SoftwareImportOperationRow? row =
                    await context.SoftwareImportOperations
                        .SingleOrDefaultAsync(
                            item => item.ImportOperationId
                                == importOperationId,
                            cancellationToken);
                if (row?.StageOperationId is null
                    || !MatchesStage(row, association))
                {
                    return null;
                }
                SoftwareImportIntent intent =
                    ReadIntent(row);
                return new StagingAssociationReceipt(
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken),
                    SoftwareImportCommitKnowledge.Confirmed);
            },
            value => value.Operation,
            cancellationToken);

    private async Task<PublicationTargetReceipt?>
        TryRecoverTargetAsync(
            Guid importOperationId,
            SoftwarePublicationTargetBinding target,
            CancellationToken cancellationToken)
        => await TryReadAsync(
            SoftwareImportPhase.BindPublicationTarget,
            async context =>
            {
                SoftwareImportOperationRow? row =
                    await context.SoftwareImportOperations
                        .SingleOrDefaultAsync(
                            item => item.ImportOperationId
                                == importOperationId,
                            cancellationToken);
                if (row?.PublicationId is null
                    || !MatchesTarget(row, target))
                {
                    return null;
                }
                SoftwareImportIntent intent =
                    ReadIntent(row);
                return new PublicationTargetReceipt(
                    await ToReceiptAsync(
                        context,
                        row,
                        intent,
                        cancellationToken),
                    SoftwareImportCommitKnowledge.Confirmed);
            },
            value => value.Operation,
            cancellationToken);

    private async Task<SoftwareImportReceipt?>
        TryRecoverCommittedAsync(
            Guid importOperationId,
            SoftwarePublishedBinding published)
    {
        try
        {
            SoftwareImportReceipt? receipt =
                await GetImportAsync(
                    importOperationId,
                    CancellationToken.None);
            return receipt is
                {
                    State: SoftwareImportState.Committed,
                    Published: { } actual
                }
                && MatchesPublished(actual, published)
                    ? receipt
                    : null;
        }
        catch (SoftwareImportException error)
            when (error.RetainedResource is not null)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<SoftwareImportOperationRow> RequireRowAsync(
        MediaDesktopDbContext context,
        Guid importOperationId,
        SoftwareImportPhase phase,
        CancellationToken cancellationToken) =>
        await context.SoftwareImportOperations
            .SingleOrDefaultAsync(
                item => item.ImportOperationId == importOperationId,
                cancellationToken)
        ?? throw new SoftwareImportException(
            SoftwareImportCode.RecoveryRequired,
            phase,
            SoftwareImportCommitKnowledge.Unknown);

    private async Task<SoftwareImportReceipt> ToReceiptAsync(
        MediaDesktopDbContext context,
        SoftwareImportOperationRow row,
        SoftwareImportIntent intent,
        CancellationToken cancellationToken)
    {
        SoftwareStagingAssociation? staging =
            BuildStagingAssociation(row, intent);
        SoftwarePublicationTargetBinding? target =
            BuildTarget(row);
        SoftwarePublishedBinding? published =
            BuildPublished(row, target);
        SoftwarePackageSnapshot? package = null;
        if (row.State == SoftwareImportState.Committed)
        {
            SoftwarePackageRow? stored = await context
                .SoftwarePackages
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.AssetId == row.PackageId,
                    cancellationToken);
            MediaAssetRow? asset = await context.MediaAssets
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.Id == row.PackageId,
                    cancellationToken);
            if (stored is null || asset is null)
                throw Corrupt(SoftwareImportPhase.ReadOperation);
            package = new(
                stored.AssetId,
                stored.ImportOperationId,
                stored.PublicationId,
                stored.RelativePayloadPath,
                stored.PayloadSha256,
                stored.PayloadVersion,
                stored.TotalFileBytes,
                stored.FileCount,
                stored.DirectoryCount,
                asset.MetadataVersion,
                asset.LifecycleVersion);
        }
        return new(
            row.ImportOperationId,
            row.PackageId,
            row.IntentFingerprint,
            row.State,
            staging,
            target,
            published,
            package);
    }

    private static SoftwareImportReceipt BuildCleanupReceipt(
        SoftwareImportOperationRow row,
        SoftwareImportIntent intent)
    {
        SoftwareStagingAssociation? staging =
            BuildStagingAssociation(row, intent);
        SoftwarePublicationTargetBinding? target =
            BuildTarget(row);
        SoftwarePublishedBinding? published =
            BuildPublished(row, target);
        return new(
            row.ImportOperationId,
            row.PackageId,
            row.IntentFingerprint,
            row.State,
            staging,
            target,
            published);
    }

    private async Task<SoftwareSourceCleanupObservation>
        BuildCleanupObservationAsync(
            MediaDesktopDbContext context,
            SoftwareImportOperationRow row,
            SoftwareImportIntent intent,
            SoftwareImportReceipt receipt,
            CancellationToken cancellationToken)
    {
        string? ineligibilityCode = null;
        SoftwarePublishedBinding? published = receipt.Published;
        if (row.State != SoftwareImportState.Committed)
        {
            ineligibilityCode = SoftwareSourceCleanupCode.NotCommitted;
        }
        else if (row.CommitKnowledge
            != SoftwareImportCommitKnowledge.Confirmed)
        {
            ineligibilityCode =
                SoftwareSourceCleanupCode.CommitNotConfirmed;
        }
        else if (intent.Source.SourceKind
            != SoftwarePackageSourceKind.Directory)
        {
            ineligibilityCode =
                SoftwareSourceCleanupCode.SourceNotDirectory;
        }
        else if (published is null)
        {
            ineligibilityCode =
                SoftwareSourceCleanupCode.PublicationMissing;
        }
        else
        {
            SoftwarePackageRow? package = await context
                .SoftwarePackages
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.AssetId == row.PackageId,
                    cancellationToken);
            MediaAssetRow? asset = await context.MediaAssets
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.Id == row.PackageId,
                    cancellationToken);
            if (package is null || asset is null)
            {
                ineligibilityCode =
                    SoftwareSourceCleanupCode.AssetMissing;
            }
            else if (!MatchesRegistration(
                         row,
                         intent,
                         published,
                         package,
                         asset))
            {
                ineligibilityCode =
                    SoftwareSourceCleanupCode.RegistrationMismatch;
            }
            else if (asset.StorageRoot
                != LibraryStorageRoot.Software)
            {
                ineligibilityCode =
                    SoftwareSourceCleanupCode.StorageRootMismatch;
            }
            else if (asset.LifecycleState
                != LibraryLifecycleState.Active)
            {
                ineligibilityCode =
                    SoftwareSourceCleanupCode.LifecycleNotActive;
            }
        }
        ineligibilityCode ??= row.SourceCleanupState switch
        {
            SoftwareSourceCleanupState.Completed =>
                SoftwareSourceCleanupCode.DecisionCompleted,
            SoftwareSourceCleanupState.Failed =>
                SoftwareSourceCleanupCode.DecisionFailed,
            SoftwareSourceCleanupState.Unknown =>
                SoftwareSourceCleanupCode.DecisionUnknown,
            SoftwareSourceCleanupState.Kept
                or SoftwareSourceCleanupState.Declined => null,
            _ => SoftwareSourceCleanupCode.DecisionUnknown
        };
        SoftwareSourceCleanupEligibility eligibility =
            row.SourceCleanupState switch
            {
                SoftwareSourceCleanupState.Declined =>
                    SoftwareSourceCleanupEligibility.AlreadyDeclined,
                SoftwareSourceCleanupState.Kept
                    when ineligibilityCode is null =>
                    SoftwareSourceCleanupEligibility.Eligible,
                _ => SoftwareSourceCleanupEligibility.Ineligible
            };
        return new(
            row.ImportOperationId,
            row.PackageId,
            row.SourceCleanupState,
            eligibility,
            row.CommitKnowledge,
            intent,
            published,
            row.ErrorCode,
            ineligibilityCode);
    }

    private static bool MatchesRegistration(
        SoftwareImportOperationRow row,
        SoftwareImportIntent intent,
        SoftwarePublishedBinding published,
        SoftwarePackageRow package,
        MediaAssetRow asset) =>
        package.AssetId == row.PackageId
        && package.ImportOperationId == row.ImportOperationId
        && package.StageOperationId
            == published.Target.StageOperationId
        && package.PublicationId
            == published.Target.PublicationId
        && package.SourceKind == intent.Source.SourceKind
        && StringComparer.Ordinal.Equals(
            package.SourceFullPath,
            intent.Source.SourceFullPath)
        && package.SourceLength == intent.Source.SourceLength
        && StringComparer.OrdinalIgnoreCase.Equals(
            package.SourceSha256,
            intent.Source.SourceSha256)
        && StringComparer.OrdinalIgnoreCase.Equals(
            package.SourceInventorySha256,
            intent.Source.InventorySha256)
        && package.TotalCompressedBytes
            == intent.Source.TotalCompressedBytes
        && StringComparer.Ordinal.Equals(
            package.RelativePayloadPath,
            published.ObservedPayloadRelativePath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            package.NormalizedRelativePath,
            NormalizeStoredPath(
                published.ObservedPayloadRelativePath))
        && StringComparer.OrdinalIgnoreCase.Equals(
            package.PayloadSha256,
            intent.Payload.PayloadSha256)
        && package.PayloadVersion == row.PayloadVersion
        && package.TotalFileBytes == intent.Payload.TotalFileBytes
        && package.FileCount == intent.Payload.FileCount
        && package.DirectoryCount == intent.Payload.DirectoryCount
        && StringComparer.Ordinal.Equals(
            package.ContainerVolumeSerialNumber,
            VolumeSerial(
                published.Target.ObservedContainerIdentity))
        && StringComparer.Ordinal.Equals(
            package.ContainerFileId,
            published.Target.ObservedContainerIdentity.FileId)
        && StringComparer.Ordinal.Equals(
            package.TargetPayloadVolumeSerialNumber,
            VolumeSerial(
                published.ObservedTargetPayloadIdentity))
        && StringComparer.Ordinal.Equals(
            package.TargetPayloadFileId,
            published.ObservedTargetPayloadIdentity.FileId)
        && package.PublishedAtUtc == published.VerifiedAtUtc
        && asset.Id == row.PackageId
        && asset.MediaKind == MediaKind.Software
        && StringComparer.Ordinal.Equals(
            asset.RelativePath,
            published.ObservedPayloadRelativePath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            asset.NormalizedRelativePath,
            package.NormalizedRelativePath)
        && asset.Size == intent.Payload.TotalFileBytes
        && StringComparer.OrdinalIgnoreCase.Equals(
            asset.Sha256,
            intent.Payload.PayloadSha256);

    private static void ValidateKeepRequest(
        SoftwareSourceKeepRequest request)
    {
        if (request is null
            || request.ImportOperationId == Guid.Empty
            || request.PackageId == Guid.Empty
            || string.IsNullOrWhiteSpace(
                request.ExpectedIntentFingerprint)
            || request.ExpectedIntentFingerprint.Length != 64
            || !request.ExpectedIntentFingerprint.All(
                Uri.IsHexDigit)
            || request.ExpectedPublished is null
            || request.ExpectedState is not (
                SoftwareSourceCleanupState.Kept
                or SoftwareSourceCleanupState.Declined))
        {
            throw Invalid(SoftwareImportPhase.Cleanup);
        }
    }

    private static SoftwareStagingAssociation?
        BuildStagingAssociation(
            SoftwareImportOperationRow row,
            SoftwareImportIntent intent)
    {
        if (row.StageOperationId is null) return null;
        if (row.StageOperationRootJson is null
            || row.StagePayloadVolumeSerialNumber is null
            || row.StagePayloadFileId is null
            || row.StagePayloadPath is null)
        {
            throw Corrupt(
                SoftwareImportPhase.ReadOperation);
        }
        RootIdentitySnapshot root =
            ReadRootSnapshot(row.StageOperationRootJson);
        RootIdentity payload = new(
            ParseVolumeSerial(
                row.StagePayloadVolumeSerialNumber),
            row.StagePayloadFileId);
        return new(
            row.StageOperationId.Value,
            root,
            payload,
            row.StagePayloadPath,
            intent.Payload.Source,
            intent.Payload);
    }

    private static SoftwarePublicationTargetBinding? BuildTarget(
        SoftwareImportOperationRow row)
    {
        if (row.PublicationId is null) return null;
        if (row.StageOperationId is null
            || row.ObservedContainerVolumeSerialNumber is null
            || row.ObservedContainerFileId is null
            || row.ExpectedPayloadVolumeSerialNumber is null
            || row.ExpectedPayloadFileId is null
            || row.ContainerRelativePath is null
            || row.PlannedPayloadRelativePath is null
            || row.PayloadSha256 is null
            || row.TargetObservedAtUtc is null)
        {
            throw Corrupt(
                SoftwareImportPhase.ReadOperation);
        }
        return new(
            row.StageOperationId.Value,
            row.PublicationId.Value,
            new(
                ParseVolumeSerial(
                    row.ObservedContainerVolumeSerialNumber),
                row.ObservedContainerFileId),
            new(
                ParseVolumeSerial(
                    row.ExpectedPayloadVolumeSerialNumber),
                row.ExpectedPayloadFileId),
            row.ContainerRelativePath,
            row.PlannedPayloadRelativePath,
            row.PayloadSha256,
            row.TargetObservedAtUtc.Value,
            row.PayloadVersion);
    }

    private static SoftwarePublishedBinding? BuildPublished(
        SoftwareImportOperationRow row,
        SoftwarePublicationTargetBinding? target)
    {
        if (row.ObservedTargetPayloadVolumeSerialNumber is null)
            return null;
        if (target is null
            || row.ObservedTargetPayloadFileId is null
            || row.ObservedPayloadRelativePath is null
            || row.PublishedVerifiedAtUtc is null)
        {
            throw Corrupt(
                SoftwareImportPhase.ReadOperation);
        }
        return new(
            target,
            new(
                ParseVolumeSerial(
                    row.ObservedTargetPayloadVolumeSerialNumber),
                row.ObservedTargetPayloadFileId),
            row.ObservedPayloadRelativePath,
            row.PublishedVerifiedAtUtc.Value);
    }

    private static void ValidateIntent(SoftwareImportIntent? intent)
    {
        if (intent is null
            || intent.ImportOperationId == Guid.Empty
            || intent.ProposedPackageId == Guid.Empty
            || !IsSha256(intent.Fingerprint))
        {
            throw Invalid(SoftwareImportPhase.Prepare);
        }
    }

    private static void ValidateAssociation(
        SoftwareImportOperationRow row,
        SoftwareImportIntent intent,
        SoftwareStagingAssociation association)
    {
        if (association.OperationId == Guid.Empty
            || association.OperationId == row.ImportOperationId
            || association.OperationId == row.PackageId
            || !association.OperationRoot.AncestryVerified
            || association.PayloadIdentity
                == association.OperationRoot.Identity
            || !SameSource(association.Source, intent.Payload.Source)
            || !SamePayload(association.Payload, intent.Payload)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFileName(
                    Path.TrimEndingDirectorySeparator(
                        association.PayloadPath)),
                "payload")
            || !IsWithin(
                association.OperationRoot.CanonicalPath,
                association.PayloadPath))
        {
            throw Invalid(SoftwareImportPhase.AssociateStaging);
        }
    }

    private static void ValidateTarget(
        SoftwareImportOperationRow row,
        SoftwareImportIntent intent,
        SoftwarePublicationTargetBinding target)
    {
        if (row.StageOperationId is null
            || row.StagePayloadVolumeSerialNumber is null
            || row.StagePayloadFileId is null
            || target.StageOperationId != row.StageOperationId
            || target.PublicationId == Guid.Empty
            || target.PublicationId == row.ImportOperationId
            || target.PublicationId == row.PackageId
            || target.PayloadVersion < 1
            || target.ObservedAtUtc == default
            || !StringComparer.Ordinal.Equals(
                target.PayloadSha256,
                intent.Payload.PayloadSha256)
            || target.ExpectedPayloadIdentity
                != new RootIdentity(
                    ParseVolumeSerial(
                        row.StagePayloadVolumeSerialNumber),
                    row.StagePayloadFileId))
        {
            throw Invalid(
                SoftwareImportPhase.BindPublicationTarget);
        }
        string container = ValidateRelativePath(
            target.ContainerRelativePath);
        string payload = ValidateRelativePath(
            target.PlannedPayloadRelativePath);
        string expectedContainer =
            ".tracefold-software-publication-"
            + target.PublicationId.ToString("N");
        if (!StringComparer.Ordinal.Equals(
                container,
                expectedContainer)
            || !StringComparer.Ordinal.Equals(
                payload,
                expectedContainer + "/payload"))
        {
            throw Invalid(
                SoftwareImportPhase.BindPublicationTarget);
        }
    }

    private static void ValidatePublished(
        SoftwareImportOperationRow row,
        SoftwareImportIntent intent,
        SoftwarePublishedBinding published)
    {
        if (row.State is not (
                SoftwareImportState.PublicationTargetBound
                or SoftwareImportState.Committed)
            || row.PublicationId is null
            || row.ExpectedPayloadVolumeSerialNumber is null
            || row.ExpectedPayloadFileId is null
            || row.PlannedPayloadRelativePath is null
            || row.TargetObservedAtUtc is null
            || row.PayloadSha256 is null)
        {
            throw Invalid(SoftwareImportPhase.Commit);
        }
        SoftwarePublicationTargetBinding expectedTarget =
            BuildTarget(row)
            ?? throw Corrupt(SoftwareImportPhase.Commit);
        if (published.Target != expectedTarget
            || published.ObservedTargetPayloadIdentity
                != expectedTarget.ExpectedPayloadIdentity
            || !StringComparer.Ordinal.Equals(
                published.ObservedPayloadRelativePath,
                expectedTarget.PlannedPayloadRelativePath)
            || published.VerifiedAtUtc < expectedTarget.ObservedAtUtc
            || !StringComparer.Ordinal.Equals(
                expectedTarget.PayloadSha256,
                intent.Payload.PayloadSha256))
        {
            throw Invalid(SoftwareImportPhase.Commit);
        }
    }

    private static bool MatchesStage(
        SoftwareImportOperationRow row,
        SoftwareStagingAssociation association) =>
        row.StageOperationId == association.OperationId
        && StringComparer.Ordinal.Equals(
            row.StagePayloadFileId,
            association.PayloadIdentity.FileId)
        && StringComparer.Ordinal.Equals(
            row.StagePayloadVolumeSerialNumber,
            VolumeSerial(association.PayloadIdentity))
        && StringComparer.Ordinal.Equals(
            row.StagePayloadPath,
            association.PayloadPath)
        && row.StageOperationRootJson is not null
        && SameSnapshot(
            ReadRootSnapshot(row.StageOperationRootJson),
            association.OperationRoot);

    private static bool MatchesTarget(
        SoftwareImportOperationRow row,
        SoftwarePublicationTargetBinding target) =>
        row.PublicationId == target.PublicationId
        && row.StageOperationId == target.StageOperationId
        && StringComparer.Ordinal.Equals(
            row.ObservedContainerVolumeSerialNumber,
            VolumeSerial(target.ObservedContainerIdentity))
        && StringComparer.Ordinal.Equals(
            row.ObservedContainerFileId,
            target.ObservedContainerIdentity.FileId)
        && StringComparer.Ordinal.Equals(
            row.ExpectedPayloadVolumeSerialNumber,
            VolumeSerial(target.ExpectedPayloadIdentity))
        && StringComparer.Ordinal.Equals(
            row.ExpectedPayloadFileId,
            target.ExpectedPayloadIdentity.FileId)
        && StringComparer.Ordinal.Equals(
            row.ContainerRelativePath,
            target.ContainerRelativePath)
        && StringComparer.Ordinal.Equals(
            row.PlannedPayloadRelativePath,
            target.PlannedPayloadRelativePath)
        && StringComparer.Ordinal.Equals(
            row.PayloadSha256,
            target.PayloadSha256)
        && row.TargetObservedAtUtc == target.ObservedAtUtc
        && row.PayloadVersion == target.PayloadVersion;

    private static bool MatchesPublished(
        SoftwareImportOperationRow row,
        SoftwarePublishedBinding published) =>
        BuildTarget(row) is { } target
        && published.Target == target
        && StringComparer.Ordinal.Equals(
            row.ObservedTargetPayloadVolumeSerialNumber,
            VolumeSerial(
                published.ObservedTargetPayloadIdentity))
        && StringComparer.Ordinal.Equals(
            row.ObservedTargetPayloadFileId,
            published.ObservedTargetPayloadIdentity.FileId)
        && StringComparer.Ordinal.Equals(
            row.ObservedPayloadRelativePath,
            published.ObservedPayloadRelativePath)
        && row.PublishedVerifiedAtUtc
            == published.VerifiedAtUtc;

    private static bool MatchesPublished(
        SoftwarePublishedBinding stored,
        SoftwarePublishedBinding supplied) =>
        stored == supplied;

    private static bool SameSource(
        SoftwareSourceIdentity first,
        SoftwareSourceIdentity second) =>
        first.SourceKind == second.SourceKind
        && StringComparer.Ordinal.Equals(
            first.SourceFullPath,
            second.SourceFullPath)
        && first.SourceLength == second.SourceLength
        && StringComparer.OrdinalIgnoreCase.Equals(
            first.SourceSha256,
            second.SourceSha256)
        && StringComparer.OrdinalIgnoreCase.Equals(
            first.InventorySha256,
            second.InventorySha256);

    private static bool SamePayload(
        SoftwareTargetPayload first,
        SoftwareTargetPayload second) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            first.PayloadSha256,
            second.PayloadSha256)
        && first.TotalFileBytes == second.TotalFileBytes
        && first.FileCount == second.FileCount
        && first.DirectoryCount == second.DirectoryCount;

    private static SoftwareImportIntent ReadIntent(
        SoftwareImportOperationRow row)
    {
        try
        {
            StoredIntent? stored =
                JsonSerializer.Deserialize<StoredIntent>(
                    row.IntentJson,
                    JsonOptions)
                ?? throw new JsonException();
            StoredSource source = stored.Source
                ?? throw new JsonException();
            StoredLimits limits = stored.Limits
                ?? throw new JsonException();
            SoftwarePackageEntry[] entries = source.Entries
                .Select(item => new SoftwarePackageEntry(
                    item.RelativePath,
                    item.Kind,
                    item.Length,
                    item.Sha256,
                    item.CompressedLength,
                    item.Crc32,
                    item.ZipDosLastWrite,
                    item.LastWriteTimeUtc))
                .ToArray();
            var preview = new SoftwarePackagePreview(
                source.SourceKind,
                source.SourceFullPath,
                source.SourceLength,
                source.SourceSha256,
                entries,
                source.TotalFileBytes,
                source.TotalCompressedBytes,
                source.InventorySha256);
            SoftwareLaunchEntry[] launches =
                stored.LaunchEntries.Select(item =>
                    new SoftwareLaunchEntry(
                        item.RelativeFile,
                        Array.AsReadOnly(
                            item.Arguments.ToArray()),
                        item.RelativeWorkingDirectory))
                .ToArray();
            var request = new SoftwarePackageImportRequest(
                row.ImportOperationId,
                preview,
                stored.DisplayName,
                launches);
            SoftwareImportIntent intent =
                SoftwareImportIntent.Create(
                    request,
                    row.PackageId,
                    limits.ToLimits());
            if (!StringComparer.Ordinal.Equals(
                    intent.Fingerprint,
                    row.IntentFingerprint))
            {
                throw new JsonException();
            }
            return intent;
        }
        catch (Exception error) when (error is not
            OperationCanceledException)
        {
            throw Corrupt(
                SoftwareImportPhase.ReadOperation,
                error);
        }
    }

    private static string SerializeIntent(
        SoftwareImportIntent intent) =>
        JsonSerializer.Serialize(
            StoredIntent.From(intent),
            JsonOptions);

    private static string SerializeRootSnapshot(
        RootIdentitySnapshot snapshot) =>
        JsonSerializer.Serialize(
            StoredRootSnapshot.From(snapshot),
            JsonOptions);

    private static RootIdentitySnapshot ReadRootSnapshot(
        string json)
    {
        try
        {
            StoredRootSnapshot stored =
                JsonSerializer.Deserialize<StoredRootSnapshot>(
                    json,
                    JsonOptions)
                ?? throw new JsonException();
            return stored.ToSnapshot();
        }
        catch (Exception error) when (error is not
            OperationCanceledException)
        {
            throw Corrupt(
                SoftwareImportPhase.ReadOperation,
                error);
        }
    }

    private static bool SameSnapshot(
        RootIdentitySnapshot first,
        RootIdentitySnapshot second) =>
        first.Identity == second.Identity
        && StringComparer.OrdinalIgnoreCase.Equals(
            first.CanonicalPath,
            second.CanonicalPath)
        && first.AncestryVerified == second.AncestryVerified
        && first.AncestorIdentities.SequenceEqual(
            second.AncestorIdentities);

    private static string PackageFilename(
        SoftwareImportIntent intent)
    {
        string value = Path.GetFileName(
            Path.TrimEndingDirectorySeparator(
                intent.Source.SourceFullPath));
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 1024)
        {
            value = intent.DisplayName;
        }
        return value;
    }

    private static string ValidateRelativePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || Path.IsPathRooted(value)
            || value.Contains('\\')
            || value.StartsWith('/')
            || value.EndsWith('/')
            || value.Split('/').Any(part =>
                part.Length == 0
                || part is "." or ".."
                || part.Any(char.IsControl)))
        {
            throw Invalid(
                SoftwareImportPhase.BindPublicationTarget);
        }
        return value.Normalize(NormalizationForm.FormC);
    }

    private static string NormalizeStoredPath(string value) =>
        ValidateRelativePath(value).ToUpperInvariant();

    private static string CollisionKey(string relativePath) =>
        relativePath.Normalize(NormalizationForm.FormC)
            .ToUpperInvariant();

    private static bool IsWithin(string root, string candidate)
    {
        try
        {
            string normalizedRoot =
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(root))
                + Path.DirectorySeparatorChar;
            string normalizedCandidate =
                Path.GetFullPath(candidate);
            return normalizedCandidate.StartsWith(
                normalizedRoot,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is
            ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    private static string VolumeSerial(RootIdentity identity) =>
        identity.VolumeSerialNumber.ToString(
            "X16",
            CultureInfo.InvariantCulture);

    private static ulong ParseVolumeSerial(string value) =>
        ulong.TryParse(
            value,
            NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture,
            out ulong parsed)
            ? parsed
            : throw new FormatException(
                "software.import.volume_serial_invalid");

    private static bool IsSha256(string value) =>
        value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

    private static bool IsStoreFailure(Exception error) =>
        error is DbUpdateException
        or SqliteException
        or FormatException
        or JsonException
        or InvalidOperationException;

    private static SoftwareImportException Invalid(
        SoftwareImportPhase phase) =>
        new(
            SoftwareImportCode.InvalidRequest,
            phase,
            SoftwareImportCommitKnowledge.NotAttempted);

    private static SoftwareImportException Conflict(
        SoftwareImportPhase phase,
        SoftwareImportReceipt? operation = null) =>
        new(
            SoftwareImportCode.OperationConflict,
            phase,
            SoftwareImportCommitKnowledge.NotAttempted,
            operation: operation);

    private static SoftwareImportException CleanupConflict(
        SoftwareImportReceipt operation) =>
        new(
            SoftwareImportCode.OperationConflict,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Confirmed,
            operation: operation);

    private static SoftwareImportException CleanupUnsupported(
        SoftwareImportReceipt operation,
        string? code) =>
        new(
            code ?? SoftwareImportCode.Unsupported,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Confirmed,
            operation: operation);

    private static SoftwareImportException Corrupt(
        SoftwareImportPhase phase,
        Exception? error = null) =>
        new(
            SoftwareImportCode.StoreContract,
            phase,
            SoftwareImportCommitKnowledge.Unknown,
            error);

    private static SoftwareImportException Failure(
        string code,
        SoftwareImportPhase phase,
        SoftwareImportCommitKnowledge knowledge,
        Exception error) =>
        new(code, phase, knowledge, error);

    private async Task<T> ExecuteAsync<T>(
        SoftwareImportPhase phase,
        bool transactional,
        Func<
            MediaDesktopDbContext,
            SoftwareImportStoreResources,
            Task<(T Result, SoftwareImportReceipt? Operation)>> body,
        Func<Exception, Task<(bool Found, T Result)>>? recover,
        Func<Exception, SoftwareImportException> failure,
        bool recoverCancellation,
        CancellationToken cancellationToken)
    {
        SoftwareImportStoreResources? resources = null;
        T result = default!;
        SoftwareImportReceipt? operation = null;
        Exception? primary = null;
        try
        {
            MediaDesktopDbContext context =
                await _contexts.CreateDbContextAsync(cancellationToken);
            resources = new(context);
            if (transactional)
            {
                await resources.BeginTransactionAsync(
                    context,
                    cancellationToken);
            }
            (result, operation) =
                await body(context, resources);
        }
        catch (Exception error)
        {
            primary = error;
        }

        Exception? closeFailure = null;
        if (resources is not null)
        {
            try
            {
                await resources.DisposeAsync();
            }
            catch (Exception error)
            {
                closeFailure = error;
            }
        }
        if (closeFailure is not null)
        {
            ThrowCloseUnknown(
                phase,
                resources!,
                primary,
                operation,
                closeFailure);
        }
        if (primary is null) return result;
        if (primary is OperationCanceledException)
        {
            if (recoverCancellation
                && recover is not null
                && resources?.TransactionCommitAttempted == true)
            {
                (bool found, T recovered) =
                    await recover(primary);
                if (found) return recovered;
                throw Failure(
                    SoftwareImportCode.Cancelled,
                    phase,
                    SoftwareImportCommitKnowledge.Unknown,
                    primary);
            }
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (primary is SoftwareImportException typed)
        {
            ExceptionDispatchInfo.Capture(typed).Throw();
        }
        if (!IsStoreFailure(primary))
        {
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (recover is not null)
        {
            (bool found, T recovered) =
                await recover(primary);
            if (found) return recovered;
        }
        throw failure(primary);
    }

    internal static void ThrowCloseUnknown(
        SoftwareImportPhase phase,
        SoftwareImportStoreResources resources,
        Exception? primary,
        SoftwareImportReceipt? operation,
        Exception closeFailure)
    {
        var cleanup = new List<Exception> { closeFailure };
        SoftwareImportCommitKnowledge knowledge =
            resources.KnownCommitConfirmed
                ? SoftwareImportCommitKnowledge.Confirmed
                : phase == SoftwareImportPhase.ReadOperation
                    ? SoftwareImportCommitKnowledge.NotAttempted
                    : SoftwareImportCommitKnowledge.Unknown;
        if (primary is SoftwareImportException typed)
        {
            cleanup.InsertRange(0, typed.CleanupFailures);
            operation ??= typed.Operation;
            if (!resources.KnownCommitConfirmed)
                knowledge = typed.CommitKnowledge;
        }
        throw new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            phase,
            knowledge,
            primary ?? closeFailure,
            operation,
            cleanup,
            resources);
    }

    private async Task<T?> TryReadAsync<T>(
        SoftwareImportPhase phase,
        Func<MediaDesktopDbContext, Task<T?>> body,
        Func<T, SoftwareImportReceipt?> operation,
        CancellationToken cancellationToken)
        where T : class
    {
        SoftwareImportStoreResources? resources = null;
        T? result = null;
        Exception? primary = null;
        try
        {
            MediaDesktopDbContext context =
                await _contexts.CreateDbContextAsync(
                    cancellationToken);
            resources = new(context);
            result = await body(context);
            if (result is not null)
                resources.MarkKnownCommitConfirmed();
        }
        catch (Exception error)
        {
            primary = error;
        }

        Exception? closeFailure = null;
        if (resources is not null)
        {
            try
            {
                await resources.DisposeAsync();
            }
            catch (Exception error)
            {
                closeFailure = error;
            }
        }
        if (closeFailure is not null)
        {
            ThrowCloseUnknown(
                phase,
                resources!,
                primary,
                result is null ? null : operation(result),
                closeFailure);
        }
        if (primary is SoftwareImportException typed
            && typed.RetainedResource is not null)
        {
            ExceptionDispatchInfo.Capture(typed).Throw();
        }
        return primary is null ? result : null;
    }

    private sealed class StoredIntent
    {
        public string DisplayName { get; set; } = string.Empty;
        public StoredSource? Source { get; set; }
        public List<StoredLaunchEntry> LaunchEntries { get; set; } = [];
        public StoredLimits? Limits { get; set; }

        public static StoredIntent From(
            SoftwareImportIntent intent) => new()
        {
            DisplayName = intent.DisplayName,
            Source = StoredSource.From(intent.Source),
            LaunchEntries = intent.LaunchEntries
                .Select(StoredLaunchEntry.From)
                .ToList(),
            Limits = StoredLimits.From(intent.Limits),
        };
    }

    private sealed class StoredSource
    {
        public SoftwarePackageSourceKind SourceKind { get; set; }
        public string SourceFullPath { get; set; } = string.Empty;
        public long? SourceLength { get; set; }
        public string? SourceSha256 { get; set; }
        public List<StoredEntry> Entries { get; set; } = [];
        public long TotalFileBytes { get; set; }
        public long TotalCompressedBytes { get; set; }
        public string InventorySha256 { get; set; } = string.Empty;

        public static StoredSource From(
            SoftwarePackagePreview source) => new()
        {
            SourceKind = source.SourceKind,
            SourceFullPath = source.SourceFullPath,
            SourceLength = source.SourceLength,
            SourceSha256 = source.SourceSha256,
            Entries = source.Entries
                .Select(StoredEntry.From)
                .ToList(),
            TotalFileBytes = source.TotalFileBytes,
            TotalCompressedBytes =
                source.TotalCompressedBytes,
            InventorySha256 = source.InventorySha256,
        };
    }

    private sealed class StoredEntry
    {
        public string RelativePath { get; set; } = string.Empty;
        public SoftwareEntryKind Kind { get; set; }
        public long Length { get; set; }
        public string? Sha256 { get; set; }
        public long? CompressedLength { get; set; }
        public uint? Crc32 { get; set; }
        public uint? ZipDosLastWrite { get; set; }
        public DateTimeOffset? LastWriteTimeUtc { get; set; }

        public static StoredEntry From(
            SoftwarePackageEntry entry) => new()
        {
            RelativePath = entry.RelativePath,
            Kind = entry.Kind,
            Length = entry.Length,
            Sha256 = entry.Sha256,
            CompressedLength = entry.CompressedLength,
            Crc32 = entry.Crc32,
            ZipDosLastWrite = entry.ZipDosLastWrite,
            LastWriteTimeUtc = entry.LastWriteTimeUtc,
        };
    }

    private sealed class StoredLaunchEntry
    {
        public string RelativeFile { get; set; } = string.Empty;
        public List<string> Arguments { get; set; } = [];
        public string RelativeWorkingDirectory { get; set; } =
            string.Empty;

        public static StoredLaunchEntry From(
            SoftwareLaunchEntry entry) => new()
        {
            RelativeFile = entry.RelativeFile,
            Arguments = entry.Arguments.ToList(),
            RelativeWorkingDirectory =
                entry.RelativeWorkingDirectory,
        };
    }

    private sealed class StoredLimits
    {
        public int MaximumEntries { get; set; }
        public int MaximumDirectories { get; set; }
        public long MaximumArchiveBytes { get; set; }
        public int MaximumCentralDirectoryBytes { get; set; }
        public int MaximumMemberNameBytes { get; set; }
        public int MaximumRelativePathBytes { get; set; }
        public int MaximumDepth { get; set; }
        public long MaximumSingleFileBytes { get; set; }
        public long MaximumTotalFileBytes { get; set; }
        public int MaximumCompressionRatio { get; set; }

        public static StoredLimits From(
            SoftwarePreviewLimits limits) => new()
        {
            MaximumEntries = limits.MaximumEntries,
            MaximumDirectories = limits.MaximumDirectories,
            MaximumArchiveBytes = limits.MaximumArchiveBytes,
            MaximumCentralDirectoryBytes =
                limits.MaximumCentralDirectoryBytes,
            MaximumMemberNameBytes =
                limits.MaximumMemberNameBytes,
            MaximumRelativePathBytes =
                limits.MaximumRelativePathBytes,
            MaximumDepth = limits.MaximumDepth,
            MaximumSingleFileBytes =
                limits.MaximumSingleFileBytes,
            MaximumTotalFileBytes =
                limits.MaximumTotalFileBytes,
            MaximumCompressionRatio =
                limits.MaximumCompressionRatio,
        };

        public SoftwarePreviewLimits ToLimits() => new()
        {
            MaximumEntries = MaximumEntries,
            MaximumDirectories = MaximumDirectories,
            MaximumArchiveBytes = MaximumArchiveBytes,
            MaximumCentralDirectoryBytes =
                MaximumCentralDirectoryBytes,
            MaximumMemberNameBytes =
                MaximumMemberNameBytes,
            MaximumRelativePathBytes =
                MaximumRelativePathBytes,
            MaximumDepth = MaximumDepth,
            MaximumSingleFileBytes =
                MaximumSingleFileBytes,
            MaximumTotalFileBytes =
                MaximumTotalFileBytes,
            MaximumCompressionRatio =
                MaximumCompressionRatio,
        };
    }

    private sealed class StoredRootSnapshot
    {
        public StoredRootIdentity? Root { get; set; }
        public string CanonicalPath { get; set; } = string.Empty;
        public List<StoredRootIdentity> Ancestors { get; set; } = [];
        public bool AncestryVerified { get; set; }

        public static StoredRootSnapshot From(
            RootIdentitySnapshot snapshot) => new()
        {
            Root = StoredRootIdentity.From(snapshot.Identity),
            CanonicalPath = snapshot.CanonicalPath,
            Ancestors = snapshot.AncestorIdentities
                .Select(StoredRootIdentity.From)
                .ToList(),
            AncestryVerified = snapshot.AncestryVerified,
        };

        public RootIdentitySnapshot ToSnapshot() => new(
            Root?.ToIdentity()
                ?? throw new JsonException(),
            CanonicalPath,
            Ancestors.Select(item => item.ToIdentity()),
            AncestryVerified);
    }

    private sealed class StoredRootIdentity
    {
        public ulong VolumeSerialNumber { get; set; }
        public string FileId { get; set; } = string.Empty;

        public static StoredRootIdentity From(
            RootIdentity identity) => new()
        {
            VolumeSerialNumber = identity.VolumeSerialNumber,
            FileId = identity.FileId,
        };

        public RootIdentity ToIdentity() =>
            new(VolumeSerialNumber, FileId);
    }
}
