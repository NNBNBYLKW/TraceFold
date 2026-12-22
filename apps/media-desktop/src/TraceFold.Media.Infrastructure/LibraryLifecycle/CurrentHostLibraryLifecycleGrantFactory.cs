using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.LibraryLifecycle;

/// <summary>One current Host, actual parent session and immutable DB factory. Construction is inert.</summary>
public sealed class CurrentHostLibraryLifecycleGrantFactory : ILibraryLifecycleHostGrantFactory, IAsyncDisposable
{
    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;
    private readonly AppDataPaths _paths;
    private readonly IDirectorySettingsStore _settings;
    private readonly JsonRootClaimCoordinator _coordinator;
    private readonly IRootClaimLease? _managed;
    private readonly ILegacyWriterSession? _legacy;
    private readonly LibraryLifecycleContentUseRegistry _content;
    private readonly object _sync = new();
    private readonly HashSet<Grant> _grants = [];
    private readonly List<Pending> _uncertain = [];
    private readonly LibraryLifecycleCloseFailureState _closeFailures = new();
    private readonly SemaphoreSlim _retryClose = new(1, 1);
    private TaskCompletionSource _drained = Completed();
    private LibraryLifecycleHostScope? _scope;
    private WriterSessionReference? _session;
    private RootIdentity? _dataIdentity, _libraryIdentity, _databaseIdentity;
    private string? _databasePath;
    private bool _closing;
    private int _acquiring;

    public CurrentHostLibraryLifecycleGrantFactory(IDbContextFactory<MediaDesktopDbContext> contexts,
        AppDataPaths paths, IDirectorySettingsStore settingsStore, JsonRootClaimCoordinator selectedCoordinator,
        LibraryLifecycleContentUseRegistry contentUses, IRootClaimLease? managedLease = null,
        ILegacyWriterSession? legacySession = null)
    {
        _contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _settings = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _coordinator = selectedCoordinator ?? throw new ArgumentNullException(nameof(selectedCoordinator));
        _content = contentUses ?? throw new ArgumentNullException(nameof(contentUses));
        _managed = managedLease; _legacy = legacySession;
        _content.BindFactory(this);
    }

