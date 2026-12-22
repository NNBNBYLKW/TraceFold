using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Owns the actual identity handle independently of RootIdentityProbeResult so
/// a failed close remains retryable instead of being masked by the result
/// wrapper's disposed flag.
/// </summary>
internal sealed class SoftwareDirectoryGuard : IDisposable
{
    private readonly IRootIdentityHandle _handle;
    private bool _closeUnknown;

    internal SoftwareDirectoryGuard(RootIdentityProbeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _handle = result.Handle
            ?? throw new ArgumentException(
                "software.staging.verified_handle_required", nameof(result));
    }

    public RootIdentitySnapshot Snapshot => _handle.Snapshot;
    public bool Closed { get; private set; }

    public void Close()
    {
        if (Closed) return;
        try
        {
            _handle.Dispose();
        }
        catch
        {
            _closeUnknown = true;
            throw;
        }
        if (_closeUnknown)
            throw new IOException(
                "software.staging.identity_handle_close_unknown");
        Closed = true;
    }

    public void Dispose() => Close();
}

internal sealed class SoftwareRetainedResources(
    IReadOnlyList<SoftwareDirectoryGuard> guards,
    IAsyncDisposable? tail) :
    IAsyncDisposable,
    ISoftwarePublicationCloseAcknowledgement
{
    private readonly SoftwareDirectoryGuard[] _guards = guards.ToArray();
    private readonly IAsyncDisposable? _tail = tail;
    private bool _released;

    public bool SoftwarePublicationCloseConfirmed => _released;

    public async ValueTask DisposeAsync()
    {
        if (_released) return;
        var failures = new List<Exception>();
        foreach (SoftwareDirectoryGuard guard in _guards)
        {
            try { guard.Close(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count != 0)
            throw new AggregateException(
                "software.staging.retained_guard_close_failed", failures);
        if (_tail is not null)
            await _tail.DisposeAsync().ConfigureAwait(false);
        _released = true;
    }
}
