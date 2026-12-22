using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>Private managed-parent pin plus actual directory/DB read handles. No stream is exposed to callers.</summary>
internal sealed class AdmittedInteropReadHostUse : IInteropReadHostUse
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Func<FileStream?, List<IRootIdentityHandle>, Action<FileStream>, Action<IDisposable, Exception>,
        CancellationToken, InteropReadHostBinding> _capture;
    private readonly Action _release;
    private readonly Action<Exception> _unknownClose;
    private readonly List<IRootIdentityHandle> _guards = [];
    private readonly List<FileStream> _files = [];
    private readonly Dictionary<IDisposable, Exception> _unknown = new(ReferenceEqualityComparer.Instance);
    private FileStream? _database;
    private InteropReadHostBinding? _binding;
    private Task? _closeTask;
    private Exception? _firstFailure;
    private volatile bool _closing, _failed, _closed;

    internal AdmittedInteropReadHostUse(
        Func<FileStream?, List<IRootIdentityHandle>, Action<FileStream>, Action<IDisposable, Exception>,
            CancellationToken, InteropReadHostBinding> capture,
        Action release, Action<Exception> unknownClose)
    { _capture = capture; _release = release; _unknownClose = unknownClose; }

    public InteropReadHostBinding Binding => _binding ?? throw Failure(InteropReadHostUseCode.Unavailable);
    public bool CloseConfirmed => _closed;

    internal void Initialize(CancellationToken token)
    {
        if (_binding is not null || _closing) throw Failure(InteropReadHostUseCode.Closed);
        try { _binding = _capture(null, _guards, KeepDatabasePin, RetainUnknown, token); }
        catch (Exception primary) { _firstFailure = primary; throw; }
    }

    private void KeepDatabasePin(FileStream file)
    {
        if (!_files.Any(known => ReferenceEquals(known, file))) _files.Add(file);
        if (_database is not null && !ReferenceEquals(_database, file)) throw Failure(InteropReadHostUseCode.IdentityChanged);
        _database = file;
    }

    public void EnsureActive()
    {
        _serial.Wait();
        try
        {
            if (_closing || _closed || _failed || _database is null) throw Failure(InteropReadHostUseCode.Closed);
            var temporary = new List<IRootIdentityHandle>();
            InteropReadHostBinding? observed = null;
            Exception? primary = null;
            try { observed = _capture(_database, temporary, KeepDatabasePin, RetainUnknown, CancellationToken.None); }
            catch (Exception error) { primary = error; }
            var cleanup = new List<Exception>();
            foreach (IRootIdentityHandle guard in temporary) CloseValidation(guard, cleanup);
            if (primary is not null || cleanup.Count != 0)
            {
                _failed = true;
                _firstFailure ??= primary ?? cleanup[0];
                throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable,
                    primary ?? new SpaceClaimException("interop.host_use.validation_cleanup_unknown"), cleanup);
            }
            if (observed != Binding) { _failed = true; throw Failure(InteropReadHostUseCode.IdentityChanged); }
        }
        finally { _serial.Release(); }
    }

    private void CloseValidation(IRootIdentityHandle guard, List<Exception> cleanup)
    {
        try { guard.Dispose(); }
        catch (Exception error)
        {
            cleanup.Add(error);
            try { RetainUnknown(guard, error); } catch (Exception notification) { cleanup.Add(notification); }
        }
    }

    private void RetainUnknown(IDisposable actualResource, Exception failure)
    {
        _unknown.TryAdd(actualResource, failure);
        NotifyCloseFailure(failure);
    }

    private void NotifyCloseFailure(Exception failure)
    {
        _failed = true; _firstFailure ??= failure;
        try { _unknownClose(failure); }
        catch (Exception notification) { throw new InteropReadHostUseException(InteropReadHostUseCode.CloseUnknown,
            failure, [notification]); }
    }

    internal void CloseFailedCapture()
    {
        _closing = true;
        try { CloseNativeHandles(); _release(); _closed = true; }
        catch (Exception error) { NotifyCloseFailure(error); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        _closing = true;
        await _serial.WaitAsync().ConfigureAwait(false);
        Task close;
        TaskCompletionSource? start = null;
        try
        {
            if (_closed) return;
            if (_closeTask is null) { start = new(TaskCreationOptions.RunContinuationsAsynchronously); _closeTask = start.Task; }
            close = _closeTask;
        }
        finally { _serial.Release(); }
        if (start is not null)
        {
            try { CloseNativeHandles(); _release(); _closed = true; start.TrySetResult(); }
            catch (Exception error)
            {
                Exception failure = error;
                try { NotifyCloseFailure(error); } catch (Exception notification) { failure = notification; }
                start.TrySetException(failure);
            }
        }
        await close.ConfigureAwait(false);
    }

    private void CloseNativeHandles()
    {
        // No second Dispose is a close acknowledgement after a failure. This
        // read use exposes no native-close attestation adapter, so Unknown stays.
        var failures = new List<Exception>(_unknown.Values);
        for (int i = _files.Count - 1; i >= 0; i--)
        {
            if (_unknown.ContainsKey(_files[i])) continue;
            try { _files[i].Dispose(); _files.RemoveAt(i); }
            catch (Exception error) { _unknown.TryAdd(_files[i], error); failures.Add(error); }
        }
        for (int i = _guards.Count - 1; i >= 0; i--)
        {
            if (_unknown.ContainsKey(_guards[i])) continue;
            try { _guards[i].Dispose(); _guards.RemoveAt(i); }
            catch (Exception error) { _unknown.TryAdd(_guards[i], error); failures.Add(error); }
        }
        if (failures.Count != 0) throw new InteropReadHostUseException(InteropReadHostUseCode.CloseUnknown,
            _firstFailure ?? failures[0], failures);
        _database = null;
    }

    private static InteropReadHostUseException Failure(string code) => new(code, new SpaceClaimException(code));
}
