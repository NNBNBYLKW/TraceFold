using System.IO.Pipes;
using TraceFold.Media.Application.Interop;

namespace TraceFold.Media.Desktop.Interop;

internal delegate Task ReadOnlyIpcConnectionHandler(
    Stream stream,
    CancellationToken cancellationToken);

internal interface IReadOnlyIpcListener : IAsyncDisposable
{
    string Endpoint { get; }

    Task StartAsync(
        ReadOnlyIpcConnectionHandler handler,
        CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}

internal interface IReadOnlyIpcListenerFactory
{
    IReadOnlyIpcListener Create(string endpoint);
}

internal sealed class NamedPipeReadOnlyIpcListenerFactory
    : IReadOnlyIpcListenerFactory
{
    public IReadOnlyIpcListener Create(string endpoint) =>
        new NamedPipeReadOnlyIpcListener(endpoint);
}

/// <summary>
/// Current-user-only named pipe transport with one accepted connection at a
/// time. All framing and JSON limits remain in the App InteropWireCodec; this
/// transport never opens storage or chooses another Host.
/// </summary>
internal sealed class NamedPipeReadOnlyIpcListener(
    string endpoint) : IReadOnlyIpcListener
{
    private readonly object _stopSync = new();
    private CancellationTokenSource? _lifetime;
    private Task? _loop;
    private Task? _stopTask;
    private int _started;

    public string Endpoint { get; } = ValidateEndpoint(endpoint);

    public Task StartAsync(
        ReadOnlyIpcConnectionHandler handler,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException(
                "interop.listener_already_started");
        cancellationToken.ThrowIfCancellationRequested();
        NamedPipeServerStream first = CreatePipe();
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        _loop = AcceptLoopAsync(first, handler, _lifetime.Token);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Task stopTask;
        lock (_stopSync)
        {
            stopTask = _stopTask ??= StopCoreAsync();
        }
        return stopTask.WaitAsync(cancellationToken);
    }

    private async Task StopCoreAsync()
    {
        CancellationTokenSource? lifetime = _lifetime;
        Task? loop = _loop;
        lifetime?.Cancel();
        try
        {
            if (loop is not null)
                await loop.ConfigureAwait(false);
        }
        finally
        {
            lifetime?.Dispose();
        }
    }

    public async ValueTask DisposeAsync() =>
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private async Task AcceptLoopAsync(
        NamedPipeServerStream first,
        ReadOnlyIpcConnectionHandler handler,
        CancellationToken cancellationToken)
    {
        NamedPipeServerStream? pipe = first;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                pipe ??= CreatePipe();
                await pipe.WaitForConnectionAsync(cancellationToken)
                    .ConfigureAwait(false);
                await handler(pipe, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (IOException)
            {
                if (cancellationToken.IsCancellationRequested) break;
                await DelayRetryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                if (cancellationToken.IsCancellationRequested) break;
                await DelayRetryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (cancellationToken.IsCancellationRequested) break;
                await DelayRetryAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (pipe is not null)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    pipe = null;
                }
            }
        }
    }

    private NamedPipeServerStream CreatePipe() =>
        new(
            Endpoint,
            PipeDirection.InOut,
            maxNumberOfServerInstances:
                InteropProtocol.MaximumConcurrentRequests,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static Task DelayRetryAsync(CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);

    private static string ValidateEndpoint(string endpoint)
    {
        if (!InteropProtocol.IsEndpoint(endpoint))
        {
            throw new ArgumentException(
                "interop.invalid_endpoint",
                nameof(endpoint));
        }
        return endpoint;
    }
}
