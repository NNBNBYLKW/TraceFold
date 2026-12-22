using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Import;

/// <summary>
/// One import's close chain. Unknown DB/IO closes stop before stage/session;
/// stage closes stop before session. This outer chain is never attached back to A.
/// </summary>
internal sealed class SoftwareImportResources : IAsyncDisposable
{
    private readonly SemaphoreSlim _close = new(1, 1);
    public SoftwareImportChildren Children { get; } = new();
    public ISoftwareImportPublicationSession? Session { get; set; }
    public SoftwareImportException? Failure { get; set; } // Outer facts, never attached back to A's Children.

    public void AttachStage(IAsyncDisposable stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        if (ReferenceEquals(stage, this) || ReferenceEquals(stage, Session)) throw new InvalidOperationException(SoftwareImportCode.StoreContract);
        Children.AttachStage(stage); // Own it before the private adapter can throw.
        (Session ?? throw new InvalidOperationException(SoftwareImportCode.StoreContract)).AttachStaging(stage, Children);
    }

    public bool IsSameStage(ISoftwareStagedPackage stage) => Children.IsSameStage(stage);

    public void RetainPrimary(Exception? primary) => Children.RetainPrimary(primary);
    public Task<T> RunAsync<T>(Func<Task<T>> action) => Children.RunAsync(action);

    public async ValueTask DisposeAsync()
    {
        await _close.WaitAsync();
        try
        {
            await Children.DisposeAsync();
            if (!Children.SoftwarePublicationCloseConfirmed) throw new InvalidOperationException(SoftwareImportCode.CleanupUnknown);
            if (Session is not null) { await Session.DisposeAsync(); Session = null; }
        }
        finally { _close.Release(); }
    }
}

/// <summary>Resources only. No session/use/service/outer-chain backreference is stored here.</summary>
internal sealed class SoftwareImportChildren : IAsyncDisposable, ISoftwarePublicationCloseAcknowledgement
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _close = new(1, 1);
    private readonly List<Task> _work = [];
    private readonly List<Child> _children = [];
    private Child? _stage;
    private bool _sealed;

    public bool SoftwarePublicationCloseConfirmed
    {
        get
        {
            lock (_sync) return _sealed && _work.All(task => task.IsCompleted)
                && _children.All(KnownClosed) && (_stage is null || KnownClosed(_stage));
        }
    }

    public Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            if (_sealed) throw new InvalidOperationException(SoftwareImportCode.RecoveryRequired);
            _work.Add(joined.Task); // Registered before invoking any DB/FS producer.
        }
        return ExecuteAsync();
        async Task<T> ExecuteAsync()
        {
            try { return await action(); }
            catch (Exception error) { RetainPrimary(error); throw; }
            finally { joined.TrySetResult(); } // Only after the actual await AND ownership handoff.
        }
    }

    public void AttachStage(IAsyncDisposable actualStage)
    {
        lock (_sync)
        {
            if (_stage is not null && !ReferenceEquals(_stage.Actual, actualStage)) throw new InvalidOperationException(SoftwareImportCode.StoreContract);
            if (_stage is null) _stage = new(actualStage);
        }
    }

    public bool IsSameStage(ISoftwareStagedPackage stage)
    { lock (_sync) return ReferenceEquals(_stage?.Actual, stage); }

    public void RetainPrimary(Exception? primary)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var retainedOwners = new List<IAsyncDisposable>();
        while (primary is not null && seen.Add(primary))
        {
            IAsyncDisposable? retained = primary switch
            {
                SoftwareImportException import => import.RetainedResource,
                SoftwareStagingException staging => staging.RetainedOperation,
                _ => null,
            };
            if (retained is not null && !ReferenceEquals(retained, this)
                && retained is not (SoftwareImportResources or ISoftwareImportPublicationSession or SoftwarePackageImportService))
                retainedOwners.Add(retained);
            // A cleanup OCE/aggregate is not a primary and must not change classification.
            primary = primary is SoftwareImportException or SoftwareStagingException ? primary.InnerException : null;
        }
        // Typed staging wrappers surround the DB primary. Register the inner
        // owner first; a retained actual stage always occupies the final slot.
        foreach (IAsyncDisposable retained in retainedOwners.AsEnumerable().Reverse())
        {
            lock (_sync)
            {
                if (ReferenceEquals(_stage?.Actual, retained) || _children.Any(child => ReferenceEquals(child.Actual, retained))) continue;
                if (retained is ISoftwareStagedPackage && _stage is null) _stage = new(retained);
                else _children.Add(new(retained));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _close.WaitAsync();
        try
        {
            Task[] work;
            lock (_sync) { _sealed = true; work = _work.ToArray(); }
            await Task.WhenAll(work); // Joins real producer returns + retained-owner transfer; no timeout abandon.
            Child[] children;
            Child? stage;
            lock (_sync) { children = _children.ToArray(); stage = _stage; }
            foreach (Child child in children) await CloseAsync(child);
            if (stage is not null) await CloseAsync(stage);
        }
        finally { _close.Release(); }
    }

    private static bool KnownClosed(Child child) => child.CloseAcknowledged
        && child.Actual is ISoftwarePublicationCloseAcknowledgement ack && ack.SoftwarePublicationCloseConfirmed;

    private async ValueTask CloseAsync(Child child)
    {
        try
        {
            if (KnownClosed(child)) return;
            await child.Actual.DisposeAsync();
            if (child.Actual is not ISoftwarePublicationCloseAcknowledgement ack || !ack.SoftwarePublicationCloseConfirmed)
                throw new InvalidOperationException("software.import.child_close_not_confirmed");
            child.CloseAcknowledged = true; // Actual per-child ack, never Dispose/empty-count alone.
        }
        catch (Exception error)
        {
            child.Failures.Add(error);
            throw new SoftwareImportException(SoftwareImportCode.CleanupUnknown, SoftwareImportPhase.Cleanup,
                SoftwareImportCommitKnowledge.Unknown, child.Failures[0], cleanupFailures: child.Failures.ToArray(),
                retainedResource: this);
        }
    }

    private sealed class Child(IAsyncDisposable actual)
    {
        public IAsyncDisposable Actual { get; } = actual;
        public bool CloseAcknowledged { get; set; }
        public List<Exception> Failures { get; } = [];
    }
}
