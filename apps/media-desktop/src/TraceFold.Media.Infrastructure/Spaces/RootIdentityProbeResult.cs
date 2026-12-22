using System.ComponentModel;

namespace TraceFold.Media.Infrastructure.Spaces;

public enum RootIdentityProbeState
{
    Unknown,
    VerifiedExistingDirectory,
    NotFound
}

/// <summary>
/// Explicit directory lookup; no Exists(false) permission fallback. NotFound
/// means only initial CreateFile reported FILE/PATH_NOT_FOUND, not proof that a
/// registered root was deleted or that its volume is online. An ancestor failure,
/// alias change, access denial, I/O or unsupported platform/filesystem is Unknown.
/// </summary>
public interface IRootIdentityProbe
{
    RootIdentityProbeResult Probe(string directoryPath);
}

/// <summary>
/// Owns the verified directory/ancestor handles until disposed. Consumers must
/// retain this result while using its canonical path/identity evidence. This
/// guards identity/rename only; it is NOT a writer claim or permission to mutate.
/// </summary>
public sealed class RootIdentityProbeResult : IDisposable
{
    private int _disposed;

    public RootIdentityProbeResult(IRootIdentityHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        State = RootIdentityProbeState.VerifiedExistingDirectory;
        Handle = handle;
    }

    public RootIdentityProbeResult(RootIdentityProbeState state, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (state is not
            (RootIdentityProbeState.NotFound or RootIdentityProbeState.Unknown))
        {
            throw new ArgumentOutOfRangeException(
                nameof(state),
                state,
                "space.identity_probe_state");
        }

        State = state;
        Error = exception;
        ErrorCode = exception is SpaceClaimException claim ? claim.Code : "space.identity_probe_unknown";
        NativeErrorCode = exception.InnerException is Win32Exception native ? native.NativeErrorCode : null;
    }

    public RootIdentityProbeState State { get; }
    public IRootIdentityHandle? Handle { get; }
    public string? ErrorCode { get; }
    public int? NativeErrorCode { get; }
    public Exception? Error { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Handle?.Dispose();
        }
    }
}
