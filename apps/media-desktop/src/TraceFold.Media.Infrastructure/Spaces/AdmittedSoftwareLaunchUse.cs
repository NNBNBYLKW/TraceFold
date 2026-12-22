using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

internal sealed record SoftwareLaunchRole(RootIdentitySnapshot DataRoot, RootIdentitySnapshot SoftwareRoot);

/// <summary>Live callback-only native entry authorization, minted from the factory's private adapter.</summary>
internal sealed class SoftwareLaunchNativeAuthorization(SoftwareLaunchVerifiedTarget target,
    SoftwareLaunchLedgerIntent intent, IReadOnlyList<string> arguments, Action<CancellationToken> verify)
{
    private volatile bool _ended;
    internal SoftwareLaunchVerifiedTarget Target { get; } = target;
    internal SoftwareLaunchLedgerIntent Intent { get; } = intent;
    internal IReadOnlyList<string> Arguments { get; } = arguments;
    internal void EnsureActive(CancellationToken token)
    { if (_ended) throw new ObjectDisposedException(nameof(SoftwareLaunchNativeAuthorization)); verify(token); }
    internal void End() => _ended = true;
}

/// <summary>Independent genuine-parent launch use. No constructor IO, process creation or publication authority.</summary>
internal sealed class AdmittedSoftwareLaunchUse : IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly ISpaceRootIdentityResolver _resolver;
    private readonly Func<RootIdentity?, List<IRootIdentityHandle>, Action<IDisposable, Exception>, CancellationToken, SoftwareLaunchRole> _capture;
    private readonly Action _release;
    private readonly Action<Exception> _unknownClose;
    private readonly List<IRootIdentityHandle> _guards = [];
    private readonly List<FileStream> _files = [];
    private readonly Dictionary<IDisposable, Exception> _unknown = new(ReferenceEqualityComparer.Instance);
    private readonly List<Exception> _failures = [];
    private SoftwareLaunchRole? _role;
    private ISoftwareLaunchOwnedResources? _resources;
    private SoftwareLaunchTargetObservation? _request;
    private SoftwareLaunchVerifiedTarget? _target;
    private FileStream? _executable;
    private SoftwareLaunchPlan? _boundPlan;
    private bool _nativeStartEntered;
    private Exception? _resourceCloseFailure;
    private Task? _closeTask;
    private volatile bool _closing, _failed, _closed;

    internal AdmittedSoftwareLaunchUse(Guid useId, WriterSessionReference session, SpaceContext context, ISpaceRootIdentityResolver resolver,
        Func<RootIdentity?, List<IRootIdentityHandle>, Action<IDisposable, Exception>, CancellationToken, SoftwareLaunchRole> capture,
        Action release, Action<Exception> unknownClose)
    { UseId = useId; Session = session; Context = context; _resolver = resolver; _capture = capture; _release = release; _unknownClose = unknownClose; }

    internal Guid UseId { get; }
    internal WriterSessionReference Session { get; }
    internal SpaceContext Context { get; } // Actual parent's immutable observation, never a detached grant.
    internal RootIdentitySnapshot DataRoot => Role.DataRoot;
    internal RootIdentitySnapshot SoftwareRoot => Role.SoftwareRoot;
    internal bool CloseConfirmed => _closed;
    internal bool CloseFailed => _failed;
    internal IReadOnlyList<Exception> FailureHistory { get { lock (_failures) return Array.AsReadOnly(_failures.ToArray()); } }
    private SoftwareLaunchRole Role => _role ?? throw Denied("uninitialized");

    internal void Initialize(CancellationToken token)
    {
        try { _role = _capture(null, _guards, RetainUnknown, token); }
        catch (Exception error) { Remember(error); throw; }
    }

    internal void AttachOwnedResources(ISoftwareLaunchOwnedResources resources, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resources);
        if (ReferenceEquals(resources, this) || resources is IRootClaimLease) throw Denied("recursive_or_borrowed_resources");
        _serial.Wait(token);
        try
        {
            RequireNew(); VerifyRole(token);
            if (_resources is not null && !ReferenceEquals(_resources, resources)) throw Denied("resources_already_bound");
            _resources = resources;
        }
        finally { _serial.Release(); }
    }

    internal async ValueTask<SoftwareLaunchVerifiedTarget> VerifyTargetAsync(SoftwareLaunchTargetObservation request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireNew(); VerifyRole(token);
            if (_resources is null) throw Denied("actual_resources_required");
            if (_target is not null)
            {
                if (_request != request) throw Denied("retarget_refused");
                VerifyPinnedTarget(token); return _target;
            }
            string payloadRelative = Relative(request.SoftwareRelativePayloadPath, allowRoot: false);
            string[] payloadParts = payloadRelative.Split('/');
            const string prefix = ".tracefold-software-publication-";
            if (payloadParts.Length != 2 || !payloadParts[0].StartsWith(prefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(payloadParts[0][prefix.Length..], "N", out Guid publicationId) || publicationId == Guid.Empty
                || payloadParts[0] != prefix + publicationId.ToString("N") || payloadParts[1] != "payload")
                throw Denied("payload_layout");
            string exeRelative = Relative(request.PayloadRelativeExecutablePath, allowRoot: false);
            string workRelative = Relative(request.PayloadRelativeWorkingDirectory, allowRoot: true);
            if (!exeRelative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || request.ExecutableLength < 0
                || request.ExecutableSha256 is not { Length: 64 } || !request.ExecutableSha256.All(Uri.IsHexDigit))
                throw Denied("executable_observation");
            RootIdentitySnapshot container = ResolveHeld(Path.Combine(SoftwareRoot.CanonicalPath, payloadParts[0]));
            RequireParent(container, SoftwareRoot.Identity);
            RootIdentitySnapshot payload = ResolveHeld(Path.Combine(container.CanonicalPath, "payload"));
            RequireParent(payload, container.Identity);
            string exePath = Path.Combine(payload.CanonicalPath, exeRelative.Replace('/', Path.DirectorySeparatorChar));
            RootIdentitySnapshot exeParent = ResolveHeld(Path.GetDirectoryName(exePath)!);
            RequireWithin(exeParent, payload.Identity);
            string workPath = workRelative.Length == 0 ? payload.CanonicalPath
                : Path.Combine(payload.CanonicalPath, workRelative.Replace('/', Path.DirectorySeparatorChar));
            RootIdentitySnapshot work = ResolveHeld(workPath); RequireWithin(work, payload.Identity);
            FileAttributes attributes = File.GetAttributes(exePath);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw Denied("executable_not_regular");
            var file = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            _files.Add(file); // Own before native/hash/cancellation can fail.
            RootIdentity executableId = Win32RootIdentityResolver.ReadExactRegularFileIdentity(file, exePath);
            if (file.Length != request.ExecutableLength) throw Denied("executable_changed");
            string sha = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
            if (file.Length != request.ExecutableLength || !StringComparer.OrdinalIgnoreCase.Equals(sha, request.ExecutableSha256))
                throw Denied("executable_changed");
            file.Position = 0;
            _executable = file; _request = request;
            _target = new(payload.Identity, executableId, work.Identity, exePath, work.CanonicalPath, file.Length, sha);
            VerifyPinnedTarget(token);
            return _target;
        }
        catch (Exception error) { _failed = true; Remember(error); throw; }
        finally { _serial.Release(); }
    }

    internal async ValueTask<SoftwareLaunchVerifiedTarget> VerifyPlanTargetAsync(SoftwareLaunchPlan plan, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        SoftwareLaunchVerifiedTarget target = await VerifyTargetAsync(new(plan.RelativePayloadPath,
            plan.RelativeExecutablePath, plan.RelativeWorkingDirectoryPath, plan.ExecutableLength, plan.ExecutableSha256), token).ConfigureAwait(false);
        await _serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireNew();
            if (_nativeStartEntered || _boundPlan is not null && !ReferenceEquals(_boundPlan, plan)) throw Denied("plan_rebind_refused");
            _boundPlan = plan; // Immutable plan with read-only copies; raw argv/workdir kept, not reconstructed.
            return target;
        }
        finally { _serial.Release(); }
    }

    internal async ValueTask<TResult> RunBoundNativeStartAsync<TResult>(SoftwareLaunchNativeStartRequest request,
        Func<SoftwareLaunchNativeAuthorization, CancellationToken, ValueTask<TResult>> start, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(start);
        await _serial.WaitAsync(token).ConfigureAwait(false);
        SoftwareLaunchNativeAuthorization? authorization = null;
        try
        {
            RequireNew(); VerifyRole(token); VerifyPinnedTarget(token);
            if (_boundPlan is null || _target is null || _resources is null || _nativeStartEntered) throw Denied("bound_native_start_required");
            SoftwareLaunchLedgerStateMachine.ValidateIntent(request.Intent);
            SoftwareLaunchLedgerIntent expected = SoftwareLaunchLedgerIntent.FromPlan(request.Intent.LaunchId, _boundPlan);
            if (request.Intent != expected || !StringComparer.Ordinal.Equals(request.ApplicationPath, _target.ExecutablePath)
                || !StringComparer.Ordinal.Equals(request.WorkingDirectory, _target.WorkingDirectoryPath)
                || !request.Arguments.SequenceEqual(_boundPlan.Arguments, StringComparer.Ordinal))
                throw Denied("native_request_binding_changed");
            string[] arguments = _boundPlan.Arguments.ToArray();
            authorization = new(_target, expected, Array.AsReadOnly(arguments), cancellation =>
            {
                if (_closing || _failed || _closed) throw Denied("native_use_unknown");
                VerifyRole(cancellation); VerifyPinnedTarget(cancellation);
            });
            token.ThrowIfCancellationRequested();
            _nativeStartEntered = true; // Never retry an OS attempt with this use after any return/Unknown.
            // This is the final authorization boundary immediately before the
            // native owner is allowed to enter CreateProcessW. It deliberately
            // follows the one-attempt reservation so a failure cannot reopen the
            // same use for a second operating-system attempt.
            authorization.EnsureActive(token);
            return await start(authorization, token).ConfigureAwait(false);
        }
        finally { authorization?.End(); _serial.Release(); }
    }

    internal void EnsureActive(CancellationToken token)
    {
        _serial.Wait(token);
        try { RequireNew(); VerifyRole(token); if (_target is not null) VerifyPinnedTarget(token); }
        finally { _serial.Release(); }
    }

    private void VerifyRole(CancellationToken token)
    {
        var temporary = new List<IRootIdentityHandle>(); Exception? primary = null;
        try { _ = _capture(Role.SoftwareRoot.Identity, temporary, RetainUnknown, token); }
        catch (Exception error) { primary = error; }
        CloseTemporary(temporary, primary);
    }

    private void VerifyPinnedTarget(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_target is null || _request is null || _executable is null) throw Denied("target_not_verified");
        var temporary = new List<IRootIdentityHandle>(); Exception? primary = null;
        try
        {
            RootIdentitySnapshot payload = ResolveTemporary(Path.Combine(SoftwareRoot.CanonicalPath,
                _request.SoftwareRelativePayloadPath.Replace('/', Path.DirectorySeparatorChar)), temporary);
            RootIdentitySnapshot work = ResolveTemporary(_target.WorkingDirectoryPath, temporary);
            RequireWithin(payload, SoftwareRoot.Identity); RequireWithin(work, payload.Identity);
            if (payload.Identity != _target.PayloadIdentity || work.Identity != _target.WorkingDirectoryIdentity
                || Win32RootIdentityResolver.ReadExactRegularFileIdentity(_executable, _target.ExecutablePath) != _target.ExecutableIdentity
                || _executable.Length != _target.ExecutableLength) throw Denied("physical_target_changed");
        }
        catch (Exception error) { primary = error; }
        CloseTemporary(temporary, primary);
    }

    private RootIdentitySnapshot ResolveHeld(string path)
    { IRootIdentityHandle handle = _resolver.Resolve(path); _guards.Add(handle); return handle.Snapshot; }
    private RootIdentitySnapshot ResolveTemporary(string path, List<IRootIdentityHandle> temporary)
    { IRootIdentityHandle handle = _resolver.Resolve(path); temporary.Add(handle); return handle.Snapshot; }
    private void RequireParent(RootIdentitySnapshot child, RootIdentity expected)
    { RootIdentitySnapshot parent = ResolveHeld(Path.GetDirectoryName(child.CanonicalPath)!); if (parent.Identity != expected) throw Denied("parent_changed"); RequireWithin(child, expected); }
    private static void RequireWithin(RootIdentitySnapshot child, RootIdentity parent)
    { if (!child.AncestryVerified || child.Identity != parent && !child.AncestorIdentities.Contains(parent)) throw Denied("physical_containment_unknown"); }

    private static string Relative(string value, bool allowRoot)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (allowRoot && value is "" or ".") return "";
        if (value.Length is 0 or > 32767 || Path.IsPathRooted(value) || value.Contains('\\') || value.Contains(':')
            || new UTF8Encoding(false, true).GetByteCount(value) > 32767) throw Denied("relative_path");
        foreach (string part in value.Split('/'))
        {
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (part.Length is 0 or > 255 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
                || part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) || stem is "CON" or "PRN" or "AUX" or "NUL"
                || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && stem[3] is >= '1' and <= '9') throw Denied("relative_path");
        }
        return value; // Do not normalize NFD/NFC or reconstruct raw user argument/path spelling.
    }

    private void RequireNew() { if (_closing || _closed || _failed) throw Denied("closing_or_unknown"); }
    private void CloseTemporary(List<IRootIdentityHandle> handles, Exception? primary)
    {
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle handle in handles)
            try { handle.Dispose(); }
            catch (Exception error)
            {
                cleanup.Add(error);
                try { RetainUnknown(handle, error); } catch (Exception notification) { cleanup.Add(notification); }
            }
        if (cleanup.Count != 0) throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary, cleanup,
            SpacesFailurePhase.Unknown, "software.launch.use.validation_close_unknown"));
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }
    private void RetainUnknown(IDisposable resource, Exception failure)
    { _unknown.TryAdd(resource, failure); _failed = true; Remember(failure); _unknownClose(failure); }
    private void Remember(Exception failure) { lock (_failures) if (!_failures.Any(first => ReferenceEquals(first, failure))) _failures.Add(failure); }

    public ValueTask DisposeAsync() => BeginCloseAsync(retry: false, CancellationToken.None);
    internal ValueTask RetryCloseAsync(CancellationToken token) => BeginCloseAsync(retry: true, token);
    private async ValueTask BeginCloseAsync(bool retry, CancellationToken token)
    {
        _closing = true; await _serial.WaitAsync(token).ConfigureAwait(false);
        Task close; TaskCompletionSource? start = null;
        try
        {
            if (_closed) return;
            if (_closeTask is null || retry && _closeTask.IsCompleted) { start = new(TaskCreationOptions.RunContinuationsAsynchronously); _closeTask = start.Task; }
            close = _closeTask ?? throw Denied("close_task_missing");
        }
        finally { _serial.Release(); }
        if (start is not null) await CompleteCloseAsync(start).ConfigureAwait(false);
        await close.ConfigureAwait(false);
    }
    private async Task CompleteCloseAsync(TaskCompletionSource completion)
    {
        try
        {
            if (_resources is not null)
            {
                if (!_resources.SoftwareLaunchLifetimeResolved) throw Denied("process_lifetime_unresolved");
                if (_resourceCloseFailure is not null)
                {
                    if (!_resources.SoftwareLaunchResourcesClosed) throw new SpacesFailureAggregateException(
                        new SpacesFailureFacts(_resourceCloseFailure, [], SpacesFailurePhase.Unknown, "software.launch.use.actual_close_unconfirmed"));
                }
                else
                {
                    try { await _resources.DisposeAsync().ConfigureAwait(false); if (!_resources.SoftwareLaunchResourcesClosed) throw Denied("resources_unconfirmed"); }
                    catch (Exception error) { _resourceCloseFailure = error; Remember(error); throw; }
                }
                _resources = null;
            }
            var cleanup = new List<Exception>(_unknown.Values);
            for (int i = _files.Count - 1; i >= 0; i--)
            { if (_unknown.ContainsKey(_files[i])) continue; try { _files[i].Dispose(); _files.RemoveAt(i); } catch (Exception error) { _unknown.TryAdd(_files[i], error); cleanup.Add(error); } }
            for (int i = _guards.Count - 1; i >= 0; i--)
            { if (_unknown.ContainsKey(_guards[i])) continue; try { _guards[i].Dispose(); _guards.RemoveAt(i); } catch (Exception error) { _unknown.TryAdd(_guards[i], error); cleanup.Add(error); } }
            if (cleanup.Count != 0) throw new SpacesFailureAggregateException(new SpacesFailureFacts(null, cleanup,
                SpacesFailurePhase.Unknown, "software.launch.use.native_close_unknown"));
            _release(); _closed = true; completion.TrySetResult();
        }
        catch (Exception primary)
        {
            _failed = true; Remember(primary); Exception failure = primary;
            try { _unknownClose(primary); } catch (Exception notification) { failure = new SpacesFailureAggregateException(new(primary, [notification], SpacesFailurePhase.Unknown, "software.launch.use.close_unknown")); }
            completion.TrySetException(failure);
        }
    }
    internal void CloseFailedCapture()
    {
        _closing = true;
        var cleanup = new List<Exception>(_unknown.Values);
        for (int i = _guards.Count - 1; i >= 0; i--)
        {
            if (_unknown.ContainsKey(_guards[i])) continue;
            try { _guards[i].Dispose(); _guards.RemoveAt(i); } catch (Exception error) { _unknown.TryAdd(_guards[i], error); cleanup.Add(error); }
        }
        if (cleanup.Count != 0) { var failure = new SpacesFailureAggregateException(new(null, cleanup, SpacesFailurePhase.Unknown, "software.launch.use.capture_close_unknown")); _failed = true; Remember(failure); _unknownClose(failure); throw failure; }
        _release(); _closed = true;
    }
    private static SpaceClaimException Denied(string reason) => new("software.launch.use." + reason);
}
