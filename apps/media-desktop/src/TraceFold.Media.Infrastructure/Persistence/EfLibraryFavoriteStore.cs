using System.Data;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Persistence;

public interface ILibraryShutdownCloseParticipant
{
    string ShutdownParticipantName { get; }

    bool TrySealForShutdown();

    ValueTask<LibraryShutdownCloseResult>
        CloseRetainedForShutdownAsync(
            CancellationToken cancellationToken);
}

public sealed record LibraryShutdownCloseResult(
    bool Confirmed,
    string Code,
    IReadOnlyList<string> UnconfirmedResources);

public sealed class EfLibraryFavoriteStore(
    ILibraryLifecycleHostGrantFactory grants,
    IDbContextFactory<MediaDesktopDbContext> contexts,
    TimeProvider? timeProvider = null)
    : ILibraryFavoriteStore,
      ILibraryShutdownCloseParticipant,
      IAsyncDisposable
{
    private readonly ILibraryLifecycleHostGrantFactory _grants =
        grants ?? throw new ArgumentNullException(nameof(grants));
    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts =
        contexts ?? throw new ArgumentNullException(nameof(contexts));
    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _retryClose = new(1, 1);
    private readonly object _closeSync = new();
    private readonly Dictionary<
        EfLibraryLifecycleStore.RetainedResourceCloseChain,
        Exception> _closeFailures = [];
    private bool _closing;

    public string ShutdownParticipantName => "favorite";

    public async Task<LibraryFavoriteSetResult> SetAsync(
        LibraryFavoriteSetRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            lock (_closeSync)
            {
                if (_closing || _closeFailures.Count != 0)
                {
                    return Result(
                        LibraryFavoriteSetStatus.Unavailable);
                }
            }

            return await SetCoreAsync(
                request,
                cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!TrySealForShutdown())
        {
            throw new IOException(
                "library.favorite.close_active_write");
        }
        if (SnapshotCloseFailures().Count != 0)
        {
            throw new IOException(
                "library.favorite.close_retained_requires_explicit_request");
        }
        return ValueTask.CompletedTask;
    }

    public bool TrySealForShutdown()
    {
        lock (_closeSync)
        {
            _closing = true;
        }
        if (!_writeGate.Wait(0))
        {
            return false;
        }
        _writeGate.Release();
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
                Code: "library.favorite.close_failed",
                Array.AsReadOnly(new[]
                {
                    exception.GetType().FullName ?? "Unknown"
                }));
        }

        FavoriteRetainedCloseFailure[] failures =
            SnapshotCloseFailures().ToArray();
        return failures.Length == 0
            ? new LibraryShutdownCloseResult(
                Confirmed: true,
                Code: "library.favorite.close_confirmed",
                UnconfirmedResources: [])
            : new LibraryShutdownCloseResult(
                Confirmed: false,
                Code: "library.favorite.close_retained",
                UnconfirmedResources: Array.AsReadOnly(
                    failures
                        .SelectMany(item =>
                            ResourceSuffixes(item.Resources))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray()));
    }

    internal IReadOnlyList<FavoriteRetainedCloseFailure>
        SnapshotCloseFailures()
    {
        lock (_closeSync)
        {
            return Array.AsReadOnly(_closeFailures
                .Select(item => new FavoriteRetainedCloseFailure(
                    item.Key,
                    item.Value))
                .ToArray());
        }
    }

    internal async ValueTask RetryUncertainCloseAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_writeGate.Wait(0))
        {
            throw new IOException(
                "library.favorite.close_active_write");
        }
        try
        {
            if (!_retryClose.Wait(0))
            {
                throw new IOException(
                    "library.favorite.close_retry_active");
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
                        "library.favorite.retained_close_failed",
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
            _writeGate.Release();
        }
    }

    private async Task<LibraryFavoriteSetResult> SetCoreAsync(
        LibraryFavoriteSetRequest request,
        CancellationToken cancellationToken)
    {
        ILibraryLifecycleHostGrant? grant = null;
        MediaDesktopDbContext? context = null;
        IDbContextTransaction? transaction = null;
        LibraryFavoriteSetResult? result = null;
        Exception? primary = null;
        bool databaseReady = false;
        bool commitAttempted = false;
        bool commitReturned = false;
        try
        {
            grant = await _grants.AcquireAsync(cancellationToken)
                ?? throw new InvalidDataException(
                    "library.favorite.host_grant_missing");
            grant.EnsureActive();
            context = await _contexts.CreateDbContextAsync(
                cancellationToken);
            RequireSameDatabase(grant, context);
            grant.EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            databaseReady = true;

            transaction =
                await context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            MediaAssetRow? asset = await context.MediaAssets
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.Id == request.AssetId,
                    cancellationToken);
            if (asset is null)
            {
                result = Result(
                    LibraryFavoriteSetStatus.NotFound);
            }
            else
            {
                LibraryFavoriteObservation current =
                    await ReadFavoriteAsync(
                        context,
                        request.AssetId,
                        cancellationToken);
                if (asset.LifecycleState
                        != LibraryLifecycleState.Active
                    || asset.LifecycleVersion
                        != request.ExpectedLifecycleVersion)
                {
                    result = Result(
                        LibraryFavoriteSetStatus.LifecycleConflict,
                        current);
                }
                else if (current.Version
                    != request.ExpectedFavoriteVersion)
                {
                    result = Result(
                        LibraryFavoriteSetStatus.VersionConflict,
                        current);
                }
                else if (current.Version == 0)
                {
                    if (!request.DesiredIsFavorite)
                    {
                        result = Result(
                            LibraryFavoriteSetStatus.Unchanged,
                            current);
                    }
                    else
                    {
                        var row = new LibraryFavoriteRow
                        {
                            AssetId = request.AssetId,
                            IsFavorite = true,
                            FavoriteVersion = 1,
                            UpdatedAtUtc = GetNow()
                        };
                        context.LibraryFavorites.Add(row);
                        int written = 0;
                        bool saveSucceeded = false;
                        try
                        {
                            written = await context.SaveChangesAsync(
                                cancellationToken);
                            saveSucceeded = true;
                        }
                        catch (DbUpdateException error)
                            when (IsUniqueConstraint(error))
                        {
                            context.ChangeTracker.Clear();
                            result = await ClassifyNoMutationAsync(
                                context,
                                request,
                                cancellationToken);
                        }

                        if (saveSucceeded)
                        {
                            if (written != 1)
                            {
                                result = Result(
                                    LibraryFavoriteSetStatus.Failed);
                            }
                            else
                            {
                                grant.EnsureActive();
                                cancellationToken
                                    .ThrowIfCancellationRequested();
                                commitAttempted = true;
                                await transaction.CommitAsync(
                                    cancellationToken);
                                commitReturned = true;
                                result = Result(
                                    LibraryFavoriteSetStatus.Applied,
                                    new LibraryFavoriteObservation(
                                        isFavorite: true,
                                        version: 1));
                            }
                        }
                    }
                }
                else if (current.IsFavorite
                    == request.DesiredIsFavorite)
                {
                    result = Result(
                        LibraryFavoriteSetStatus.Unchanged,
                        current);
                }
                else if (current.Version == long.MaxValue)
                {
                    result = Result(
                        LibraryFavoriteSetStatus.Failed);
                }
                else
                {
                    long nextVersion = current.Version + 1;
                    int affected = await context.LibraryFavorites
                        .Where(row =>
                            row.AssetId == request.AssetId
                            && row.FavoriteVersion
                                == request.ExpectedFavoriteVersion)
                        .ExecuteUpdateAsync(
                            setters => setters
                                .SetProperty(
                                    row => row.IsFavorite,
                                    request.DesiredIsFavorite)
                                .SetProperty(
                                    row => row.FavoriteVersion,
                                    nextVersion)
                                .SetProperty(
                                    row => row.UpdatedAtUtc,
                                    GetNow()),
                            cancellationToken);
                    if (affected != 1)
                    {
                        result = await ClassifyNoMutationAsync(
                            context,
                            request,
                            cancellationToken);
                    }
                    else
                    {
                        grant.EnsureActive();
                        cancellationToken
                            .ThrowIfCancellationRequested();
                        commitAttempted = true;
                        await transaction.CommitAsync(
                            cancellationToken);
                        commitReturned = true;
                        result = Result(
                            LibraryFavoriteSetStatus.Applied,
                            new LibraryFavoriteObservation(
                                request.DesiredIsFavorite,
                                nextVersion));
                    }
                }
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
            result = Result(
                LibraryFavoriteSetStatus.CommitOutcomeUnknown);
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
            grant,
            commitKnowledge,
            primary);

        if (primary is OperationCanceledException
            && !commitAttempted)
        {
            if (closeFailure is not null)
            {
                throw new IOException(
                    "library.favorite.close_uncertain_after_cancel",
                    new AggregateException(
                        primary,
                        closeFailure));
            }
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (commitReturned)
        {
            return result
                ?? Result(LibraryFavoriteSetStatus.Failed);
        }
        if (result?.Status
            == LibraryFavoriteSetStatus.CommitOutcomeUnknown)
        {
            return result;
        }
        if (closeFailure is not null)
        {
            return Result(
                LibraryFavoriteSetStatus.Unavailable);
        }
        if (primary is not null)
        {
            return Result(
                databaseReady
                    ? LibraryFavoriteSetStatus.Failed
                    : LibraryFavoriteSetStatus.Unavailable);
        }
        return result
            ?? Result(LibraryFavoriteSetStatus.Failed);
    }

    private async ValueTask<Exception?> CloseResourcesAsync(
        IDbContextTransaction? transaction,
        MediaDesktopDbContext? context,
        ILibraryLifecycleHostGrant? grant,
        LibraryLifecycleCommitKnowledge commitKnowledge,
        Exception? primary)
    {
        var chain =
            new EfLibraryLifecycleStore.RetainedResourceCloseChain(
                transaction: transaction,
                context: context,
                source: null,
                use: null,
                grant: grant,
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

    private static async Task<LibraryFavoriteSetResult>
        ClassifyNoMutationAsync(
            MediaDesktopDbContext context,
            LibraryFavoriteSetRequest request,
            CancellationToken cancellationToken)
    {
        MediaAssetRow? asset = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.Id == request.AssetId,
                cancellationToken);
        if (asset is null)
        {
            return Result(LibraryFavoriteSetStatus.NotFound);
        }

        LibraryFavoriteObservation current =
            await ReadFavoriteAsync(
                context,
                request.AssetId,
                cancellationToken);
        if (asset.LifecycleState != LibraryLifecycleState.Active
            || asset.LifecycleVersion
                != request.ExpectedLifecycleVersion)
        {
            return Result(
                LibraryFavoriteSetStatus.LifecycleConflict,
                current);
        }
        if (current.Version != request.ExpectedFavoriteVersion)
        {
            return Result(
                LibraryFavoriteSetStatus.VersionConflict,
                current);
        }
        if (current.IsFavorite == request.DesiredIsFavorite)
        {
            return Result(
                LibraryFavoriteSetStatus.Unchanged,
                current);
        }
        return Result(LibraryFavoriteSetStatus.Failed);
    }

    private static async Task<LibraryFavoriteObservation>
        ReadFavoriteAsync(
            MediaDesktopDbContext context,
            Guid assetId,
            CancellationToken cancellationToken)
    {
        LibraryFavoriteRow? row = await context.LibraryFavorites
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.AssetId == assetId,
                cancellationToken);
        if (row is null)
        {
            return new LibraryFavoriteObservation(
                isFavorite: false,
                version: 0);
        }
        if (row.FavoriteVersion <= 0
            || row.UpdatedAtUtc == default)
        {
            throw new InvalidDataException(
                "library.favorite.row_invalid");
        }
        return new LibraryFavoriteObservation(
            row.IsFavorite,
            row.FavoriteVersion);
    }

    private static void RequireSameDatabase(
        ILibraryLifecycleHostGrant grant,
        MediaDesktopDbContext context)
    {
        if (!grant.DataRoot.AncestryVerified
            || !Path.IsPathFullyQualified(grant.DataRoot.CanonicalPath)
            || !Path.IsPathFullyQualified(grant.DatabasePath))
        {
            throw new InvalidDataException(
                "library.favorite.host_binding_invalid");
        }

        string dataRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(grant.DataRoot.CanonicalPath));
        string database = ControlledPathGuard.RequireDescendant(
            dataRoot,
            grant.DatabasePath);
        ControlledReparseGuard.RejectPath(
            dataRoot,
            database,
            includeCandidate: true);
        if (!File.Exists(database)
            || File.GetAttributes(database)
                .HasFlag(FileAttributes.Directory))
        {
            throw new InvalidDataException(
                "library.favorite.host_database_missing");
        }

        var connection = context.Database.GetDbConnection();
        if (connection is not SqliteConnection sqlite
            || !Path.IsPathFullyQualified(sqlite.DataSource)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(sqlite.DataSource),
                database))
        {
            throw new InvalidDataException(
                "library.favorite.host_database_mismatch");
        }
    }

    private static bool IsUniqueConstraint(
        DbUpdateException error)
    {
        for (Exception? current = error;
            current is not null;
            current = current.InnerException)
        {
            if (current is SqliteException sqlite
                && sqlite.SqliteExtendedErrorCode
                    is 1555 or 2067)
            {
                return true;
            }
        }
        return false;
    }

    private static IReadOnlyList<string> ResourceSuffixes(
        EfLibraryLifecycleStore.RetainedResourceCloseChain resources)
    {
        var suffixes = new List<string>();
        if (resources.Transaction is not null)
            suffixes.Add("favorite:transaction");
        if (resources.Context is not null)
            suffixes.Add("favorite:context");
        if (resources.Grant is not null)
            suffixes.Add("favorite:grant");
        return Array.AsReadOnly(suffixes.ToArray());
    }

    private DateTimeOffset GetNow()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (now == default)
        {
            throw new InvalidOperationException(
                "library.favorite.clock_invalid");
        }
        return now;
    }

    private static void ValidateRequest(
        LibraryFavoriteSetRequest request)
    {
        if (request.AssetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A persisted asset id is required.",
                nameof(request));
        }
        if (request.ExpectedFavoriteVersion < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Expected favorite version cannot be negative.");
        }
        if (request.ExpectedLifecycleState
                != LibraryLifecycleState.Active
            || request.ExpectedLifecycleVersion <= 0
            || !Enum.IsDefined(request.ExpectedLifecycleState))
        {
            throw new ArgumentException(
                "An Active positive lifecycle observation is required.",
                nameof(request));
        }
    }

    private static LibraryFavoriteSetResult Result(
        LibraryFavoriteSetStatus status,
        LibraryFavoriteObservation? observation = null) =>
        new(status, observation);

    internal sealed record FavoriteRetainedCloseFailure(
        EfLibraryLifecycleStore.RetainedResourceCloseChain Resources,
        Exception Failure);
}
