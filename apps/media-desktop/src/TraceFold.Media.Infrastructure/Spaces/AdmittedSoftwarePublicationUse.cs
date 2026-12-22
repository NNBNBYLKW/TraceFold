using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

internal sealed record SoftwarePublicationRole(RootIdentitySnapshot DataRoot, RootIdentitySnapshot SoftwareRoot);

/// <summary>Observation of this use's exclusively created container, not a detached write grant.</summary>
internal sealed record SoftwarePublicationTarget(Guid PublicationId, RootIdentitySnapshot ContainerRoot, string PayloadPath);

internal sealed record SoftwarePublicationSource(Guid OperationId, RootIdentitySnapshot Root);
internal sealed record SoftwarePublicationVerifiedPayload(Guid PublicationId, Guid SourceOperationId,
    RootIdentitySnapshot PayloadRoot, string RelativePayloadPath);

/// <summary>Bound observations valid only during the real use's running callback; not a detached permission.</summary>
internal sealed class SoftwarePublicationWindow(SoftwarePublicationTarget target, Guid sourceOperationId,
    string sourcePayloadPath, RootIdentity payloadIdentity, Action<CancellationToken> requireLive)
{
    private volatile bool _closed;
    private Action<CancellationToken> _requireLive = requireLive;
    internal SoftwarePublicationTarget Target { get; } = target;
    internal Guid SourceOperationId { get; } = sourceOperationId;
    internal string SourcePayloadPath { get; } = sourcePayloadPath;
    internal RootIdentity PayloadIdentity { get; } = payloadIdentity;
    internal SoftwarePublicationVerifiedPayload? VerifiedPayload { get; private set; }
    internal void RequireLive(CancellationToken token)
    {
        if (_closed) throw new ObjectDisposedException(nameof(SoftwarePublicationWindow));
        _requireLive(token);
    }
    internal void MarkVerified(SoftwarePublicationVerifiedPayload actual, Action<CancellationToken> requireAfterMove)
    {
        if (_closed || VerifiedPayload is not null) throw new InvalidOperationException("software.publication.window_phase");
        VerifiedPayload = actual; _requireLive = requireAfterMove;
    }
    internal void Close() => _closed = true;
}