    public async ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_closing || _uncertain.Count != 0 || _closeFailures.Snapshot().Failures.Count != 0)
                throw Denied(LibraryLifecycleCode.AccessUnknown);
            if ((_managed is null) == (_legacy is null)) throw Denied(LibraryLifecycleCode.AccessDenied);
            if (_acquiring == 0 && _grants.Count == 0) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _acquiring++;
        }
        AdmittedAudioUse? database = null, admitted = null;
        FileStream? pin = null;
        try
        {
            database = _coordinator.RetainLifecycleUse(_paths, _managed, _legacy, null, cancellationToken);
            await using (MediaDesktopDbContext context = await _contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
                VerifyContext(context, database.DatabasePath);
            LibraryFolders? folders = await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (folders is null) throw Denied(LibraryLifecycleCode.AccessUnknown);
            admitted = _coordinator.RetainLifecycleUse(_paths, _managed, _legacy, folders.LibraryDirectory, cancellationToken);
            if (admitted.Library is null) throw Denied(LibraryLifecycleCode.AccessUnknown);
            pin = new FileStream(admitted.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            RootIdentity databaseId = Win32RootIdentityResolver.ReadExactRegularFileIdentity(pin, admitted.DatabasePath);
            database.Dispose(); database = null;
            admitted.RequireLive(); cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_closing || _uncertain.Count != 0 || _closeFailures.Snapshot().Failures.Count != 0)
                    throw Denied(LibraryLifecycleCode.AccessUnknown);
                if (_scope is null)
                {
                    _session = admitted.Session; _dataIdentity = admitted.DataRoot.Identity;
                    _libraryIdentity = admitted.Library.Identity; _databaseIdentity = databaseId; _databasePath = admitted.DatabasePath;
                    _scope = new(admitted.Session.Kind == WriterOwnerKind.Managed ? SpaceIdentityState.Assigned : SpaceIdentityState.LegacyUnassigned,
                        admitted.Session.ManagedSpaceId ?? default, admitted.Session.ProcessEpoch);
                }
                else if (_session != admitted.Session || _dataIdentity != admitted.DataRoot.Identity
                    || _libraryIdentity != admitted.Library.Identity || _databaseIdentity != databaseId
                    || !StringComparer.OrdinalIgnoreCase.Equals(_databasePath, admitted.DatabasePath))
                    throw Denied(LibraryLifecycleCode.WrongScope);
                var grant = new Grant(this, admitted, pin, databaseId, _scope);
                _grants.Add(grant); admitted = null; pin = null;
                return grant;
            }
        }
        catch (Exception primary)
        {
            var cleanup = new List<Exception>();
            foreach (Pending pending in new[] { new Pending(pin, admitted), new Pending(null, database) })
                try { pending.Dispose(); }
                catch (Exception error) { lock (_sync) { _uncertain.Add(pending); _closeFailures.Record(pending, error); } cleanup.Add(error); }
            if (cleanup.Count != 0) throw new LibraryLifecycleServiceException(LibraryLifecycleCode.AccessUnknown,
                LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted, primary, cleanupFailures: cleanup);
            if (primary is OperationCanceledException or LibraryLifecycleServiceException) throw;
            throw Denied(LibraryLifecycleCode.AccessUnknown, primary);
        }
        finally { lock (_sync) { _acquiring--; SignalDrained(); } }
    }

    internal static void VerifyContext(MediaDesktopDbContext context, string databasePath)
    {
        string actual = context.Database.GetDbConnection().DataSource;
        if (!Path.IsPathFullyQualified(actual)
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(actual), Path.GetFullPath(databasePath)))
            throw Denied(LibraryLifecycleCode.WrongScope);
    }
    internal bool Owns(ILibraryLifecycleHostGrant grant)
    { lock (_sync) return grant is Grant actual && _grants.Contains(actual); }
    internal bool OwnsManagedBinding(IRootClaimLease lease, IDbContextFactory<MediaDesktopDbContext> contexts) =>
        _legacy is null && _managed is not null && ReferenceEquals(_managed, lease) && ReferenceEquals(_contexts, contexts);
    internal async Task<string> ReadAssetPathAsync(ILibraryLifecycleHostGrant grant, Guid assetId, CancellationToken token)
    {
        if (!Owns(grant) || assetId == Guid.Empty) throw Denied(LibraryLifecycleCode.WrongScope);
        grant.EnsureActive();
        await using MediaDesktopDbContext context = await _contexts.CreateDbContextAsync(token).ConfigureAwait(false);
        VerifyContext(context, grant.DatabasePath);
        var row = await context.MediaAssets.AsNoTracking().Where(row => row.Id == assetId)
            .Select(item => new { item.NormalizedRelativePath, item.LifecycleState }).SingleOrDefaultAsync(token).ConfigureAwait(false);
        grant.EnsureActive();
        if (row is null) throw Denied(LibraryLifecycleCode.NotFound);
        if (row.LifecycleState != LibraryLifecycleState.Active) throw Denied(LibraryLifecycleCode.AccessDenied);
        return !string.IsNullOrWhiteSpace(row.NormalizedRelativePath) ? row.NormalizedRelativePath : throw Denied(LibraryLifecycleCode.PathUnknown);
    }
    private static LibraryLifecycleServiceException Denied(string code, Exception? primary = null) => new(code,
        LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted,
        primary ?? new InvalidOperationException(code));
    private void Released(Grant grant) { lock (_sync) { _grants.Remove(grant); _closeFailures.Resolved(grant); SignalDrained(); } }
    private void CloseFailed(Grant grant, Exception failure)
    { lock (_sync) _closeFailures.Record(grant, failure); }
    private void SignalDrained() { if (_acquiring == 0 && _grants.Count == 0) _drained.TrySetResult(); }
    public async ValueTask DisposeAsync()
    {
        lock (_sync) _closing = true;
        _content.StopAccepting();
        while (true)
        {
            Task pending;
            LibraryLifecycleCloseFailureSnapshot state;
            lock (_sync) { pending = _drained.Task; state = _closeFailures.Snapshot(); }
            ThrowCloseFailures(state.Failures);
            // Only memory notifications race here. Actual DB/root resources
            // remain retained; no I/O task is abandoned to claim closure.
            await Task.WhenAny(pending, state.FailureObserved).ConfigureAwait(false);
            lock (_sync) state = _closeFailures.Snapshot();
            ThrowCloseFailures(state.Failures);
            if (pending.IsCompleted) { await pending.ConfigureAwait(false); return; }
        }
    }
    /// <summary>One explicit attempt on the same retained failed resources; no loop, new claim or forced release.</summary>
    public async ValueTask RetryUncertainCloseAsync(CancellationToken cancellationToken)
    {
        await _retryClose.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            LibraryLifecycleCloseFailureSnapshot state;
            lock (_sync) { _closing = true; state = _closeFailures.Snapshot(); }
            _content.StopAccepting();
            var failures = new List<Exception>();
            foreach (LibraryLifecycleCloseFailure failed in state.Failures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (failed.Resource is Grant grant) await grant.DisposeAsync().ConfigureAwait(false);
                    else if (failed.Resource is Pending pending)
                    {
                        pending.Dispose();
                        lock (_sync) { _uncertain.Remove(pending); _closeFailures.Resolved(pending); SignalDrained(); }
                    }
                }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count != 0) throw new LibraryLifecycleServiceException(LibraryLifecycleCode.AccessUnknown,
                LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted,
                failures[0], cleanupFailures: Array.AsReadOnly(failures.Skip(1).ToArray()));
        }
        finally { _retryClose.Release(); }
    }
    private static void ThrowCloseFailures(IReadOnlyList<LibraryLifecycleCloseFailure> failures)
    {
        if (failures.Count != 0) throw new LibraryLifecycleServiceException(LibraryLifecycleCode.AccessUnknown,
            LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted,
            failures[0].Failure, cleanupFailures: Array.AsReadOnly(failures.Skip(1).Select(item => item.Failure).ToArray()));
    }
    private static TaskCompletionSource Completed()
    { var value = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); value.SetResult(); return value; }

    private sealed class Pending(FileStream? pin, AdmittedAudioUse? admitted) : IDisposable
    {
        private FileStream? _pin = pin;
        private AdmittedAudioUse? _admitted = admitted;
        public void Dispose()
        {
            try
            {
                if (_pin is not null) { _pin.Dispose(); _pin = null; }
                if (_admitted is not null) { _admitted.Dispose(); _admitted = null; }
            }
            catch (Exception primary)
            {
                // Includes pin-close failing before admitted.Dispose was ever
                // reached. The same retained parent must observe its own fault.
                try { _admitted?.ReportCloseUncertain(primary); }
                catch (Exception notification) { throw new LibraryLifecycleServiceException(LibraryLifecycleCode.AccessUnknown,
                    LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted,
                    primary, cleanupFailures: [notification]); }
                throw;
            }
        }
    }
    private sealed class Grant : ILibraryLifecycleHostGrant
    {
        private readonly CurrentHostLibraryLifecycleGrantFactory _owner;
        private readonly AdmittedAudioUse _admitted;
        private readonly FileStream _pin;
        private readonly RootIdentity _databaseId;
        private readonly Pending _resources;
        private readonly object _sync = new();
        private bool _disposed;
        private int _mutations;
        public Grant(CurrentHostLibraryLifecycleGrantFactory owner, AdmittedAudioUse admitted, FileStream pin,
            RootIdentity databaseId, LibraryLifecycleHostScope scope)
        { _owner = owner; _admitted = admitted; _pin = pin; _databaseId = databaseId;
            _resources = new(pin, admitted); Scope = scope; }
        public LibraryLifecycleHostScope Scope { get; }
        public RootIdentitySnapshot DataRoot => _admitted.DataRoot;
        public RootIdentitySnapshot? LibraryRoot => _admitted.Library;
        public string DatabasePath => _admitted.DatabasePath;
        public void EnsureActive()
        {
            lock (_sync)
            {
                if (_disposed) throw Denied(LibraryLifecycleCode.AccessDenied);
                _admitted.RequireLive();
                if (Win32RootIdentityResolver.ReadExactRegularFileIdentity(_pin, DatabasePath) != _databaseId)
                    throw Denied(LibraryLifecycleCode.WrongScope);
            }
        }
        public ValueTask<LibraryLifecycleMutationUseResult> TryAcquireMutationAsync(Guid assetId, string normalizedRelativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                EnsureActive();
                return new(_owner._content.TryEnterMutation(this, assetId, normalizedRelativePath,
                    () => { lock (_sync) _mutations--; }, () => _mutations++));
            }
        }
        public ValueTask<LibraryLifecycleReassociationMutationUseResult>
            TryAcquireReassociationMutationAsync(
                Guid assetId,
                string normalizedSourceRelativePath,
                string normalizedTargetRelativePath,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                EnsureActive();
                return new(
                    _owner._content.TryEnterReassociationMutation(
                        this,
                        assetId,
                        normalizedSourceRelativePath,
                        normalizedTargetRelativePath,
                        () => { lock (_sync) _mutations--; },
                        () => _mutations++));
            }
        }
        public ValueTask DisposeAsync()
        {
            lock (_sync)
            {
                if (_disposed) return ValueTask.CompletedTask;
                if (_mutations != 0) throw Denied(LibraryLifecycleCode.ActiveWork);
                try { _resources.Dispose(); }
                catch (Exception error)
                {
                    _owner.CloseFailed(this, error); // Keep this exact grant/resources reachable for explicit retry.
                    try { _admitted.ReportCloseUncertain(error); }
                    catch (Exception notification) { throw new LibraryLifecycleServiceException(LibraryLifecycleCode.AccessUnknown,
                        LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted,
                        error, cleanupFailures: [notification]); }
                    throw;
                }
                _disposed = true; _owner.Released(this);
                return ValueTask.CompletedTask;
            }
        }
    }
}

internal sealed record LibraryLifecycleCloseFailure(object Resource, Exception Failure);
internal sealed record LibraryLifecycleCloseFailureSnapshot(IReadOnlyList<LibraryLifecycleCloseFailure> Failures, Task FailureObserved);

/// <summary>Memory notification only. Resolution is called only after the actual retained resource closes.</summary>
internal sealed class LibraryLifecycleCloseFailureState
{
    private readonly object _sync = new();
    private readonly Dictionary<object, Exception> _failed = new(ReferenceEqualityComparer.Instance);
    private TaskCompletionSource _observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Record(object actualResource, Exception failure)
    {
        lock (_sync) { _failed[actualResource] = failure; _observed.TrySetResult(); }
    }
    internal void Resolved(object actualResource)
    {
        lock (_sync)
        {
            _failed.Remove(actualResource);
            if (_failed.Count == 0 && _observed.Task.IsCompleted) _observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
    internal LibraryLifecycleCloseFailureSnapshot Snapshot()
    { lock (_sync) return new(Array.AsReadOnly(_failed.Select(item => new LibraryLifecycleCloseFailure(item.Key, item.Value)).ToArray()), _observed.Task); }
}
