using System.Data.Common;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Source-only first gate for a current Host-managed space. The factory and
/// lease references are immutable constructor inputs. Acquisition retains only
/// the actual lifecycle resources; it grants no content or mutation use.
/// </summary>
internal sealed class AnalysisGrantPersistenceSpaceGate
    : IAnalysisGrantPersistenceSpaceGate
{
    private const string AccessDenied =
        "analysis.grant.space_access_denied";
    private const string AccessUnavailable =
        "analysis.grant.space_access_unavailable";
    private const string AccessInvalid =
        "analysis.grant.space_access_invalid";

    private readonly CurrentHostLibraryLifecycleGrantFactory _factory;
    private readonly IRootClaimLease _managedLease;
    private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;
    private readonly object _stateSync = new();
    private readonly List<UnresolvedResource> _unresolved = [];
    private bool _blocked;

    internal AnalysisGrantPersistenceSpaceGate(
        CurrentHostLibraryLifecycleGrantFactory factory,
        IRootClaimLease managedLease,
        IDbContextFactory<MediaDesktopDbContext> contexts)
    {
        _factory = factory
            ?? throw new ArgumentNullException(nameof(factory));
        _managedLease = managedLease
            ?? throw new ArgumentNullException(nameof(managedLease));
        _contexts = contexts
            ?? throw new ArgumentNullException(nameof(contexts));
    }

    public async ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
        SpaceId expectedSpaceId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsBlocked())
        {
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    "analysis.grant.space_unresolved");
        }

        ILibraryLifecycleHostGrant? grant = null;
        try
        {
            if (!expectedSpaceId.IsAssigned
                || !_factory.OwnsManagedBinding(
                    _managedLease,
                    _contexts)
                || !LeaseNamesExpectedSpace(expectedSpaceId))
            {
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unauthorized(
                        AccessDenied);
            }

            grant = await _factory
                .AcquireAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!_factory.Owns(grant))
            {
                Exception? cleanup =
                    await DisposeUnownedGrantAsync(grant)
                    .ConfigureAwait(false);
                grant = null;
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        cleanup is null ? AccessInvalid : AccessUnavailable);
            }

            grant.EnsureActive();
            if (!GrantMatchesLease(
                    grant,
                    expectedSpaceId,
                    out SpaceContext? context,
                    out string? databasePath))
            {
                Exception? cleanup =
                    await DisposeUnownedGrantAsync(grant)
                    .ConfigureAwait(false);
                grant = null;
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        cleanup is null ? AccessInvalid : AccessUnavailable);
            }

            RootIdentity databaseIdentity =
                ReadDatabaseIdentity(databasePath!);
            grant.EnsureActive();
            if (IsBlocked())
            {
                Exception? cleanup =
                    await DisposeUnownedGrantAsync(grant)
                    .ConfigureAwait(false);
                grant = null;
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        cleanup is null
                            ? "analysis.grant.space_unresolved"
                            : AccessUnavailable);
            }
            cancellationToken.ThrowIfCancellationRequested();

            var use =
                new RetainedManagedSpaceUse(
                    this,
                    _factory,
                    _managedLease,
                    _contexts,
                    grant,
                    context!,
                    databasePath!,
                    databaseIdentity);
            grant = null;
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Verified(use);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            Exception? cleanup =
                await DisposeUnownedGrantAsync(grant)
                    .ConfigureAwait(false);
            grant = null;
            if (cleanup is not null)
            {
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        AccessUnavailable);
            }
            throw;
        }
        catch (Exception)
        {
            Exception? cleanup =
                await DisposeUnownedGrantAsync(grant)
                .ConfigureAwait(false);
            grant = null;
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    cleanup is null
                        ? AccessUnavailable
                        : "analysis.grant.space_cleanup_unknown");
        }
    }

    private bool LeaseNamesExpectedSpace(SpaceId expectedSpaceId)
    {
        SpaceContext context = _managedLease.Context;
        RootClaimLeaseReference reference = _managedLease.Reference;
        return context.SpaceId == expectedSpaceId
            && context.Descriptor.SpaceId == expectedSpaceId
            && reference.SpaceId == expectedSpaceId
            && reference.RootIdentity == context.DataRoot.Identity;
    }

    private bool GrantMatchesLease(
        ILibraryLifecycleHostGrant grant,
        SpaceId expectedSpaceId,
        out SpaceContext? context,
        out string? databasePath)
    {
        context = null;
        databasePath = null;
        LibraryLifecycleHostScope? scope = grant.Scope;
        RootIdentitySnapshot dataRoot = grant.DataRoot;
        SpaceContext retained = _managedLease.Context;
        RootClaimLeaseReference reference = _managedLease.Reference;
        if (scope is null
            || scope.IdentityState != SpaceIdentityState.Assigned
            || scope.SpaceId != expectedSpaceId
            || scope.SessionEpoch != reference.ProcessEpoch
            || dataRoot is null
            || !dataRoot.AncestryVerified
            || !retained.DataRoot.AncestryVerified
            || dataRoot.Identity != retained.DataRoot.Identity
            || dataRoot.Identity != reference.RootIdentity
            || !string.Equals(
                dataRoot.CanonicalPath,
                retained.DataRoot.CanonicalPath,
                StringComparison.OrdinalIgnoreCase)
            || retained.Descriptor.SpaceId != expectedSpaceId)
        {
            return false;
        }

        string expectedDatabasePath = Path.Combine(
            dataRoot.CanonicalPath,
            SpaceDescriptorContract.DatabaseRelativePath);
        if (!Path.IsPathFullyQualified(grant.DatabasePath)
            || !PathEquals(
                grant.DatabasePath,
                expectedDatabasePath))
        {
            return false;
        }

        SpaceContext actualContext =
            ReadActualContext(dataRoot, retained);
        if (actualContext.Descriptor != retained.Descriptor
            || !string.Equals(
                actualContext.DescriptorSha256,
                retained.DescriptorSha256,
                StringComparison.Ordinal))
        {
            return false;
        }

        SpaceCreationIntent.RequireReady(actualContext);
        context = actualContext;
        databasePath = Path.GetFullPath(grant.DatabasePath);
        return true;
    }

    private static SpaceContext ReadActualContext(
        RootIdentitySnapshot dataRoot,
        SpaceContext retained)
    {
        byte[] descriptorBytes = SpaceRegistryFile.ReadFile(
            Path.Combine(
                dataRoot.CanonicalPath,
                SpaceDescriptorContract.RelativeFileName),
            SpaceDescriptorContract.MaximumByteLength);
        SpaceDescriptor descriptor =
            SpaceDescriptorCodec.Deserialize(descriptorBytes);
        string descriptorSha256 =
            SpaceDescriptorCodec.ComputeRawSha256(descriptorBytes);
        if (descriptor.SpaceId != retained.SpaceId)
        {
            throw new InvalidOperationException(
                "analysis.grant.space_descriptor_scope_changed");
        }
        return new SpaceContext(
            descriptor,
            dataRoot,
            descriptorSha256);
    }

    private static RootIdentity ReadDatabaseIdentity(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        return Win32RootIdentityResolver
            .ReadExactRegularFileIdentity(stream, path);
    }

    private async ValueTask<Exception?>
        DisposeUnownedGrantAsync(
            ILibraryLifecycleHostGrant? grant)
    {
        if (grant is null)
        {
            return null;
        }

        try
        {
            await grant.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            RetainUnresolved(grant, exception);
            return exception;
        }
    }

    private static bool PathEquals(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(first)),
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(second)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception)
            when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return false;
        }
    }

    private bool IsBlocked()
    {
        lock (_stateSync)
        {
            return _blocked;
        }
    }

    private void RetainUnresolved(
        object resource,
        Exception failure)
    {
        lock (_stateSync)
        {
            _blocked = true;
            if (!_unresolved.Any(item =>
                ReferenceEquals(item.Resource, resource)))
            {
                _unresolved.Add(new(resource, failure));
            }
        }
    }

    private sealed class RetainedManagedSpaceUse
        : IAnalysisGrantPersistenceSpaceUse
    {
        private readonly object _sync = new();
        private readonly AnalysisGrantPersistenceSpaceGate _gate;
        private readonly CurrentHostLibraryLifecycleGrantFactory _factory;
        private readonly IRootClaimLease _managedLease;
        private readonly IDbContextFactory<MediaDesktopDbContext> _contexts;
        private readonly ILibraryLifecycleHostGrant _grant;
        private readonly string _databasePath;
        private RetainedContextUse? _contextUse;
        private Task? _disposeTask;
        private TaskCompletionSource? _contextAcquisition;
        private Exception? _contextCloseFailure;
        private ContextAcquisitionState _contextState;
        private bool _contextDelivered;
        private bool _closeStarted;
        private bool _spaceClosed;

        private enum ContextAcquisitionState
        {
            None,
            Opening,
            Delivered,
            NoContextFailed,
            NoContextClosed,
            Unresolved
        }

        internal RetainedManagedSpaceUse(
            AnalysisGrantPersistenceSpaceGate gate,
            CurrentHostLibraryLifecycleGrantFactory factory,
            IRootClaimLease managedLease,
            IDbContextFactory<MediaDesktopDbContext> contexts,
            ILibraryLifecycleHostGrant grant,
            SpaceContext context,
            string databasePath,
            RootIdentity databaseIdentity)
        {
            _gate = gate;
            _factory = factory;
            _managedLease = managedLease;
            _contexts = contexts;
            _grant = grant;
            Context = context;
            _databasePath = databasePath;
            DatabaseIdentity = databaseIdentity;
        }

        public SpaceContext Context { get; }

        public RootIdentity DatabaseIdentity { get; }

        public IRootClaimLease ManagedLease => _managedLease;

        public async ValueTask<IAnalysisGrantPersistenceContextUse>
            OpenContextAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_closeStarted)
                {
                    throw new ObjectDisposedException(
                        nameof(IAnalysisGrantPersistenceSpaceUse));
                }
                if (_contextState != ContextAcquisitionState.None)
                {
                    throw new InvalidOperationException(
                        "analysis.grant.space_context_single_use");
                }
                _contextState = ContextAcquisitionState.Opening;
                _contextAcquisition = new(
                    TaskCreationOptions
                        .RunContinuationsAsynchronously);
            }

            MediaDesktopDbContext? context = null;
            RetainedContextUse? contextUse = null;
            try
            {
                RequireActive();
                context = await _contexts
                    .CreateDbContextAsync(cancellationToken)
                    .ConfigureAwait(false);
                contextUse = new RetainedContextUse(this, context);
                lock (_sync)
                {
                    _contextUse = contextUse;
                }
                context = null;
                lock (_sync)
                {
                    if (_closeStarted)
                    {
                        throw new ObjectDisposedException(
                            nameof(IAnalysisGrantPersistenceSpaceUse));
                    }
                }
                RequireActive();
                CurrentHostLibraryLifecycleGrantFactory.VerifyContext(
                    contextUse.Context,
                    _databasePath);
                SqliteConnection connection =
                    RequireBoundSqliteConnection(
                        contextUse.Context,
                        _databasePath);
                contextUse.BindConnection(connection);
                RequireActive();
                cancellationToken.ThrowIfCancellationRequested();
                contextUse.RequireIssuedBinding();
                RequireActive();
                cancellationToken.ThrowIfCancellationRequested();
                TaskCompletionSource? delivered = null;
                lock (_sync)
                {
                    if (_closeStarted)
                    {
                        throw new ObjectDisposedException(
                            nameof(IAnalysisGrantPersistenceSpaceUse));
                    }
                    _contextDelivered = true;
                    _contextState = ContextAcquisitionState.Delivered;
                    delivered = _contextAcquisition;
                }
                delivered?.TrySetResult();
                return contextUse;
            }
            catch (Exception primary)
            {
                var cleanup = new List<Exception>();
                if (contextUse is not null)
                {
                    try
                    {
                        await contextUse.DisposeAsync()
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        cleanup.Add(exception);
                    }
                }
                else if (context is not null)
                {
                    try
                    {
                        await context.DisposeAsync()
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        cleanup.Add(exception);
                    }
                }
                ContextAcquisitionState terminal =
                    cleanup.Count != 0
                        ? ContextAcquisitionState.Unresolved
                        : contextUse is null
                            ? ContextAcquisitionState.NoContextFailed
                            : ContextAcquisitionState.NoContextClosed;
                if (contextUse is null
                    && cleanup.Count != 0
                    && context is not null)
                {
                    _gate.RetainUnresolved(context, cleanup[0]);
                    _gate.RetainUnresolved(this, cleanup[0]);
                    lock (_sync)
                    {
                        _contextCloseFailure ??= cleanup[0];
                    }
                }
                CompleteContextAcquisition(terminal);
                if (cleanup.Count == 0)
                {
                    ExceptionDispatchInfo.Capture(primary).Throw();
                }
                throw new InvalidOperationException(
                    "analysis.grant.space_context_cleanup_unknown",
                    new AggregateException(
                        cleanup.Prepend(primary).ToArray()));
            }
        }

        private void CompleteContextAcquisition(
            ContextAcquisitionState terminal)
        {
            TaskCompletionSource? completion = null;
            lock (_sync)
            {
                if (_contextState
                    == ContextAcquisitionState.Opening)
                {
                    _contextState = terminal;
                    completion = _contextAcquisition;
                }
            }
            completion?.TrySetResult();
        }

        public async ValueTask DisposeAsync()
        {
            TaskCompletionSource? completion = null;
            Task task;
            lock (_sync)
            {
                if (_disposeTask is null)
                {
                    completion = new(
                        TaskCreationOptions
                            .RunContinuationsAsynchronously);
                    _disposeTask = completion.Task;
                    _closeStarted = true;
                }
                task = _disposeTask!;
            }
            if (completion is not null)
            {
                _ = CompleteSpaceDisposeAsync(completion);
            }
            await task.ConfigureAwait(false);
        }

        private void RequireActive()
        {
            lock (_sync)
            {
                if (_closeStarted
                    || _spaceClosed
                    || _contextCloseFailure is not null)
                {
                    throw new ObjectDisposedException(
                        nameof(IAnalysisGrantPersistenceSpaceUse));
                }
            }
            if (!_factory.OwnsManagedBinding(
                    _managedLease,
                    _contexts)
                || !_factory.Owns(_grant))
            {
                throw new InvalidOperationException(
                    "analysis.grant.space_binding_changed");
            }
            _grant.EnsureActive();
        }

        private async Task CompleteSpaceDisposeAsync(
            TaskCompletionSource completion)
        {
            try
            {
                Task? acquisition;
                lock (_sync)
                {
                    acquisition =
                        _contextState
                            == ContextAcquisitionState.Opening
                            ? _contextAcquisition?.Task
                            : null;
                }
                if (acquisition is not null)
                {
                    await acquisition.ConfigureAwait(false);
                }

                RetainedContextUse? contextUse;
                Exception? contextFailure;
                bool contextDelivered;
                ContextAcquisitionState contextState;
                lock (_sync)
                {
                    contextUse = _contextUse;
                    contextFailure = _contextCloseFailure;
                    contextDelivered = _contextDelivered;
                    contextState = _contextState;
                }
                if (contextState == ContextAcquisitionState.Unresolved
                    && contextFailure is null)
                {
                    contextFailure = new InvalidOperationException(
                        "analysis.grant.space_context_close_unknown");
                }
                if (contextFailure is null
                    && contextUse?.CloseTask is
                        { IsFaulted: true } closeTask)
                {
                    contextFailure =
                        closeTask.Exception?.GetBaseException()
                        ?? new InvalidOperationException(
                            "analysis.grant.space_context_close_unknown");
                }
                if (contextFailure is null
                    && contextUse is not null
                    && !contextUse.IsClosed)
                {
                    if (!contextDelivered)
                    {
                        throw new InvalidOperationException(
                            "analysis.grant.space_context_close_unknown");
                    }
                    Task? sharedCloseTask =
                        contextUse.CloseTask
                        ?? throw new InvalidOperationException(
                            "analysis.grant.space_context_close_order_invalid");
                    try
                    {
                        await sharedCloseTask
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        contextFailure = exception;
                    }
                }
                if (contextFailure is not null)
                {
                    RetainUnresolved(contextFailure);
                    throw contextFailure;
                }

                await _grant.DisposeAsync().ConfigureAwait(false);
                lock (_sync)
                {
                    _spaceClosed = true;
                }
                completion.SetResult();
            }
            catch (Exception exception)
            {
                RetainUnresolved(exception);
                completion.SetException(exception);
            }
        }

        internal void RequireContextCloseAllowed(
            RetainedContextUse contextUse)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_contextUse, contextUse)
                    || _contextCloseFailure is not null)
                {
                    throw new InvalidOperationException(
                        "analysis.grant.space_context_close_order_invalid");
                }
            }
        }

        internal void ContextClosed(RetainedContextUse contextUse)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_contextUse, contextUse))
                {
                    throw new InvalidOperationException(
                        "analysis.grant.space_context_binding_changed");
                }
            }
        }

        internal void ContextCloseUnknown(
            RetainedContextUse contextUse,
            Exception failure)
        {
            bool retain = false;
            lock (_sync)
            {
                if (ReferenceEquals(_contextUse, contextUse))
                {
                    _contextCloseFailure ??= failure;
                    retain = true;
                }
            }
            if (retain)
            {
                RetainUnresolved(_contextCloseFailure ?? failure);
            }
        }

        private void RetainUnresolved(Exception failure)
        {
            _gate.RetainUnresolved(this, failure);
        }

        private static SqliteConnection RequireBoundSqliteConnection(
            MediaDesktopDbContext context,
            string expectedDatabasePath)
        {
            DbConnection connection =
                context.Database.GetDbConnection();
            if (connection is not SqliteConnection sqlite)
            {
                throw new InvalidOperationException(
                    "analysis.grant.space_sqlite_connection_required");
            }

            string connectionString = sqlite.ConnectionString
                ?? throw new InvalidOperationException(
                    "analysis.grant.space_connection_string_unknown");
            var parsed = new SqliteConnectionStringBuilder(
                connectionString);
            if (parsed.Mode != SqliteOpenMode.ReadWrite
                || parsed.Pooling
                || !PathEquals(
                    parsed.DataSource ?? string.Empty,
                    expectedDatabasePath)
                || !PathEquals(
                    sqlite.DataSource ?? string.Empty,
                    expectedDatabasePath))
            {
                throw new InvalidOperationException(
                    "analysis.grant.space_database_binding_invalid");
            }
            return sqlite;
        }
    }

    private sealed class RetainedContextUse
        : IAnalysisGrantPersistenceContextUse
    {
        private readonly object _sync = new();
        private readonly RetainedManagedSpaceUse _spaceUse;
        private readonly MediaDesktopDbContext _context;
        private SqliteConnection? _connection;
        private Task? _disposeTask;
        private bool _closeStarted;
        private bool _closed;

        internal RetainedContextUse(
            RetainedManagedSpaceUse spaceUse,
            MediaDesktopDbContext context)
        {
            _spaceUse = spaceUse;
            _context = context
                ?? throw new ArgumentNullException(nameof(context));
        }

        public MediaDesktopDbContext Context => _context;

        internal Task? CloseTask
        {
            get
            {
                lock (_sync)
                {
                    return _disposeTask;
                }
            }
        }

        internal bool IsClosed
        {
            get
            {
                lock (_sync)
                {
                    return _closed;
                }
            }
        }

        internal void BindConnection(SqliteConnection connection)
        {
            ArgumentNullException.ThrowIfNull(connection);
            lock (_sync)
            {
                if (_closeStarted
                    || _connection is not null)
                {
                    throw new InvalidOperationException(
                        "analysis.grant.space_context_binding_changed");
                }
                _connection = connection;
            }
        }

        internal void RequireIssuedBinding()
        {
            lock (_sync)
            {
                if (_closeStarted
                    || _connection is null
                    || !ReferenceEquals(
                        _context.Database.GetDbConnection(),
                        _connection))
                {
                    throw new InvalidOperationException(
                        "analysis.grant.space_context_binding_changed");
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            TaskCompletionSource? completion = null;
            Task task;
            lock (_sync)
            {
                if (_disposeTask is null)
                {
                    completion = new(
                        TaskCreationOptions
                            .RunContinuationsAsynchronously);
                    _disposeTask = completion.Task;
                    _closeStarted = true;
                }
                task = _disposeTask!;
            }
            if (completion is not null)
            {
                _ = CompleteDisposeAsync(completion);
            }
            await task.ConfigureAwait(false);
        }

        private async Task CompleteDisposeAsync(
            TaskCompletionSource completion)
        {
            try
            {
                _spaceUse.RequireContextCloseAllowed(this);
                await _context.DisposeAsync().ConfigureAwait(false);
                lock (_sync)
                {
                    _closed = true;
                }
                _spaceUse.ContextClosed(this);
                completion.SetResult();
            }
            catch (Exception exception)
            {
                _spaceUse.ContextCloseUnknown(this, exception);
                completion.SetException(exception);
            }
        }
    }

    private sealed record UnresolvedResource(
        object Resource,
        Exception Failure);
}
