using System.IO.Pipes;
using TraceFold.Media.Application.Interop;

namespace TraceFold.Cli;

internal interface IReadOnlyIpcClient
{
    Task<InteropResponse> SendAsync(
        InteropRequest request,
        CancellationToken cancellationToken);
}

/// <summary>One local current-user connection carrying exactly one request and response.</summary>
internal sealed class NamedPipeIpcClient : IReadOnlyIpcClient
{
    public async Task<InteropResponse> SendAsync(
        InteropRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        InteropWireCodec.ValidateRequest(request);

        string endpoint = InteropProtocol.Endpoint(request.InstanceId);
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        overall.CancelAfter(InteropProtocol.RequestTimeout);
        try
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                endpoint,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(
                       overall.Token))
            {
                connect.CancelAfter(InteropProtocol.ConnectTimeout);
                try
                {
                    await pipe.ConnectAsync(connect.Token);
                }
                catch (OperationCanceledException)
                    when (!cancellationToken.IsCancellationRequested)
                {
                    throw new InteropException(InteropErrorCode.TimedOut);
                }
            }

            await InteropWireCodec.WriteRequestAsync(
                pipe,
                request,
                overall.Token);
            return await InteropWireCodec.ReadResponseAsync(
                pipe,
                overall.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new InteropException(InteropErrorCode.TimedOut);
        }
        catch (UnauthorizedAccessException)
        {
            throw new InteropException(InteropErrorCode.Unavailable);
        }
        catch (IOException)
        {
            throw new InteropException(InteropErrorCode.Unavailable);
        }
        catch (NotSupportedException)
        {
            throw new InteropException(InteropErrorCode.Unavailable);
        }
        catch (ArgumentException)
        {
            throw new InteropException(InteropErrorCode.Unavailable);
        }
        catch (InvalidOperationException)
        {
            throw new InteropException(InteropErrorCode.Unavailable);
        }
        catch (TimeoutException)
        {
            throw new InteropException(InteropErrorCode.TimedOut);
        }
    }
}
