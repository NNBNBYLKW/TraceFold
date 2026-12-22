using System.Runtime.ExceptionServices;

namespace TraceFold.Media.Desktop.Lifecycle;

/// <summary>
/// App-root lifetime used by managed migration after the ordinary Host has
/// closed. It is not an authorization token; components still prove their own
/// resources are joined before ownership transfer.
/// </summary>
public sealed class DesktopManagedSpaceMaintenanceLifetime
    : IAsyncDisposable
{
    private readonly CancellationTokenSource _closing = new();
    private int _disposed;

    public CancellationToken Token => _closing.Token;

    public void EnsureActive()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new InvalidOperationException(
                "space.migration.maintenance_lifetime_closed");
        }

        _closing.Token.ThrowIfCancellationRequested();
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        Exception? firstFailure = null;
        try
        {
            _closing.Cancel();
        }
        catch (Exception exception)
        {
            firstFailure = exception;
        }
        finally
        {
            _closing.Dispose();
        }

        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
        return ValueTask.CompletedTask;
    }
}
