using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed partial class EfLibraryMissingRecordStore
{
    public async Task<LibraryMissingReassociationResult> ReassociateAsync(
        LibraryMissingRecordReassociationRequest request,
        CancellationToken cancellationToken)
    {
        string? validationError = ValidateReassociationRequest(request);
        if (validationError is not null)
        {
            return ReassociationRejected(
                request,
                validationError);
        }

        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            lock (_closeSync)
            {
                if (_closing || _closeFailures.Count != 0)
                {
                    return ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .PersistenceFailed);
                }
            }

            return await ReassociateCoreAsync(
                request,
                cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<LibraryMissingReassociationResult>
        ReassociateCoreAsync(
            LibraryMissingRecordReassociationRequest request,
            CancellationToken cancellationToken)
    {
        if (_reassociationGrants is null)
        {
            return ReassociationRejected(
                request,
                LibraryMissingReassociationErrorCodes.AccessUnavailable);
        }

        ILibraryLifecycleHostGrant? grant = null;
        ILibraryLifecycleReassociationMutationUse? use = null;
        IRootIdentityHandle? rootGuard = null;
        IRootIdentityHandle? candidateParentGuard = null;
        IRootIdentityHandle? settingsRootGuard = null;
        FileStream? source = null;
        MediaDesktopDbContext? context = null;
        IDbContextTransaction? transaction = null;
        LibraryMissingReassociationResult? result = null;
        Exception? primary = null;
        bool commitAttempted = false;
        bool commitReturned = false;

        try
        {
            grant = await _reassociationGrants.AcquireAsync(
                cancellationToken);
            grant.EnsureActive();
            if (grant.Scope.IdentityState
                != SpaceIdentityState.Assigned)
            {
                result = ReassociationRejected(
                    request,
                    LibraryMissingReassociationErrorCodes
                        .AccessUnavailable);
            }
            string root = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(request.ExpectedLibraryDirectory));
            if (result is null)
            {
                RootIdentitySnapshot lifecycleLibraryRoot =
                    grant.LibraryRoot
                    ?? throw new LibraryLifecycleServiceException(
                        LibraryLifecycleCode.AccessDenied,
                        LibraryLifecyclePhase.Scope,
                        Guid.Empty,
                        LibraryLifecycleCommitKnowledge.NotAttempted,
                        new InvalidOperationException(
                            "library.missing.reassociation.library_root"));
                rootGuard = new Win32RootIdentityResolver()
                    .Resolve(root);
                if (rootGuard.Snapshot.Identity
                        != lifecycleLibraryRoot.Identity
                    || rootGuard.Snapshot.AncestryVerified
                        != lifecycleLibraryRoot.AncestryVerified)
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes.RootChanged);
                }
            }

            string targetRelativePath = request.TargetRelativePath;
            string targetNormalizedPath =
                targetRelativePath.ToUpperInvariant();
            string candidatePath = Path.GetFullPath(
                request.CandidatePath);
            string candidateFilename =
                Path.GetFileName(candidatePath);
            string? candidateParent =
                Path.GetDirectoryName(candidatePath);
            string canonicalCandidatePath = candidatePath;
            if (result is null
                && (candidateParent is null
                    || !StringComparer.Ordinal.Equals(
                        candidateFilename,
                        targetRelativePath)))
            {
                result = ReassociationRejected(
                    request,
                    LibraryMissingReassociationErrorCodes
                        .TargetNotDirectChild);
            }

            if (result is null)
            {
                candidateParentGuard =
                    new Win32RootIdentityResolver().Resolve(
                        candidateParent!);
                if (candidateParentGuard.Snapshot.Identity
                    != rootGuard!.Snapshot.Identity)
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .TargetOutsideRoot);
                }
            }
            if (candidateParentGuard is not null)
            {
                canonicalCandidatePath = Path.Combine(
                    candidateParentGuard.Snapshot.CanonicalPath,
                    candidateFilename);
            }

            if (result is null)
            {
                LibraryLifecycleReassociationMutationUseResult
                    acquired = await grant
                        .TryAcquireReassociationMutationAsync(
                            request.AssetId,
                            request.ExpectedRelativePath,
                            targetRelativePath,
                            cancellationToken);
                use = acquired.Use;
                if (acquired.Status != LibraryLifecycleStatus.Ready
                    || use is null)
                {
                    result = ReassociationRejected(
                        request,
                        acquired.Status switch
                        {
                            LibraryLifecycleStatus.Blocked =>
                                LibraryMissingReassociationErrorCodes
                                    .ActiveOperation,
                            LibraryLifecycleStatus.Pending =>
                                LibraryMissingReassociationErrorCodes
                                    .AccessUnavailable,
                            _ =>
                                LibraryMissingReassociationErrorCodes
                                    .AccessUnavailable
                        });
                }
            }

            string scopeFingerprint = ScopeFingerprint(grant);
            string intentFingerprint = string.Empty;
            if (result is null)
            {
                intentFingerprint = IntentFingerprint(
                    request,
                    scopeFingerprint,
                    rootGuard!.Snapshot.Identity,
                    targetRelativePath);
                await using MediaDesktopDbContext replayContext =
                    await _contextFactory.CreateDbContextAsync(
                        cancellationToken);
                VerifyDatabasePath(
                    replayContext,
                    grant.DatabasePath);
                LibraryMissingReassociationOperationRow? replay =
                    await replayContext
                        .LibraryMissingReassociationOperations
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            row => row.OperationId
                                == request.OperationId,
                            cancellationToken);
                if (replay is not null)
                {
                    result = ReceiptMatches(
                        replay,
                        request,
                        scopeFingerprint,
                        rootGuard.Snapshot.Identity,
                        intentFingerprint,
                        targetRelativePath)
                        ? ReassociationSucceeded(
                            request,
                            targetRelativePath,
                            replay.NewMetadataVersion,
                            cleanupComplete: true)
                        : ReassociationRejected(
                            request,
                            LibraryMissingReassociationErrorCodes
                                .OperationConflict);
                }
            }

            RootIdentity fileIdentity = default!;
            long candidateSize = 0;
            string candidateSha256 = string.Empty;
            if (result is null)
            {
                use!.EnsureActive();
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(candidatePath);
                }
                catch (Exception error) when (error is
                    IOException
                    or UnauthorizedAccessException
                    or NotSupportedException
                    or ArgumentException)
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .CandidateUnavailable);
                    attributes = default;
                }

                if (result is null
                    && ((attributes & FileAttributes.Directory) != 0
                        || (attributes & FileAttributes.ReparsePoint) != 0))
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .CandidateUnavailable);
                }

                if (result is null)
                {
                    try
                    {
                        source = new FileStream(
                            candidatePath,
                            new FileStreamOptions
                            {
                                Mode = FileMode.Open,
                                Access = FileAccess.Read,
                                Share = FileShare.Read,
                                Options =
                                    FileOptions.Asynchronous
                                    | FileOptions.SequentialScan
                            });
                        fileIdentity =
                            Win32RootIdentityResolver
                                .ReadExactRegularFileIdentity(
                                    source,
                                    canonicalCandidatePath);
                        candidateSize = source.Length;
                        byte[] hash = await SHA256.HashDataAsync(
                            source,
                            cancellationToken);
                        candidateSha256 =
                            Convert.ToHexString(hash);
                        RootIdentity afterIdentity =
                            Win32RootIdentityResolver
                                .ReadExactRegularFileIdentity(
                                    source,
                                    canonicalCandidatePath);
                        if (fileIdentity != afterIdentity
                            || source.Length != candidateSize)
                        {
                            result = ReassociationRejected(
                                request,
                                LibraryMissingReassociationErrorCodes
                                    .CandidateChanged);
                        }
                    }
                    catch (Exception error) when (error is
                        IOException
                        or UnauthorizedAccessException
                        or NotSupportedException
                        or ArgumentException
                        or SpaceClaimException)
                    {
                        result = ReassociationRejected(
                            request,
                            LibraryMissingReassociationErrorCodes
                                .CandidateUnavailable);
                    }
                }
            }

            if (result is null
                && (candidateSize != request.ExpectedSize
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        candidateSha256,
                        request.ExpectedSha256)))
            {
                result = ReassociationRejected(
                    request,
                    LibraryMissingReassociationErrorCodes
                        .ContentMismatch);
            }

            if (result is null)
            {
                context = await _contextFactory.CreateDbContextAsync(
                    cancellationToken);
                VerifyDatabasePath(context, grant.DatabasePath);
                transaction = await context.Database
                    .BeginTransactionAsync(cancellationToken);

                LibraryMissingReassociationOperationRow? replay =
                    await context.LibraryMissingReassociationOperations
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            row => row.OperationId
                                == request.OperationId,
                            cancellationToken);
                if (replay is not null)
                {
                    result = ReceiptMatches(
                        replay,
                        request,
                        scopeFingerprint,
                        rootGuard!.Snapshot.Identity,
                        intentFingerprint,
                        targetRelativePath)
                        ? ReassociationSucceeded(
                            request,
                            targetRelativePath,
                            replay.NewMetadataVersion,
                            cleanupComplete: true)
                        : ReassociationRejected(
                            request,
                            LibraryMissingReassociationErrorCodes
                                .OperationConflict);
                }
            }

            bool shouldCommit = false;
            if (result is null)
            {
                AppSettingsRow? settings = await context!.AppSettings
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        row => row.Id == 1,
                        cancellationToken);
                MediaAssetRow? asset = await context.MediaAssets
                    .SingleOrDefaultAsync(
                        row => row.Id == request.AssetId,
                        cancellationToken);

                if (settings is null)
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .SettingsMissing);
                }
                else if (!TryResolveSamePhysicalRoot(
                    settings.LibraryDirectory,
                    rootGuard!.Snapshot.Identity,
                    out settingsRootGuard))
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes.RootChanged);
                }
                else if (asset is null)
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .RecordMissing);
                }
                else if (!AssetIdentityMatches(asset, request))
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .VersionConflict);
                }
                else if (!LibraryMissingRecordReassociationPolicy.SupportsRecord(
                        asset.MediaKind,
                        asset.ActualFilename)
                    || !IsDirectChildPath(request.ExpectedRelativePath)
                    || !IsDirectChildPath(targetRelativePath)
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        Path.GetExtension(asset.ActualFilename),
                        Path.GetExtension(targetRelativePath)))
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .UnsupportedRecord);
                }
                else if ((asset.MediaKind != MediaKind.Comic
                        && await context.ComicVolumes
                            .AsNoTracking()
                            .AnyAsync(
                                volume => volume.AssetId
                                    == request.AssetId,
                                cancellationToken))
                    || (asset.MediaKind == MediaKind.Comic
                        && !await EfLibraryMissingRecordComicVolumeProbe
                            .IsEligibleAsync(
                                context,
                                asset,
                                asset.MediaKind,
                                asset.ActualFilename,
                                request.ExpectedSize,
                                request.ExpectedSha256,
                                cancellationToken)))
                {
                    result = ReassociationRejected(
                        request,
                        LibraryMissingReassociationErrorCodes
                            .UnsupportedRecord);
                }
                else
                {
                    bool targetOccupied = await context.MediaAssets
                        .AsNoTracking()
                        .AnyAsync(
                            row => row.StorageRoot
                                    == LibraryStorageRoot.Library
                                && row.NormalizedRelativePath
                                    == targetNormalizedPath,
                            cancellationToken);
                    if (targetOccupied)
                    {
                        result = ReassociationRejected(
                            request,
                            LibraryMissingReassociationErrorCodes
                                .TargetOccupied);
                    }
                    else if (await HasActiveWorkspaceReferenceAsync(
                        context,
                        request.AssetId,
                        targetRelativePath,
                        cancellationToken))
                    {
                        result = ReassociationRejected(
                            request,
                            LibraryMissingReassociationErrorCodes
                                .ActiveOperation);
                    }
                    else
                    {
                        IReadOnlyList<LibraryAssetAvailability>
                            sourceStates =
                                await _availabilityProbe.ProbeAsync(
                                    settings!.LibraryDirectory,
                                    [request.ExpectedRelativePath],
                                    cancellationToken);
                        if (sourceStates.Count != 1
                            || sourceStates[0]
                                != LibraryAssetAvailability
                                    .ConfirmedMissing)
                        {
                            result = ReassociationRejected(
                                request,
                                sourceStates.Count == 1
                                    && sourceStates[0]
                                        == LibraryAssetAvailability
                                            .Available
                                    ? LibraryMissingReassociationErrorCodes
                                        .Reappeared
                                    : LibraryMissingReassociationErrorCodes
                                        .NotConfirmedMissing);
                        }
                    }
                }

                if (result is null)
                {
                    use!.EnsureActive();
                    grant.EnsureActive();
                    RootIdentity finalFileIdentity =
                        Win32RootIdentityResolver
                            .ReadExactRegularFileIdentity(
                                source!,
                                canonicalCandidatePath);
                    if (fileIdentity != finalFileIdentity
                        || source!.Length != candidateSize)
                    {
                        result = ReassociationRejected(
                            request,
                            LibraryMissingReassociationErrorCodes
                                .CandidateChanged);
                    }
                    else
                    {
                        DateTimeOffset now =
                            DateTimeOffset.UtcNow;
                        asset!.ActualFilename = targetRelativePath;
                        asset.RelativePath = targetRelativePath;
                        asset.NormalizedRelativePath =
                            targetNormalizedPath;
                        asset.MetadataVersion =
                            checked(asset.MetadataVersion + 1);
                        asset.UpdatedAtUtc = now;
                        context.LibraryMissingReassociationOperations
                            .Add(
                                new LibraryMissingReassociationOperationRow
                                {
                                    OperationId =
                                        request.OperationId,
                                    AssetId = request.AssetId,
                                    PersistentSpaceId =
                                        grant.Scope.IdentityState
                                            == SpaceIdentityState.Assigned
                                            ? grant.Scope.SpaceId.Value
                                            : null,
                                    LibraryRootVolumeSerialNumber =
                                        (long)rootGuard!.Snapshot.Identity
                                            .VolumeSerialNumber,
                                    LibraryRootFileId =
                                        rootGuard.Snapshot.Identity
                                            .FileId,
                                    IntentSha256 =
                                        intentFingerprint,
                                    OldActualFilename =
                                        request.ExpectedActualFilename,
                                    OldRelativePath =
                                        request.ExpectedRelativePath,
                                    NewActualFilename =
                                        targetRelativePath,
                                    NewRelativePath =
                                        targetRelativePath,
                                    NewNormalizedRelativePath =
                                        targetNormalizedPath,
                                    PreviousMetadataVersion =
                                        request.ExpectedMetadataVersion,
                                    NewMetadataVersion =
                                        asset.MetadataVersion,
                                    Size = candidateSize,
                                    Sha256 =
                                        request.ExpectedSha256
                                            .ToUpperInvariant(),
                                    RecordedAtUtc = now
                                });
                        await context.SaveChangesAsync(
                            cancellationToken);
                        if (!await EfLibraryMissingRecordComicVolumeProbe
                                .IsEligibleAsync(
                                    context,
                                    asset,
                                    asset.MediaKind,
                                    asset.ActualFilename,
                                    request.ExpectedSize,
                                    request.ExpectedSha256,
                                    cancellationToken))
                        {
                            result = ReassociationRejected(
                                request,
                                LibraryMissingReassociationErrorCodes
                                    .UnsupportedRecord);
                        }
                        else
                        {
                            IReadOnlyList<LibraryAssetAvailability>
                                finalSourceStates =
                                    await _availabilityProbe.ProbeAsync(
                                        settings!.LibraryDirectory,
                                        [request.ExpectedRelativePath],
                                        cancellationToken);
                            if (finalSourceStates.Count == 1
                                && finalSourceStates[0]
                                    == LibraryAssetAvailability
                                        .ConfirmedMissing)
                            {
                                shouldCommit = true;
                            }
                            else
                            {
                                result = ReassociationRejected(
                                    request,
                                    finalSourceStates.Count == 1
                                        && finalSourceStates[0]
                                            == LibraryAssetAvailability
                                                .Available
                                        ? LibraryMissingReassociationErrorCodes
                                            .Reappeared
                                        : LibraryMissingReassociationErrorCodes
                                            .NotConfirmedMissing);
                            }
                        }
                    }
                }
            }

            if (shouldCommit)
            {
                cancellationToken.ThrowIfCancellationRequested();
                use!.EnsureActive();
                grant.EnsureActive();
                commitAttempted = true;
                await transaction!.CommitAsync(
                    cancellationToken);
                commitReturned = true;
                result = ReassociationSucceeded(
                    request,
                    targetRelativePath,
                    checked(request.ExpectedMetadataVersion + 1),
                    cleanupComplete: true);
            }
        }
        catch (OperationCanceledException error)
            when (!commitAttempted)
        {
            primary = error;
        }
        catch (Exception error)
            when (commitAttempted && !commitReturned)
        {
            primary = error;
            result = new LibraryMissingReassociationResult(
                LibraryMissingReassociationStatus.CommitUnknown,
                request.OperationId,
                request.AssetId,
                request.ExpectedRelativePath,
                request.TargetRelativePath,
                NewMetadataVersion: null,
                CleanupComplete: false,
                LibraryMissingReassociationErrorCodes
                    .CommitOutcomeUnknown);
        }
        catch (Exception error)
            when (error is DbUpdateException or SqliteException)
        {
            primary = error;
            result = ReassociationRejected(
                request,
                LibraryMissingReassociationErrorCodes
                    .PersistenceFailed);
        }
        catch (Exception error)
        {
            primary = error;
            result = ReassociationRejected(
                request,
                LibraryMissingReassociationErrorCodes
                    .AccessUnavailable);
        }

        LibraryLifecycleCommitKnowledge commitKnowledge =
            commitReturned
                ? LibraryLifecycleCommitKnowledge.Committed
                : commitAttempted
                    ? LibraryLifecycleCommitKnowledge.Unknown
                    : LibraryLifecycleCommitKnowledge.NotAttempted;
        Exception? closeFailure =
            await CloseReassociationResourcesAsync(
                transaction,
                context,
                source,
                use,
                grant,
                rootGuard,
                candidateParentGuard,
                settingsRootGuard,
                commitKnowledge,
                primary);

        if (commitReturned)
        {
            return closeFailure is null
                ? result ?? ReassociationSucceeded(
                    request,
                    request.TargetRelativePath,
                    checked(request.ExpectedMetadataVersion + 1),
                    cleanupComplete: true)
                : (result ?? ReassociationSucceeded(
                    request,
                    request.TargetRelativePath,
                    checked(request.ExpectedMetadataVersion + 1),
                    cleanupComplete: false)) with
                {
                    CleanupComplete = false,
                    ErrorCode =
                        LibraryMissingReassociationErrorCodes
                            .CleanupUnconfirmed
                };
        }

        if (result?.Status
            == LibraryMissingReassociationStatus.CommitUnknown)
        {
            return result with
            {
                CleanupComplete = closeFailure is null
            };
        }

        if (primary is OperationCanceledException)
        {
            ThrowReassociationWithCleanup(primary, closeFailure);
        }
        if (primary is not null && result is null)
        {
            ThrowReassociationWithCleanup(primary, closeFailure);
        }
        if (result is null)
        {
            result = ReassociationRejected(
                request,
                LibraryMissingReassociationErrorCodes
                    .PersistenceFailed);
        }
        return closeFailure is null
            ? result
            : result with { CleanupComplete = false };
    }

    private async ValueTask<Exception?>
        CloseReassociationResourcesAsync(
            IDbContextTransaction? transaction,
            MediaDesktopDbContext? context,
            FileStream? source,
            ILibraryLifecycleReassociationMutationUse? use,
            ILibraryLifecycleHostGrant? grant,
            IRootIdentityHandle? rootGuard,
            IRootIdentityHandle? candidateParentGuard,
            IRootIdentityHandle? settingsRootGuard,
            LibraryLifecycleCommitKnowledge commitKnowledge,
            Exception? primary)
    {
        var chain =
            new EfLibraryLifecycleStore.RetainedResourceCloseChain(
                transaction,
                context,
                source,
                use,
                grant,
                maintenance: null,
                LibraryLifecyclePhase.Commit,
                commitKnowledge,
                committedOperation: null,
                primary,
                rootGuard,
                candidateParentGuard,
                settingsRootGuard);
        Exception? closeFailure;
        try
        {
            closeFailure = await chain.RetryCloseAsync(
                CancellationToken.None);
        }
        catch (Exception error)
        {
            chain.RecordCleanupFailure(error);
            closeFailure = error;
        }
        if (closeFailure is not null)
        {
            lock (_closeSync)
            {
                _closeFailures[chain] = closeFailure;
            }
        }
        return closeFailure;
    }

    private static bool AssetIdentityMatches(
        MediaAssetRow asset,
        LibraryMissingRecordReassociationRequest request) =>
        asset.StorageRoot == LibraryStorageRoot.Library
        && asset.LifecycleState == LibraryLifecycleState.Active
        && asset.MetadataVersion
            == request.ExpectedMetadataVersion
        && asset.LifecycleVersion
            == request.ExpectedLifecycleVersion
        && StringComparer.Ordinal.Equals(
            asset.ActualFilename,
            request.ExpectedActualFilename)
        && StringComparer.Ordinal.Equals(
            asset.RelativePath,
            request.ExpectedRelativePath)
        && StringComparer.Ordinal.Equals(
            asset.DisplayName ?? string.Empty,
            request.ExpectedDisplayName)
        && asset.Size == request.ExpectedSize
        && StringComparer.OrdinalIgnoreCase.Equals(
            asset.Sha256,
            request.ExpectedSha256);

    private static bool ReceiptMatches(
        LibraryMissingReassociationOperationRow receipt,
        LibraryMissingRecordReassociationRequest request,
        string scopeFingerprint,
        RootIdentity rootIdentity,
        string intentFingerprint,
        string targetRelativePath) =>
        receipt.AssetId == request.AssetId
        && receipt.PersistentSpaceId
            == ParsePersistentSpaceId(scopeFingerprint)
        && receipt.LibraryRootVolumeSerialNumber
            == (long)rootIdentity.VolumeSerialNumber
        && StringComparer.OrdinalIgnoreCase.Equals(
            receipt.LibraryRootFileId,
            rootIdentity.FileId)
        && StringComparer.Ordinal.Equals(
            receipt.IntentSha256,
            intentFingerprint)
        && StringComparer.Ordinal.Equals(
            receipt.OldActualFilename,
            request.ExpectedActualFilename)
        && StringComparer.Ordinal.Equals(
            receipt.OldRelativePath,
            request.ExpectedRelativePath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            receipt.NewRelativePath,
            targetRelativePath)
        && receipt.PreviousMetadataVersion
            == request.ExpectedMetadataVersion
        && receipt.Size == request.ExpectedSize
        && StringComparer.OrdinalIgnoreCase.Equals(
            receipt.Sha256,
            request.ExpectedSha256);

    private static Guid? ParsePersistentSpaceId(
        string scopeFingerprint)
    {
        const string prefix = "managed:";
        return scopeFingerprint.StartsWith(
                prefix,
                StringComparison.Ordinal)
            && Guid.TryParseExact(
                scopeFingerprint[prefix.Length..],
                "D",
                out Guid id)
            ? id
            : null;
    }

    private static string ScopeFingerprint(
        ILibraryLifecycleHostGrant grant) =>
        grant.Scope.IdentityState == SpaceIdentityState.Assigned
            ? "managed:" + grant.Scope.SpaceId.ToString()
            : "legacy";

    private static string IntentFingerprint(
        LibraryMissingRecordReassociationRequest request,
        string scopeFingerprint,
        RootIdentity rootIdentity,
        string targetRelativePath)
    {
        string material = string.Join(
            '\u001F',
            request.OperationId.ToString("D"),
            request.AssetId.ToString("D"),
            scopeFingerprint,
            rootIdentity.VolumeSerialNumber.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            rootIdentity.FileId,
            request.ExpectedActualFilename,
            request.ExpectedDisplayName,
            request.ExpectedLibraryDirectory,
            request.ExpectedRelativePath,
            targetRelativePath,
            request.ExpectedMetadataVersion.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            request.ExpectedLifecycleVersion.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            request.ExpectedSize.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            request.ExpectedSha256.ToUpperInvariant());
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private static async Task<bool> HasActiveWorkspaceReferenceAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        string targetRelativePath,
        CancellationToken cancellationToken)
    {
        ConflictCaseRow[] activeConflicts =
            await context.ConflictCases
            .AsNoTracking()
            .Include(row => row.Matches)
            .Where(
                row => row.ActiveInboxItemId != null
                    && row.OperationId == null)
            .ToArrayAsync(cancellationToken);
        if (activeConflicts.Any(row =>
            row.Matches.Any(match =>
                match.AssetId == assetId)
            || TargetNameMatches(
                row.TargetFilename,
                targetRelativePath)))
        {
            return true;
        }

        IngestOperationRow[] pendingIngest =
            await context.IngestOperations
                .AsNoTracking()
                .Where(row =>
                    row.Stage != IngestOperationStage.Completed
                    || row.ActiveInboxItemId != null
                    || row.RecoveryBlockedFromStage != null
                    || row.NextCleanupAttemptAtUtc != null
                    || row.BackupState
                        == IngestBackupState.Pending
                    || row.BackupState
                        == IngestBackupState.Restored)
                .ToArrayAsync(cancellationToken);
        if (pendingIngest.Any(row =>
            TargetNameMatches(
                row.TargetFilename,
                targetRelativePath)
            || row.ExpectedTargetRelativePath is string expected
            && TargetNameMatches(
                expected,
                targetRelativePath)))
        {
            return true;
        }

        IngestOperationRow[] ingest = await context.IngestOperations
            .AsNoTracking()
            .Where(row => row.AssetId == assetId
                || row.ReplacementAssetId == assetId)
            .ToArrayAsync(cancellationToken);
        if (ingest.Length == 0)
        {
            return false;
        }
        if (ingest.Any(row =>
            row.Stage != IngestOperationStage.Completed
            || row.ActiveInboxItemId != null
            || row.RecoveryBlockedFromStage is not null
            || row.NextCleanupAttemptAtUtc is not null
            || row.BackupState is
                IngestBackupState.Pending
                or IngestBackupState.Restored))
        {
            return true;
        }

        Guid[] operationIds = ingest
            .Select(row => row.Id)
            .ToArray();
        return await context.IngestCleanupEntries
            .AsNoTracking()
            .AnyAsync(
                row => operationIds.Contains(row.OperationId)
                    && row.CompletedAtUtc == null,
                cancellationToken);
    }

    private static bool TargetNameMatches(
        string? reserved,
        string targetRelativePath)
    {
        if (string.IsNullOrWhiteSpace(reserved))
        {
            return false;
        }
        string normalized = reserved
            .Replace('\\', '/')
            .TrimStart('/');
        return StringComparer.OrdinalIgnoreCase.Equals(
            normalized,
            targetRelativePath.Replace('\\', '/'));
    }

    private static bool IsDirectChildPath(string relativePath) =>
        !Path.IsPathRooted(relativePath)
        && !relativePath.Contains(':', StringComparison.Ordinal)
        && !relativePath.Any(char.IsControl)
        && relativePath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries).Length == 1;

    private static void VerifyDatabasePath(
        MediaDesktopDbContext context,
        string expectedDatabasePath)
    {
        string actual = Path.GetFullPath(
            context.Database.GetDbConnection().DataSource);
        if (!SameDirectory(actual, expectedDatabasePath))
        {
            throw new LibraryLifecycleServiceException(
                LibraryLifecycleCode.WrongScope,
                LibraryLifecyclePhase.Scope,
                Guid.Empty,
                LibraryLifecycleCommitKnowledge.NotAttempted,
                new InvalidOperationException(
                    "library.missing.reassociation.database_scope"));
        }
    }

    private static bool TryResolveSamePhysicalRoot(
        string directory,
        RootIdentity expectedIdentity,
        out IRootIdentityHandle? guard)
    {
        guard = null;
        try
        {
            IRootIdentityHandle resolved =
                new Win32RootIdentityResolver().Resolve(
                    directory);
            if (resolved.Snapshot.Identity
                != expectedIdentity)
            {
                resolved.Dispose();
                return false;
            }
            guard = resolved;
            return true;
        }
        catch (Exception error) when (error is
            SpaceClaimException
            or IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException
            or ArgumentException
            or System.ComponentModel.Win32Exception
            or DllNotFoundException
            or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static string? ValidateReassociationRequest(
        LibraryMissingRecordReassociationRequest? request)
    {
        if (request is null
            || request.OperationId == Guid.Empty
            || request.AssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || request.ExpectedSize < 0
            || !IsSha256(request.ExpectedSha256)
            || request.ExpectedStorageRoot
                != LibraryStorageRoot.Library
            || string.IsNullOrWhiteSpace(
                request.ExpectedActualFilename)
            || string.IsNullOrWhiteSpace(
                request.ExpectedDisplayName)
            || string.IsNullOrWhiteSpace(
                request.ExpectedLibraryDirectory)
            || string.IsNullOrWhiteSpace(
                request.ExpectedRelativePath)
            || string.IsNullOrWhiteSpace(
                request.TargetRelativePath)
            || string.IsNullOrWhiteSpace(request.CandidatePath))
        {
            return LibraryMissingReassociationErrorCodes
                .InvalidRequest;
        }

        try
        {
            if (!Path.IsPathFullyQualified(
                    request.ExpectedLibraryDirectory)
                || !Path.IsPathFullyQualified(
                    request.CandidatePath)
                || !IsDirectChildPath(
                    request.ExpectedRelativePath)
                || !IsDirectChildPath(
                    request.TargetRelativePath)
                || !StringComparer.Ordinal.Equals(
                    request.ExpectedActualFilename,
                    request.ExpectedRelativePath)
                || !StringComparer.Ordinal.Equals(
                    request.TargetRelativePath,
                    Path.GetFileName(
                        request.TargetRelativePath))
                || StringComparer.OrdinalIgnoreCase.Equals(
                    request.ExpectedRelativePath,
                    request.TargetRelativePath))
            {
                return LibraryMissingReassociationErrorCodes
                    .InvalidRequest;
            }
        }
        catch (Exception error) when (error is
            ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return LibraryMissingReassociationErrorCodes
                .InvalidRequest;
        }

        return null;
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

    private static LibraryMissingReassociationResult
        ReassociationRejected(
            LibraryMissingRecordReassociationRequest? request,
            string errorCode) =>
        new(
            LibraryMissingReassociationStatus.Rejected,
            request?.OperationId ?? Guid.Empty,
            request?.AssetId ?? Guid.Empty,
            request?.ExpectedRelativePath,
            request?.TargetRelativePath,
            NewMetadataVersion: null,
            CleanupComplete: true,
            errorCode);

    private static LibraryMissingReassociationResult
        ReassociationSucceeded(
            LibraryMissingRecordReassociationRequest request,
            string targetRelativePath,
            long newMetadataVersion,
            bool cleanupComplete) =>
        new(
            LibraryMissingReassociationStatus.Reassociated,
            request.OperationId,
            request.AssetId,
            request.ExpectedRelativePath,
            targetRelativePath,
            newMetadataVersion,
            cleanupComplete,
            ErrorCode: null);

    private static void ThrowReassociationWithCleanup(
        Exception primary,
        Exception? cleanup)
    {
        if (cleanup is null)
        {
            System.Runtime.ExceptionServices
                .ExceptionDispatchInfo.Capture(primary)
                .Throw();
        }
        throw new AggregateException(
            "library.missing.reassociation.cleanup_unknown",
            primary,
            cleanup);
    }
}