/// <summary>
/// Minted only by the coordinator's actual private managed parent. No constructor
/// IO. It creates a fresh container and guards the Software producer's move
/// window; it does not perform the move or adopt an existing package. Retain
/// until the actual producer chain has closed.
/// </summary>
internal sealed class AdmittedSoftwarePublicationUse : IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly ISpaceRootIdentityResolver _resolver;
    private readonly Func<RootIdentity?, List<IRootIdentityHandle>, Action<IDisposable, Exception>, CancellationToken, SoftwarePublicationRole> _capture;
    private readonly Func<IManagedSpaceOperation, Action<IDisposable, Exception>, CancellationToken, SoftwarePublicationSource> _source;
    private readonly Action _release;
    private readonly Action<Exception> _closeUncertain;
    private readonly List<IRootIdentityHandle> _guards = [];
    private readonly List<string> _knownPaths = [];
    private readonly Dictionary<IRootIdentityHandle, Exception> _unknownGuards = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IDisposable, Exception> _unknownValidationResources = new(ReferenceEqualityComparer.Instance);
    private readonly List<Exception> _closeHistory = [];
    private SoftwarePublicationRole? _role;
    private SoftwarePublicationTarget? _target;
    private IAsyncDisposable? _resources;
    private Exception? _resourceCloseFailure;
    private Task? _closeTask;
    private bool _createAttempted;
    private volatile bool _closing;
    private volatile bool _closeFailed;
    private volatile bool _released;

    internal AdmittedSoftwarePublicationUse(Guid publicationId, WriterSessionReference session,
        ISpaceRootIdentityResolver resolver,
        Func<RootIdentity?, List<IRootIdentityHandle>, Action<IDisposable, Exception>, CancellationToken, SoftwarePublicationRole> capture,
        Func<IManagedSpaceOperation, Action<IDisposable, Exception>, CancellationToken, SoftwarePublicationSource> source,
        Action release, Action<Exception> closeUncertain)
    {
        PublicationId = publicationId; Session = session; _resolver = resolver;
        _capture = capture; _source = source; _release = release; _closeUncertain = closeUncertain;
    }

    internal Guid PublicationId { get; }
    internal WriterSessionReference Session { get; }
    internal RootIdentitySnapshot DataRoot => Role.DataRoot;
    internal RootIdentitySnapshot SoftwareRoot => Role.SoftwareRoot;
    internal bool CloseFailed => _closeFailed;
    internal IReadOnlyList<Exception> CloseFailureHistory
    { get { lock (_closeHistory) return Array.AsReadOnly(_closeHistory.ToArray()); } }
    internal IReadOnlyList<string> KnownCreatedPaths => Array.AsReadOnly(_knownPaths.ToArray());
    private SoftwarePublicationRole Role => _role ?? throw Denied("not_initialized");

    internal void Initialize(CancellationToken token)
    {
        if (_role is not null || _released) throw Denied("already_initialized");
        try { _role = _capture(null, _guards, RetainValidationFailure, token); }
        catch (Exception primary) { if (_closeFailed) RememberFailure(primary); throw; }
    }

    internal void RequireLive(CancellationToken token)
    {
        _serial.Wait(token);
        try { RequireNewCall(); VerifyRole(token); }
        finally { _serial.Release(); }
    }

    internal SoftwarePublicationSource RequireSourceOperation(IManagedSpaceOperation sourceOperation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(sourceOperation);
        _serial.Wait(token);
        try { RequireNewCall(); VerifyRole(token); return CaptureSource(sourceOperation, token); }
        finally { _serial.Release(); }
    }

    private SoftwarePublicationSource CaptureSource(IManagedSpaceOperation operation, CancellationToken token)
    {
        try { return _source(operation, RetainValidationFailure, token); }
        catch (Exception primary) { if (_closeFailed) RememberFailure(primary); throw; }
    }

    internal SoftwarePublicationTarget CreateFreshContainer(CancellationToken token)
    {
        _serial.Wait(token);
        try
        {
            RequireNewCall(); VerifyRole(token);
            if (_target is not null) { VerifyContainer(_target.ContainerRoot, token); return _target; }
            if (_createAttempted) throw Denied("container_creation_unconfirmed");
            _createAttempted = true;
            string leaf = ".tracefold-software-publication-" + PublicationId.ToString("N");
            OwnedSpaceDirectory.RequireLeaf(leaf);
            string path = Path.Combine(SoftwareRoot.CanonicalPath, leaf);
            if (!OwnedSpaceDirectory.TryCreate(path, _knownPaths)) throw Denied("target_exists");
            IRootIdentityHandle created = _resolver.Resolve(path);
            _guards.Add(created); // Retain even if subsequent validation/close is unknown.
            RootIdentitySnapshot snapshot = created.Snapshot;
            VerifyContainer(snapshot, token);
            _target = new(PublicationId, snapshot, Path.Combine(snapshot.CanonicalPath, "payload"));
            return _target;
        }
        finally { _serial.Release(); }
    }

    /// <summary>The producer supplies its actual owned IO/DB/cleanup chain before using this capability for IO.</summary>
    internal void AttachOwnedResources(IAsyncDisposable actualResources, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actualResources);
        if (ReferenceEquals(actualResources, this) || actualResources is IRootClaimLease)
            throw new ArgumentException("software.publication.resource_cycle_or_borrowed_parent");
        _serial.Wait(token);
        try
        {
            RequireNewCall(); VerifyRole(token);
            if (_resources is not null && !ReferenceEquals(_resources, actualResources)) throw Denied("resources_already_bound");
            _resources = actualResources;
        }
        finally { _serial.Release(); }
    }

    /// <summary>
    /// The Software producer holds its staging close gate across this callback,
    /// and performs only a same-volume, non-replacing move to Target.PayloadPath.
    /// Its actual IO/DB/cleanup chain must already be attached. No registry lock
    /// or parent lock is held across the callback's awaits.
    /// </summary>
    internal ValueTask<TResult> RunVerifiedPublicationAsync<TResult>(IManagedSpaceOperation sourceOperation,
        RootIdentity expectedPayloadIdentity, Func<SoftwarePublicationWindow, CancellationToken, Task<TResult>> publish,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(publish);
        TResult moved = default!;
        return RunVerifiedPublicationAndCommitAsync(sourceOperation, expectedPayloadIdentity,
            async (window, cancellation) => { moved = await publish(window, cancellation).ConfigureAwait(false); },
            (_, _) => Task.FromResult(moved), token);
    }

    /// <summary>Move callback must not commit business success. Only commitAfterVerified runs after all physical postchecks.</summary>
    internal async ValueTask<TResult> RunVerifiedPublicationAndCommitAsync<TResult>(IManagedSpaceOperation sourceOperation,
        RootIdentity expectedPayloadIdentity, Func<SoftwarePublicationWindow, CancellationToken, Task> publish,
        Func<SoftwarePublicationWindow, CancellationToken, Task<TResult>> commitAfterVerified, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(sourceOperation);
        ArgumentNullException.ThrowIfNull(expectedPayloadIdentity);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(commitAfterVerified);
        await _serial.WaitAsync(token).ConfigureAwait(false);
        SoftwarePublicationWindow? window = null;
        try
        {
            RequireNewCall(); VerifyRole(token);
            if (_resources is null || _target is null) throw Denied("owned_chain_and_container_required");
            SoftwarePublicationSource source = CaptureSource(sourceOperation, token);
            string payload = Path.Combine(source.Root.CanonicalPath, "payload");
            VerifyContainer(_target.ContainerRoot, token);
            ValidatePayload(payload, expectedPayloadIdentity, source.Root.Identity, token);
            if (expectedPayloadIdentity.VolumeSerialNumber != _target.ContainerRoot.Identity.VolumeSerialNumber)
                throw Denied("cross_volume");
            RequireAbsent(_target.PayloadPath);
            window = new(_target, source.OperationId, payload, expectedPayloadIdentity, cancellation =>
            {
                if (_closeFailed || _released) throw Denied("validation_close_unknown");
                VerifyRole(cancellation);
                SoftwarePublicationSource live = CaptureSource(sourceOperation, cancellation);
                if (live.OperationId != source.OperationId || live.Root.Identity != source.Root.Identity)
                    throw Denied("source_binding_changed");
                ValidatePayload(payload, expectedPayloadIdentity, live.Root.Identity, cancellation);
                VerifyContainer(_target.ContainerRoot, cancellation);
                RequireAbsent(_target.PayloadPath);
            });
            // Payload probes have closed before the callback can rename it.
            // The genuine parent pin, source operation and target parent remain.
            await publish(window, token).ConfigureAwait(false);
            SoftwarePublicationVerifiedPayload verified = VerifyPublishedState(sourceOperation, source, payload,
                expectedPayloadIdentity, token);
            window.MarkVerified(verified, cancellation =>
                _ = VerifyPublishedState(sourceOperation, source, payload, expectedPayloadIdentity, cancellation));
            return await commitAfterVerified(window, token).ConfigureAwait(false);
        }
        finally { window?.Close(); _serial.Release(); }
    }

    private SoftwarePublicationVerifiedPayload VerifyPublishedState(IManagedSpaceOperation sourceOperation,
        SoftwarePublicationSource original, string sourcePayloadPath, RootIdentity expectedPayloadIdentity, CancellationToken token)
    {
        if (_closeFailed || _target is null) throw Denied("validation_close_unknown");
        VerifyRole(token);
        SoftwarePublicationSource after = CaptureSource(sourceOperation, token);
        if (after.OperationId != original.OperationId || after.Root.Identity != original.Root.Identity)
            throw Denied("source_binding_changed");
        VerifyContainer(_target.ContainerRoot, token);
        RootIdentitySnapshot actual = ValidatePayload(_target.PayloadPath, expectedPayloadIdentity, _target.ContainerRoot.Identity, token);
        RequireAbsent(sourcePayloadPath);
        string relative = Path.GetRelativePath(DataRoot.CanonicalPath, actual.CanonicalPath).Replace('\\', '/');
        string expected = SpaceDescriptorContract.SoftwareDirectory + "/.tracefold-software-publication-"
            + PublicationId.ToString("N") + "/payload";
        if (!StringComparer.OrdinalIgnoreCase.Equals(relative, expected)) throw Denied("target_relative_path_changed");
        return new(PublicationId, after.OperationId, actual, relative);
    }

    private RootIdentitySnapshot ValidatePayload(string path, RootIdentity expected, RootIdentity expectedParent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var temporary = new List<IRootIdentityHandle>();
        RootIdentitySnapshot? actual = null;
        Exception? primary = null;
        try
        {
            IRootIdentityHandle payload = _resolver.Resolve(path); temporary.Add(payload);
            IRootIdentityHandle parent = _resolver.Resolve(Path.GetDirectoryName(payload.Snapshot.CanonicalPath)!); temporary.Add(parent);
            if (!payload.Snapshot.AncestryVerified || payload.Snapshot.Identity != expected
                || !parent.Snapshot.AncestryVerified || parent.Snapshot.Identity != expectedParent
                || !payload.Snapshot.AncestorIdentities.Contains(expectedParent)
                || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(payload.Snapshot.CanonicalPath), "payload"))
                throw Denied("payload_identity_changed");
            actual = payload.Snapshot;
        }
        catch (Exception error) { primary = error; }
        CloseTemporary(temporary, primary);
        return actual ?? throw Denied("payload_identity_unknown");
    }

    private static void RequireAbsent(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw Denied("payload_target_exists_or_source_remains");
    }

    private void RequireNewCall()
    {
        if (_closing || _released || _closeFailed) throw Denied("closing_or_uncertain");
    }

    private void VerifyRole(CancellationToken token)
    {
        var temporary = new List<IRootIdentityHandle>();
        Exception? primary = null;
        try { _ = _capture(Role.SoftwareRoot.Identity, temporary, RetainValidationFailure, token); }
        catch (Exception error) { primary = error; }
        CloseTemporary(temporary, primary);
    }

    private void VerifyContainer(RootIdentitySnapshot expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var temporary = new List<IRootIdentityHandle>();
        Exception? primary = null;
        try
        {
            IRootIdentityHandle current = _resolver.Resolve(expected.CanonicalPath); temporary.Add(current);
            IRootIdentityHandle parent = _resolver.Resolve(Path.GetDirectoryName(current.Snapshot.CanonicalPath)!); temporary.Add(parent);
            if (!current.Snapshot.AncestryVerified || current.Snapshot.Identity != expected.Identity
                || !current.Snapshot.AncestorIdentities.Contains(SoftwareRoot.Identity)
                || !parent.Snapshot.AncestryVerified || parent.Snapshot.Identity != SoftwareRoot.Identity
                || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(current.Snapshot.CanonicalPath),
                    ".tracefold-software-publication-" + PublicationId.ToString("N")))
                throw Denied("container_identity_changed");
        }
        catch (Exception error) { primary = error; }
        CloseTemporary(temporary, primary);
    }

    private void CloseTemporary(List<IRootIdentityHandle> handles, Exception? primary)
    {
        var cleanup = new List<Exception>();
        for (int i = handles.Count - 1; i >= 0; i--)
        {
            try
            {
                handles[i].Dispose();
                if (handles[i] is ISoftwarePublicationCloseAcknowledgement)
                    RequireCloseAcknowledgement(handles[i], Denied("validation_guard_close_unconfirmed"));
            }
            catch (Exception error)
            {
                _guards.Add(handles[i]); _unknownGuards.TryAdd(handles[i], error);
                RememberFailure(error); cleanup.Add(error);
            }
        }
        if (cleanup.Count != 0)
        {
            var failure = new SpacesFailureAggregateException(new SpacesFailureFacts(primary, cleanup,
                SpacesFailurePhase.Unknown, "software.publication.validation_close_unknown"));
            SignalCloseFailure(failure); throw failure;
        }
        if (primary is not null)
        {
            if (_closeFailed) RememberFailure(primary);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        }
    }

    internal void CloseFailedInitialization()
    {
        _closing = true;
        try { CloseGuards(); _release(); _released = true; }
        catch (Exception error) { SignalCloseFailure(error); throw; }
    }

    public ValueTask DisposeAsync() => BeginCloseAsync(retry: false, CancellationToken.None);

    internal ValueTask RetryCloseAsync(CancellationToken token) => BeginCloseAsync(retry: true, token);

    private async ValueTask BeginCloseAsync(bool retry, CancellationToken token)
    {
        _closing = true;
        await _serial.WaitAsync(token).ConfigureAwait(false);
        Task close;
        TaskCompletionSource? start = null;
        try
        {
            if (_released) return;
            if (_closeTask is null || retry && _closeTask.IsCompleted)
            {
                start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _closeTask = start.Task;
            }
            close = _closeTask ?? throw Denied("close_task_missing");
        }
        finally { _serial.Release(); }
        // Do not call the producer while holding _serial: the staged producer
        // may hold its own gate while trying to enter this use and be sealed out.
        if (start is not null) await CompleteCloseAsync(start).ConfigureAwait(false);
        await close.ConfigureAwait(false);
    }

    private async Task CompleteCloseAsync(TaskCompletionSource completion)
    {
        try
        {
            if (_resources is not null)
            {
                if (_resourceCloseFailure is not null)
                    RequireCloseAcknowledgement(_resources, _resourceCloseFailure);
                else
                {
                    try
                    {
                        await _resources.DisposeAsync().ConfigureAwait(false);
                        if (_resources is ISoftwarePublicationCloseAcknowledgement)
                            RequireCloseAcknowledgement(_resources, Denied("resources_close_unconfirmed"));
                    }
                    catch (Exception error) { _resourceCloseFailure = error; RememberFailure(error); throw; }
                }
                _resources = null;
            }
            CloseGuards();
            _release(); _released = true; _closeFailed = false;
            completion.TrySetResult();
        }
        catch (Exception primary)
        {
            Exception failure = primary;
            try { SignalCloseFailure(primary); }
            catch (Exception notification) { failure = notification; }
            completion.TrySetException(failure);
        }
    }

    private void CloseGuards()
    {
        var failures = new List<Exception>();
        foreach (var failed in _unknownValidationResources.ToArray())
        {
            try { RequireCloseAcknowledgement(failed.Key, failed.Value); _unknownValidationResources.Remove(failed.Key); }
            catch (Exception error) { RememberFailure(error); failures.Add(error); }
        }
        for (int i = _guards.Count - 1; i >= 0; i--)
        {
            IRootIdentityHandle guard = _guards[i];
            try
            {
                if (_unknownGuards.TryGetValue(guard, out Exception? original))
                    RequireCloseAcknowledgement(guard, original);
                else
                {
                    guard.Dispose();
                    if (guard is ISoftwarePublicationCloseAcknowledgement)
                        RequireCloseAcknowledgement(guard, Denied("guard_close_unconfirmed"));
                }
                _guards.RemoveAt(i);
                _unknownGuards.Remove(guard);
            }
            catch (Exception error)
            {
                _unknownGuards.TryAdd(guard, error); RememberFailure(error); failures.Add(error);
            }
        }
        if (failures.Count != 0) throw new SpacesFailureAggregateException(new SpacesFailureFacts(null,
            failures, SpacesFailurePhase.Unknown, "software.publication.guard_close_unknown"));
    }

    private void RetainValidationFailure(IDisposable actualResource, Exception original)
    {
        if (actualResource is IRootIdentityHandle guard)
        {
            if (!_guards.Any(held => ReferenceEquals(held, guard))) _guards.Add(guard);
            _unknownGuards.TryAdd(guard, original);
        }
        else _unknownValidationResources.TryAdd(actualResource, original);
        RememberFailure(original);
        SignalCloseFailure(original);
    }

    private void SignalCloseFailure(Exception primary)
    {
        _closeFailed = true; RememberFailure(primary);
        try { _closeUncertain(primary); }
        catch (Exception notification) { throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary,
            [notification], SpacesFailurePhase.Unknown, "software.publication.close_unknown")); }
    }
    private void RememberFailure(Exception failure)
    {
        lock (_closeHistory)
            if (!_closeHistory.Any(known => ReferenceEquals(known, failure))) _closeHistory.Add(failure);
    }
    private static void RequireCloseAcknowledgement(object actualResource, Exception original)
    {
        Exception? acknowledgementFailure = null;
        try
        {
            if (actualResource is ISoftwarePublicationCloseAcknowledgement { SoftwarePublicationCloseConfirmed: true }) return;
        }
        catch (Exception error) { acknowledgementFailure = error; }
        throw new SpacesFailureAggregateException(new SpacesFailureFacts(original,
            acknowledgementFailure is null ? [] : [acknowledgementFailure], SpacesFailurePhase.Unknown,
            "software.publication.actual_close_unconfirmed"));
    }
    private static SpaceClaimException Denied(string reason) => new("software.publication." + reason);
}
