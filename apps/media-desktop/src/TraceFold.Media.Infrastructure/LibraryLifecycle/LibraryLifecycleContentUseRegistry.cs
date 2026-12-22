using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.LibraryLifecycle;

public enum LibraryLifecycleContentProducer { ComicReader, Preview, Thumbnail, AudioPlayer, Ingest }
public sealed record LibraryLifecycleUseSnapshot(bool Known, IReadOnlyList<LibraryLifecycleBlocker> Blockers);

/// <summary>
/// One Host's real held asset/path resources. This is not the root grant and
/// its readiness registrations alone confer no filesystem or SQLite authority.
/// Every read retains the genuine parent grant; every mutation retains its own
/// per-asset/path exclusive entry until the SQL owner releases it.
/// </summary>
public sealed class LibraryLifecycleContentUseRegistry
{
    private readonly object _sync = new();
    private CurrentHostLibraryLifecycleGrantFactory? _factory;
    private readonly Dictionary<LibraryLifecycleContentProducer, ProducerRegistration> _producers = [];
    private readonly Dictionary<Guid, ContentUse> _readers = [];
    private readonly Dictionary<Guid, MutationUse> _mutations = [];
    private readonly Dictionary<Guid, ReassociationMutationUse>
        _reassociationMutations = [];
    private readonly LibraryLifecycleHeldKeyState _keys = new();
    private bool _closing;

    internal void BindFactory(CurrentHostLibraryLifecycleGrantFactory factory)
    {
        lock (_sync)
        {
            if (_factory is not null && !ReferenceEquals(_factory, factory)) throw Invalid(LibraryLifecycleCode.WrongScope);
            _factory = factory;
        }
    }

    public ProducerRegistration RegisterProducer(LibraryLifecycleContentProducer kind, object actualProducer)
    {
        ArgumentNullException.ThrowIfNull(actualProducer);
        if (!Enum.IsDefined(kind)) throw new ArgumentException(LibraryLifecycleCode.InvalidRequest);
        lock (_sync)
        {
            if (_closing || _producers.ContainsKey(kind)) throw Invalid(LibraryLifecycleCode.AccessUnknown);
            var registration = new ProducerRegistration(this, kind, actualProducer);
            _producers.Add(kind, registration);
            return registration;
        }
    }

    public LibraryLifecycleUseSnapshot Inspect(ILibraryLifecycleHostGrant grant, Guid assetId, string normalizedRelativePath)
    {
        RequireOwned(grant);
        string path = Key(normalizedRelativePath);
        lock (_sync)
        {
            bool known = !_closing && ProducersReady() && !_keys.HasUnknownRead;
            var blockers = _readers.Values.Where(use => Related(assetId, path, use.AssetId, use.PathKey))
                .Where(use => use.AssetId is not null || use.PathKey is not null)
                .Select(use => new LibraryLifecycleBlocker(use.Kind, use.Id, use.AssetId, use.NormalizedRelativePath)).ToArray();
            return new(known, Array.AsReadOnly(blockers));
        }
    }

