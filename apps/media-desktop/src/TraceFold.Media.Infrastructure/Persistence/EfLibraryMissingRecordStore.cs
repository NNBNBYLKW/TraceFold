using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed partial class EfLibraryMissingRecordStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory,
    ILibraryAvailabilityProbe availabilityProbe,
    ILibraryLifecycleHostGrantFactory? reassociationGrants = null)
    : ILibraryMissingRecordStore,
      ILibraryMissingRecordReassociationStore,
      ILibraryShutdownCloseParticipant,
      IAsyncDisposable
{
    private readonly IDbContextFactory<MediaDesktopDbContext>
        _contextFactory = contextFactory
        ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly ILibraryAvailabilityProbe _availabilityProbe =
        availabilityProbe
        ?? throw new ArgumentNullException(nameof(availabilityProbe));
    private readonly ILibraryLifecycleHostGrantFactory?
        _reassociationGrants = reassociationGrants;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _retryClose = new(1, 1);
    private readonly object _closeSync = new();
    private readonly Dictionary<
        EfLibraryLifecycleStore.RetainedResourceCloseChain,
        Exception> _closeFailures = [];
    private bool _closing;

    public string ShutdownParticipantName => "missing";

    public async Task<LibraryRemoveMissingResult> RemoveAsync(
        LibraryRemoveMissingRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsValidRequest(request))
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.InvalidRequest);
        }
        if (request.ExpectedStorageRoot
            != LibraryStorageRoot.Library)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.UnsupportedStorage);
        }

        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            lock (_closeSync)
            {
                if (_closing || _closeFailures.Count != 0)
                {
                    return Failure(
                        LibraryMissingRemoveErrorCodes.PersistenceFailed);
                }
            }

            return await RemoveCoreAsync(
                request,
                cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!TrySealForShutdown())
        {
            throw new IOException(
                "library.missing.remove.close_active_operation");
        }
        if (SnapshotCloseFailures().Count != 0)
        {
            throw new IOException(
                "library.missing.remove.close_retained_requires_explicit_request");
        }
        return ValueTask.CompletedTask;
    }

    public bool TrySealForShutdown()
    {
        lock (_closeSync)
        {
            _closing = true;
        }
        if (!_operationGate.Wait(0))
        {
            return false;
        }
        _operationGate.Release();
        return true;
    }

    public async ValueTask<LibraryShutdownCloseResult>
        CloseRetainedForShutdownAsync(
            CancellationToken cancellationToken)
    {
        try
        {
            await RetryUncertainCloseAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            return new LibraryShutdownCloseResult(
                Confirmed: false,
                Code: "library.missing.remove.close_failed",
                Array.AsReadOnly(new[]
                {
                    exception.GetType().FullName ?? "Unknown"
                }));
        }

        RetainedCloseFailure[] failures =
            SnapshotCloseFailures().ToArray();
        return failures.Length == 0
            ? new LibraryShutdownCloseResult(
                Confirmed: true,
                Code: "library.missing.remove.close_confirmed",
                UnconfirmedResources: [])
            : new LibraryShutdownCloseResult(
                Confirmed: false,
                Code: "library.missing.remove.close_retained",
                UnconfirmedResources: Array.AsReadOnly(
                    failures
                        .SelectMany(item =>
                            ResourceSuffixes(item.Resources))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray()));
    }

    internal IReadOnlyList<RetainedCloseFailure>
        SnapshotCloseFailures()
    {
        lock (_closeSync)
        {
            return Array.AsReadOnly(_closeFailures
                .Select(item => new RetainedCloseFailure(
                    item.Key,
                    item.Value))
                .ToArray());
        }
    }

    internal async ValueTask RetryUncertainCloseAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_operationGate.Wait(0))
        {
            throw new IOException(
                "library.missing.remove.close_active_operation");
        }
        try
        {
            if (!_retryClose.Wait(0))
            {
                throw new IOException(
                    "library.missing.remove.close_retry_active");
            }
            try
            {
                KeyValuePair<
                    EfLibraryLifecycleStore.RetainedResourceCloseChain,
                    Exception>[] snapshot;
                lock (_closeSync)
                {
                    snapshot = _closeFailures.ToArray();
                }

                var failures = new List<Exception>();
                foreach (KeyValuePair<
                    EfLibraryLifecycleStore.RetainedResourceCloseChain,
                    Exception> item in snapshot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Exception? failure =
                        await item.Key.RetryCloseAsync(
                            cancellationToken);
                    if (failure is null)
                    {
                        lock (_closeSync)
                        {
                            _closeFailures.Remove(item.Key);
                        }
                        continue;
                    }

                    lock (_closeSync)
                    {
                        _closeFailures[item.Key] = failure;
                    }
                    failures.Add(failure);
                }

                if (failures.Count != 0)
                {
                    throw new IOException(
                        "library.missing.remove.retained_close_failed",
                        new AggregateException(failures));
                }
            }
            finally
            {
                _retryClose.Release();
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<LibraryRemoveMissingResult> RemoveCoreAsync(
        LibraryRemoveMissingRequest request,
        CancellationToken cancellationToken)
    {
        MediaDesktopDbContext? context = null;
        IDbContextTransaction? transaction = null;
        LibraryRemoveMissingResult? result = null;
        Exception? primary = null;
        bool commitAttempted = false;
        bool commitReturned = false;
        try
        {
            context = await _contextFactory.CreateDbContextAsync(
                cancellationToken);
            transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);

            AppSettingsRow? settings = await context.AppSettings
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.Id == 1,
                    cancellationToken);
            if (settings is null)
            {
                result = Failure(
                    LibraryMissingRemoveErrorCodes.SettingsMissing);
            }
            else if (!SameDirectory(
                    settings.LibraryDirectory,
                    request.ExpectedLibraryDirectory))
            {
                result = Failure(
                    LibraryMissingRemoveErrorCodes.RootChanged);
            }
            else
            {
                MediaAssetRow? asset = await context.MediaAssets
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        row => row.Id == request.AssetId,
                        cancellationToken);
                if (asset is null)
                {
                    result = Failure(
                        LibraryMissingRemoveErrorCodes.RecordMissing);
                }
                else if (asset.StorageRoot
                    != LibraryStorageRoot.Library)
                {
                    result = Failure(
                        LibraryMissingRemoveErrorCodes.UnsupportedStorage);
                }
                else if (asset.LifecycleState
                    != LibraryLifecycleState.Active)
                {
                    result = Failure(
                        LibraryMissingRemoveErrorCodes.NotConfirmedMissing);
                }
                else if (asset.MetadataVersion
                        != request.ExpectedMetadataVersion
                    || asset.LifecycleVersion
                        != request.ExpectedLifecycleVersion)
                {
                    result = Failure(
                        LibraryMissingRemoveErrorCodes.VersionConflict);
                }
                else if (!StringComparer.OrdinalIgnoreCase.Equals(
                    asset.RelativePath,
                    request.ExpectedRelativePath))
                {
                    result = Failure(
                        LibraryMissingRemoveErrorCodes.PathChanged);
                }
                else
                {
                    result = await RemoveValidatedAsync(
                        context,
                        request,
                        settings,
                        asset,
                        cancellationToken);
                }
            }

            if (result.Succeeded)
            {
                cancellationToken.ThrowIfCancellationRequested();
                commitAttempted = true;
                await transaction.CommitAsync(cancellationToken);
                commitReturned = true;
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
            result = Failure(
                LibraryMissingRemoveErrorCodes.CommitOutcomeUnknown);
        }
        catch (Exception error)
            when (error is DbUpdateException or SqliteException)
        {
            primary = error;
            result = Failure(
                LibraryMissingRemoveErrorCodes.PersistenceFailed);
        }
        catch (Exception error)
        {
            primary = error;
        }

        LibraryLifecycleCommitKnowledge commitKnowledge =
            commitReturned
                ? LibraryLifecycleCommitKnowledge.Committed
                : commitAttempted
                    ? LibraryLifecycleCommitKnowledge.Unknown
                    : LibraryLifecycleCommitKnowledge.NotAttempted;
        Exception? closeFailure = await CloseResourcesAsync(
            transaction,
            context,
            commitKnowledge,
            primary);

        if (commitReturned)
        {
            return result
                ?? new LibraryRemoveMissingResult(true, null);
        }
        if (result?.ErrorCode
            == LibraryMissingRemoveErrorCodes.CommitOutcomeUnknown)
        {
            return result;
        }
        if (primary is OperationCanceledException)
        {
            ThrowWithCleanup(primary, closeFailure);
        }
        if (primary is not null && result is null)
        {
            ThrowWithCleanup(primary, closeFailure);
        }
        if (result is not null)
        {
            return result;
        }
        if (closeFailure is not null)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.PersistenceFailed);
        }
        return result
            ?? Failure(
                LibraryMissingRemoveErrorCodes.PersistenceFailed);
    }

    private async Task<LibraryRemoveMissingResult> RemoveValidatedAsync(
        MediaDesktopDbContext context,
        LibraryRemoveMissingRequest request,
        AppSettingsRow settings,
        MediaAssetRow asset,
        CancellationToken cancellationToken)
    {
        bool conflictBound = await context.ConflictCases
            .AsNoTracking()
            .AnyAsync(
                row => row.ActiveInboxItemId != null
                    && row.OperationId == null
                    && row.Matches.Any(match =>
                        match.AssetId == request.AssetId),
                cancellationToken);
        if (conflictBound)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.ConflictBound);
        }

        IngestOperationRow[] ingestReferences =
            await context.IngestOperations
                .AsNoTracking()
                .Where(row => row.AssetId == request.AssetId
                    || row.ReplacementAssetId == request.AssetId)
                .ToArrayAsync(cancellationToken);
        if (ingestReferences.Length > 0)
        {
            Guid[] operationIds = ingestReferences
                .Select(operation => operation.Id)
                .ToArray();
            IngestCleanupEntryRow[] cleanupEntries =
                await context.IngestCleanupEntries
                .AsNoTracking()
                .Where(entry =>
                    operationIds.Contains(entry.OperationId))
                .ToArrayAsync(cancellationToken);
            bool incompleteCleanup = cleanupEntries.Any(
                entry => entry.CompletedAtUtc == null);
            HashSet<Guid> completedBackupCleanup = cleanupEntries
                .Where(entry =>
                    StringComparer.OrdinalIgnoreCase.Equals(
                        entry.CleanupKind,
                        "replacementbackup")
                    && entry.CompletedAtUtc.HasValue)
                .Select(entry => entry.OperationId)
                .ToHashSet();
            bool incompleteBackup = ingestReferences.Any(operation =>
                operation.BackupState == IngestBackupState.Created
                && !completedBackupCleanup.Contains(operation.Id));
            if (incompleteCleanup || incompleteBackup)
            {
                return Failure(
                    LibraryMissingRemoveErrorCodes.CleanupBound);
            }

            bool unsafeReference = ingestReferences.Any(operation =>
                operation.Stage != IngestOperationStage.Completed
                || operation.ActiveInboxItemId != null
                || operation.RecoveryBlockedFromStage is not null
                || operation.NextCleanupAttemptAtUtc != null
                || operation.BackupState is
                    IngestBackupState.Pending
                    or IngestBackupState.Restored);
            if (unsafeReference)
            {
                return Failure(
                    LibraryMissingRemoveErrorCodes.IngestBound);
            }
        }

        IReadOnlyList<LibraryAssetAvailability> states =
            await _availabilityProbe.ProbeAsync(
                settings.LibraryDirectory,
                [asset.RelativePath],
                cancellationToken);
        LibraryAssetAvailability availability = states.Count == 1
            ? states[0]
            : LibraryAssetAvailability.Unknown;
        if (availability != LibraryAssetAvailability.ConfirmedMissing)
        {
            return Failure(
                availability == LibraryAssetAvailability.Available
                    ? LibraryMissingRemoveErrorCodes.Reappeared
                    : LibraryMissingRemoveErrorCodes.NotConfirmedMissing);
        }

        LibraryFavoriteRow[] favoriteRows =
            await context.LibraryFavorites
                .AsNoTracking()
                .Where(row => row.AssetId == request.AssetId)
                .Take(2)
                .ToArrayAsync(cancellationToken);
        if (favoriteRows.Length > 1
            || favoriteRows.Any(row =>
                row.FavoriteVersion <= 0
                || row.UpdatedAtUtc == default))
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.PersistenceFailed);
        }

        if (ingestReferences.Length > 0)
        {
            int expectedDetached = ingestReferences.Sum(operation =>
                (operation.AssetId == request.AssetId ? 1 : 0)
                + (operation.ReplacementAssetId
                    == request.AssetId ? 1 : 0));
            int detachedAssetId = await context.IngestOperations
                .Where(operation =>
                    operation.AssetId == request.AssetId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        operation => operation.AssetId,
                        (Guid?)null),
                    cancellationToken);
            int detachedReplacementId = await context.IngestOperations
                .Where(operation =>
                    operation.ReplacementAssetId
                        == request.AssetId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        operation => operation.ReplacementAssetId,
                        (Guid?)null),
                    cancellationToken);
            if (detachedAssetId + detachedReplacementId
                != expectedDetached)
            {
                return Failure(
                    LibraryMissingRemoveErrorCodes.VersionConflict);
            }
        }

        int removedFavorites = await context.LibraryFavorites
            .Where(row => row.AssetId == request.AssetId)
            .ExecuteDeleteAsync(cancellationToken);
        if (removedFavorites != favoriteRows.Length)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.VersionConflict);
        }

        int bookmarkCount = await context.EBookBookmarks
            .CountAsync(
                row => row.AssetId == request.AssetId,
                cancellationToken);
        int removedBookmarks = await context.EBookBookmarks
            .Where(row => row.AssetId == request.AssetId)
            .ExecuteDeleteAsync(cancellationToken);
        if (removedBookmarks != bookmarkCount)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.VersionConflict);
        }

        int progressCount = await context.EBookReaderProgress
            .CountAsync(
                row => row.AssetId == request.AssetId,
                cancellationToken);
        int removedProgress = await context.EBookReaderProgress
            .Where(row => row.AssetId == request.AssetId)
            .ExecuteDeleteAsync(cancellationToken);
        if (removedProgress != progressCount)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.VersionConflict);
        }

        string expectedNormalizedPath =
            request.ExpectedRelativePath.ToUpperInvariant();
        int removed = await context.MediaAssets
            .Where(row => row.Id == request.AssetId
                && row.MetadataVersion
                    == request.ExpectedMetadataVersion
                && row.LifecycleVersion
                    == request.ExpectedLifecycleVersion
                && row.NormalizedRelativePath
                    == expectedNormalizedPath
                && row.StorageRoot == LibraryStorageRoot.Library
                && row.LifecycleState == LibraryLifecycleState.Active)
            .ExecuteDeleteAsync(cancellationToken);
        if (removed != 1)
        {
            return Failure(
                LibraryMissingRemoveErrorCodes.VersionConflict);
        }

        return new LibraryRemoveMissingResult(true, null);
    }

    private async ValueTask<Exception?> CloseResourcesAsync(
        IDbContextTransaction? transaction,
        MediaDesktopDbContext? context,
        LibraryLifecycleCommitKnowledge commitKnowledge,
        Exception? primary)
    {
        var chain =
            new EfLibraryLifecycleStore.RetainedResourceCloseChain(
                transaction: transaction,
                context: context,
                source: null,
                use: null,
                grant: null,
                maintenance: null,
                phase: LibraryLifecyclePhase.Commit,
                commitKnowledge: commitKnowledge,
                committedOperation: null,
                primaryFailure: primary);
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

    private static void ThrowWithCleanup(
        Exception primary,
        Exception? cleanup)
    {
        if (cleanup is null)
        {
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        throw new AggregateException(
            "library.missing.remove.close_uncertain",
            primary,
            cleanup);
    }

    private static bool IsValidRequest(
        LibraryRemoveMissingRequest? request)
    {
        if (request is null
            || request.AssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion < 1
            || string.IsNullOrWhiteSpace(
                request.ExpectedLibraryDirectory)
            || string.IsNullOrWhiteSpace(
                request.ExpectedRelativePath))
        {
            return false;
        }

        try
        {
            return Path.IsPathFullyQualified(
                    request.ExpectedLibraryDirectory)
                && !Path.IsPathRooted(
                    request.ExpectedRelativePath)
                && !request.ExpectedRelativePath
                    .Split(
                        [
                            Path.DirectorySeparatorChar,
                            Path.AltDirectorySeparatorChar
                        ],
                        StringSplitOptions.RemoveEmptyEntries)
                    .Any(segment => segment is "." or "..");
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return false;
        }
    }

    private static bool SameDirectory(
        string left,
        string right)
    {
        try
        {
            return StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(right)));
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return false;
        }
    }

    private static LibraryRemoveMissingResult Failure(
        string errorCode) =>
        new(false, errorCode);

    private static IReadOnlyList<string> ResourceSuffixes(
        EfLibraryLifecycleStore.RetainedResourceCloseChain resources)
    {
        var suffixes = new List<string>();
        if (resources.Transaction is not null)
            suffixes.Add("missing:transaction");
        if (resources.Context is not null)
            suffixes.Add("missing:context");
        return Array.AsReadOnly(suffixes.ToArray());
    }

    internal sealed record RetainedCloseFailure(
        EfLibraryLifecycleStore.RetainedResourceCloseChain Resources,
        Exception Failure);
}