    internal LibraryLifecycleMutationUseResult TryEnterMutation(ILibraryLifecycleHostGrant grant, Guid assetId,
        string normalizedRelativePath, Action released, Action retained)
    {
        RequireOwned(grant);
        if (assetId == Guid.Empty) throw new ArgumentException(LibraryLifecycleCode.InvalidRequest);
        string path = Key(normalizedRelativePath);
        lock (_sync)
        {
            if (_closing) return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.AccessUnknown);
            if (!ProducersReady() || _keys.HasUnknownRead)
                return Result(LibraryLifecycleStatus.Pending, LibraryLifecycleCode.BlockersUnknown);
            ContentUse[] blockers = _readers.Values.Where(use => Related(assetId, path, use.AssetId, use.PathKey)).ToArray();
            if (blockers.Length != 0) return new(LibraryLifecycleStatus.Blocked, null,
                Array.AsReadOnly(blockers.Select(use => new LibraryLifecycleIssue(LibraryLifecycleCode.ActiveWork,
                    new(use.Kind, use.Id, use.AssetId, use.NormalizedRelativePath))).ToArray()));
            if (_keys.MutationConflicts(assetId, path))
                return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ActiveWork);
            var mutation = new MutationUse(this, grant, Guid.NewGuid(), assetId, normalizedRelativePath, path, released);
            if (!_keys.TryMutation(mutation, assetId, path)) return Result(LibraryLifecycleStatus.Blocked, LibraryLifecycleCode.ActiveWork);
            _mutations.Add(mutation.Id, mutation);
            try { retained(); } catch { _mutations.Remove(mutation.Id); _keys.MutationClosed(mutation); throw; }
            return new(LibraryLifecycleStatus.Ready, mutation, Array.Empty<LibraryLifecycleIssue>());
        }
    }

    internal LibraryLifecycleReassociationMutationUseResult
        TryEnterReassociationMutation(
            ILibraryLifecycleHostGrant grant,
            Guid assetId,
            string normalizedSourceRelativePath,
            string normalizedTargetRelativePath,
            Action released,
            Action retained)
    {
        RequireOwned(grant);
        if (assetId == Guid.Empty)
            throw new ArgumentException(
                LibraryLifecycleCode.InvalidRequest);

        string source = Key(normalizedSourceRelativePath);
        string target = Key(normalizedTargetRelativePath);
        if (StringComparer.OrdinalIgnoreCase.Equals(
                source,
                target))
        {
            throw new ArgumentException(
                LibraryLifecycleCode.InvalidRequest);
        }

        lock (_sync)
        {
            if (_closing)
                return ReassociationResult(
                    LibraryLifecycleStatus.Pending,
                    LibraryLifecycleCode.AccessUnknown);
            if (!ProducersReady() || _keys.HasUnknownRead)
                return ReassociationResult(
                    LibraryLifecycleStatus.Pending,
                    LibraryLifecycleCode.BlockersUnknown);

            ContentUse[] blockers = _readers.Values
                .Where(use => RelatedAny(
                    assetId,
                    [source, target],
                    use.AssetId,
                    use.PathKey))
                .ToArray();
            if (blockers.Length != 0)
            {
                return new(
                    LibraryLifecycleStatus.Blocked,
                    null,
                    Array.AsReadOnly(blockers.Select(use =>
                        new LibraryLifecycleIssue(
                            LibraryLifecycleCode.ActiveWork,
                            new(
                                use.Kind,
                                use.Id,
                                use.AssetId,
                                use.NormalizedRelativePath)))
                        .ToArray()));
            }
            if (_keys.MutationConflicts(
                    assetId,
                    [source, target]))
            {
                return ReassociationResult(
                    LibraryLifecycleStatus.Blocked,
                    LibraryLifecycleCode.ActiveWork);
            }

            var mutation = new ReassociationMutationUse(
                this,
                grant,
                Guid.NewGuid(),
                assetId,
                normalizedSourceRelativePath,
                source,
                normalizedTargetRelativePath,
                target,
                released);
            if (!_keys.TryReassociationMutation(
                    mutation,
                    assetId,
                    [source, target]))
            {
                return ReassociationResult(
                    LibraryLifecycleStatus.Blocked,
                    LibraryLifecycleCode.ActiveWork);
            }
            _reassociationMutations.Add(mutation.Id, mutation);
            try
            {
                retained();
            }
            catch
            {
                _reassociationMutations.Remove(mutation.Id);
                _keys.MutationClosed(mutation);
                throw;
            }

            return new(
                LibraryLifecycleStatus.Ready,
                mutation,
                Array.Empty<LibraryLifecycleIssue>());
        }
    }

    private async ValueTask<ContentUse> RetainContent(ProducerRegistration producer, Guid? assetId, string? relativePath, CancellationToken token,
        bool resolveAssetPath = false)
    {
        token.ThrowIfCancellationRequested();
        if (assetId == Guid.Empty) throw new ArgumentException(LibraryLifecycleCode.InvalidRequest);
        string? path = relativePath is null ? null : Key(relativePath);
        CurrentHostLibraryLifecycleGrantFactory factory;
        lock (_sync)
        {
            RequireProducer(producer);
            factory = _factory ?? throw Invalid(LibraryLifecycleCode.AccessUnknown);
        }
        ILibraryLifecycleHostGrant grant = await factory.AcquireAsync(token).ConfigureAwait(false);
        ContentUse? retained = null;
        try
        {
            grant.EnsureActive();
            if (resolveAssetPath)
            {
                if (assetId is not Guid selectedAsset) throw new ArgumentException(LibraryLifecycleCode.InvalidRequest);
                relativePath = await factory.ReadAssetPathAsync(grant, selectedAsset, token).ConfigureAwait(false);
                path = Key(relativePath);
            }
            lock (_sync)
            {
                RequireProducer(producer);
                if (_keys.ReaderConflicts(assetId, path))
                    throw Invalid(LibraryLifecycleCode.ActiveWork);
                var result = new ContentUse(this, producer, grant, Guid.NewGuid(), assetId, relativePath, path);
                if (!_keys.TryRead(result, assetId, path)) throw Invalid(LibraryLifecycleCode.ActiveWork);
                _readers.Add(result.Id, result); producer.Retained();
                retained = result;
            }
            if (resolveAssetPath)
            {
                // A mutation may have completed between the initial DB lookup
                // and admission. The held reader now excludes a new mutation;
                // re-read inside that held interval before granting source use.
                string fresh = await factory.ReadAssetPathAsync(grant, assetId!.Value, token).ConfigureAwait(false);
                if (!StringComparer.OrdinalIgnoreCase.Equals(Key(fresh), path)) throw Invalid(LibraryLifecycleCode.PathChanged);
            }
            retained.EnsureActive();
            return retained;
        }
        catch (Exception primary)
        {
            try
            {
                if (retained is not null) await retained.DisposeAsync().ConfigureAwait(false);
                else await grant.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup) { throw new LibraryLifecycleServiceException(LibraryLifecycleCode.AccessUnknown,
                LibraryLifecyclePhase.Scope, Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted, primary, cleanupFailures: [cleanup]); }
            throw;
        }
    }

    private void RequireOwned(ILibraryLifecycleHostGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        CurrentHostLibraryLifecycleGrantFactory factory = _factory ?? throw Invalid(LibraryLifecycleCode.AccessUnknown);
        if (!factory.Owns(grant)) throw Invalid(LibraryLifecycleCode.WrongScope);
        grant.EnsureActive();
    }
    private void RequireProducer(ProducerRegistration producer)
    {
        if (_closing || producer.Closing || !_producers.TryGetValue(producer.ProducerKind, out var active) || !ReferenceEquals(active, producer))
            throw Invalid(LibraryLifecycleCode.AccessUnknown);
    }
    private bool ProducersReady() => Enum.GetValues<LibraryLifecycleContentProducer>().All(kind =>
        _producers.TryGetValue(kind, out var producer) && !producer.Closing);
    internal void StopAccepting() { lock (_sync) _closing = true; }
    private static bool Related(Guid assetId, string path, Guid? otherAsset, string? otherPath)
        => otherAsset == assetId || otherPath is not null && (StringComparer.OrdinalIgnoreCase.Equals(path, otherPath)
            || path.StartsWith(otherPath + "/", StringComparison.OrdinalIgnoreCase)
            || otherPath.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
    private static bool RelatedAny(
        Guid assetId,
        IReadOnlyList<string> paths,
        Guid? otherAsset,
        string? otherPath) =>
        otherAsset == assetId
        || otherPath is not null
        && paths.Any(path => StringComparer.OrdinalIgnoreCase.Equals(
                path,
                otherPath)
            || path.StartsWith(
                otherPath + "/",
                StringComparison.OrdinalIgnoreCase)
            || otherPath.StartsWith(
                path + "/",
                StringComparison.OrdinalIgnoreCase));
    private static string Key(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || System.IO.Path.IsPathRooted(path) || path.Contains(':')
            || path.Any(char.IsControl)) throw new ArgumentException(LibraryLifecycleCode.InvalidRequest);
        string normalized = path.Replace('\\', '/');
        if (normalized.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException(LibraryLifecycleCode.InvalidRequest);
        return normalized;
    }
    private static LibraryLifecycleMutationUseResult Result(LibraryLifecycleStatus status, string code)
        => new(status, null, [new(code)]);
    private static LibraryLifecycleReassociationMutationUseResult
        ReassociationResult(
            LibraryLifecycleStatus status,
            string code) =>
        new(status, null, [new(code)]);
    private static LibraryLifecycleServiceException Invalid(string code) => new(code, LibraryLifecyclePhase.Scope,
        Guid.Empty, LibraryLifecycleCommitKnowledge.NotAttempted, new InvalidOperationException(code));

    public sealed class ProducerRegistration : IAsyncDisposable
    {
        private readonly LibraryLifecycleContentUseRegistry _owner;
        // Keep the exact producer alive through all of its registered uses.
        private readonly object _actualProducer;
        private int _uses;
        private TaskCompletionSource _drained = Completed();
        internal ProducerRegistration(LibraryLifecycleContentUseRegistry owner, LibraryLifecycleContentProducer kind, object actualProducer)
        { _owner = owner; ProducerKind = kind; _actualProducer = actualProducer; }
        internal LibraryLifecycleContentProducer ProducerKind { get; }
        internal bool Closing { get; private set; }
        public ValueTask<ContentUse> AcquireAsync(Guid? assetId, string? normalizedRelativePath, CancellationToken token)
            => _owner.RetainContent(this, assetId, normalizedRelativePath, token);
        /// <summary>Asset identity is looked up in the same genuine Host's fixed DB; no caller path is accepted.</summary>
        public ValueTask<ContentUse> AcquireForAssetAsync(Guid assetId, CancellationToken token)
            => _owner.RetainContent(this, assetId, null, token, resolveAssetPath: true);
        internal void Retained() { if (_uses++ == 0) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        internal void Released() { if (--_uses == 0) _drained.TrySetResult(); }
        public async ValueTask DisposeAsync()
        {
            Task pending;
            lock (_owner._sync) { Closing = true; pending = _drained.Task; }
            await pending.ConfigureAwait(false);
            lock (_owner._sync)
                if (_owner._producers.TryGetValue(ProducerKind, out var actual) && ReferenceEquals(actual, this))
                    _owner._producers.Remove(ProducerKind);
            GC.KeepAlive(_actualProducer);
        }
        private static TaskCompletionSource Completed()
        { var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); tcs.SetResult(); return tcs; }
    }

    public sealed class ContentUse : ILibraryLifecycleReadUse
    {
        private readonly LibraryLifecycleContentUseRegistry _owner;
        private readonly ProducerRegistration _producer;
        private readonly ILibraryLifecycleHostGrant _grant;
        private readonly SemaphoreSlim _close = new(1, 1);
        private bool _disposed;
        internal ContentUse(LibraryLifecycleContentUseRegistry owner, ProducerRegistration producer, ILibraryLifecycleHostGrant grant,
            Guid id, Guid? assetId, string? relativePath, string? key)
        { _owner = owner; _producer = producer; _grant = grant; Id = id; AssetId = assetId; NormalizedRelativePath = relativePath; PathKey = key; }
        public Guid Id { get; }
        public LibraryLifecycleHostScope Scope => _grant.Scope;
        public TraceFold.Media.Application.Spaces.RootIdentitySnapshot DataRoot => _grant.DataRoot;
        public TraceFold.Media.Application.Spaces.RootIdentitySnapshot? LibraryRoot => _grant.LibraryRoot;
        public string DatabasePath => _grant.DatabasePath;
        public Guid? AssetId { get; }
        public string? NormalizedRelativePath { get; }
        internal string? PathKey { get; }
        internal LibraryLifecycleBlockerKind Kind => _producer.ProducerKind switch
        { LibraryLifecycleContentProducer.AudioPlayer => LibraryLifecycleBlockerKind.PlayerUse,
            LibraryLifecycleContentProducer.Ingest => LibraryLifecycleBlockerKind.Ingest, _ => LibraryLifecycleBlockerKind.ReaderUse };
        public void EnsureActive()
        {
            _grant.EnsureActive(); // Never acquire the parent grant lock under the registry lock.
            lock (_owner._sync)
                if (_disposed || !_owner._readers.TryGetValue(Id, out var actual) || !ReferenceEquals(actual, this))
                    throw Invalid(LibraryLifecycleCode.AccessDenied);
        }
        public async ValueTask DisposeAsync()
        {
            await _close.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                // Callers close the actual stream/player/ingest resource first.
                // If the root use close is unknown, retain this blocker too.
                await _grant.DisposeAsync().ConfigureAwait(false);
                lock (_owner._sync) { _owner._readers.Remove(Id); _owner._keys.ReadClosed(this); _producer.Released(); _disposed = true; }
            }
            finally { _close.Release(); }
        }
    }
    private sealed class MutationUse : ILibraryLifecycleMutationUse
    {
        private readonly LibraryLifecycleContentUseRegistry _owner;
        private readonly ILibraryLifecycleHostGrant _grant;
        private readonly Action _release;
        private int _disposed;
        internal MutationUse(LibraryLifecycleContentUseRegistry owner, ILibraryLifecycleHostGrant grant, Guid id,
            Guid assetId, string path, string key, Action release)
        { _owner = owner; _grant = grant; Id = id; Scope = grant.Scope; AssetId = assetId;
            NormalizedRelativePath = path; PathKey = key; _release = release; }
        internal Guid Id { get; }
        internal string PathKey { get; }
        public LibraryLifecycleHostScope Scope { get; }
        public Guid AssetId { get; }
        public string NormalizedRelativePath { get; }
        public void EnsureActive()
        {
            _grant.EnsureActive();
            lock (_owner._sync)
                if (Volatile.Read(ref _disposed) != 0 || !_owner._mutations.TryGetValue(Id, out var actual) || !ReferenceEquals(actual, this))
                    throw Invalid(LibraryLifecycleCode.AccessDenied);
        }
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lock (_owner._sync) { _owner._mutations.Remove(Id); _owner._keys.MutationClosed(this); }
                _release();
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReassociationMutationUse :
        ILibraryLifecycleReassociationMutationUse
    {
        private readonly LibraryLifecycleContentUseRegistry _owner;
        private readonly ILibraryLifecycleHostGrant _grant;
        private readonly Action _release;
        private int _disposed;

        internal ReassociationMutationUse(
            LibraryLifecycleContentUseRegistry owner,
            ILibraryLifecycleHostGrant grant,
            Guid id,
            Guid assetId,
            string sourcePath,
            string sourceKey,
            string targetPath,
            string targetKey,
            Action release)
        {
            _owner = owner;
            _grant = grant;
            _release = release;
            Id = id;
            Scope = grant.Scope;
            AssetId = assetId;
            NormalizedRelativePath = sourcePath;
            SourcePathKey = sourceKey;
            TargetNormalizedRelativePath = targetPath;
            TargetPathKey = targetKey;
        }

        internal Guid Id { get; }
        internal string SourcePathKey { get; }
        internal string TargetPathKey { get; }
        public LibraryLifecycleHostScope Scope { get; }
        public Guid AssetId { get; }
        public string NormalizedRelativePath { get; }
        public string TargetNormalizedRelativePath { get; }

        public void EnsureActive()
        {
            _grant.EnsureActive();
            lock (_owner._sync)
            {
                if (Volatile.Read(ref _disposed) != 0
                    || !_owner._reassociationMutations.TryGetValue(
                        Id,
                        out ReassociationMutationUse? actual)
                    || !ReferenceEquals(actual, this))
                {
                    throw Invalid(LibraryLifecycleCode.AccessDenied);
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lock (_owner._sync)
                {
                    _owner._reassociationMutations.Remove(Id);
                    _owner._keys.MutationClosed(this);
                }
                _release();
            }
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// Pure key state used under the registry's one short lock. Tags are the actual
/// held resource objects in production, not root authority. CloseUnknown means
/// no Closed call: the reservation remains. There is no second mutex here.
/// </summary>
internal sealed class LibraryLifecycleHeldKeyState
{
    private readonly Dictionary<object, (Guid? Asset, string? Path)> _reads = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, (Guid Asset, IReadOnlyList<string> Paths)> _writes = new(ReferenceEqualityComparer.Instance);
    internal bool HasUnknownRead => _reads.Values.Any(item => item.Asset is null && item.Path is null);
    internal bool ReaderConflicts(Guid? asset, string? path) => _writes.Values.Any(item =>
        asset is null && path is null || SameAny(item.Asset, item.Paths, asset, path));
    internal bool MutationConflicts(Guid asset, string path) =>
        MutationConflicts(asset, [path]);
    internal bool MutationConflicts(
        Guid asset,
        IReadOnlyList<string> paths) =>
        _writes.Values.Any(item => SameAny(
            item.Asset,
            item.Paths,
            asset,
            paths));
    internal bool TryRead(object actualResource, Guid? asset, string? path)
    {
        if (ReaderConflicts(asset, path)) return false;
        return _reads.TryAdd(actualResource, (asset, path));
    }
    internal bool TryMutation(object actualResource, Guid asset, string path)
    {
        if (HasUnknownRead
            || _reads.Values.Any(item => SameAny(
                asset,
                [path],
                item.Asset,
                item.Path))
            || MutationConflicts(asset, path))
            return false;
        return _writes.TryAdd(actualResource, (asset, [path]));
    }
    internal bool TryReassociationMutation(
        object actualResource,
        Guid asset,
        IReadOnlyList<string> paths)
    {
        if (HasUnknownRead
            || _reads.Values.Any(item => SameAny(
                asset,
                paths,
                item.Asset,
                item.Path))
            || MutationConflicts(asset, paths))
            return false;
        return _writes.TryAdd(actualResource, (asset, paths.ToArray()));
    }
    internal void ReadClosed(object actualResource) => _reads.Remove(actualResource);
    internal void MutationClosed(object actualResource) => _writes.Remove(actualResource);
    private static bool SameAny(
        Guid asset,
        IReadOnlyList<string> paths,
        Guid? otherAsset,
        string? otherPath) =>
        otherAsset == asset
        || otherPath is not null
        && paths.Any(path =>
            StringComparer.OrdinalIgnoreCase.Equals(
                path,
                otherPath)
            || path.StartsWith(
                otherPath + "/",
                StringComparison.OrdinalIgnoreCase)
            || otherPath.StartsWith(
                path + "/",
                StringComparison.OrdinalIgnoreCase));
    private static bool SameAny(
        Guid asset,
        IReadOnlyList<string> paths,
        Guid otherAsset,
        IReadOnlyList<string> otherPaths) =>
        asset == otherAsset
        || paths.Any(path => otherPaths.Any(otherPath =>
            StringComparer.OrdinalIgnoreCase.Equals(
                path,
                otherPath)
            || path.StartsWith(
                otherPath + "/",
                StringComparison.OrdinalIgnoreCase)
            || otherPath.StartsWith(
                path + "/",
                StringComparison.OrdinalIgnoreCase)));
}
