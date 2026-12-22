using System.IO.Pipes;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Desktop.Interop;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Interop;

/// <summary>
/// Real current-user pipe transport only. This test definition does not open a
/// Host, database, product window, child process, or production endpoint.
/// </summary>
public sealed class ReadOnlyIpcNamedPipeTransportTests
{
    [Fact]
    public async Task Current_user_pipe_carries_one_bounded_protocol_request()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid instanceId = Guid.NewGuid();
        string endpoint = InteropProtocol.Endpoint(instanceId);
        await using var listener =
            new NamedPipeReadOnlyIpcListener(endpoint);
        await listener.StartAsync(
            async (stream, token) =>
            {
                InteropRequest request =
                    await InteropWireCodec.ReadRequestAsync(stream, token);
                await InteropWireCodec.WriteResponseAsync(
                    stream,
                    new InteropResponse(
                        InteropProtocol.Version,
                        request.RequestId,
                        Context: new InteropContext(
                            InteropProtocol.Version,
                            "transport-test",
                            request.InstanceId,
                            request.SessionId,
                            request.SpaceId,
                            DateTimeOffset.UtcNow.AddMinutes(1),
                            [
                                InteropProtocol.ContextGet,
                                InteropProtocol.SearchQuery
                            ])),
                    token);
            },
            cancellationToken);

        await using var client = new NamedPipeClientStream(
            ".",
            endpoint,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(
            checked((int)InteropProtocol.ConnectTimeout.TotalMilliseconds),
            cancellationToken);
        Guid requestId = Guid.NewGuid();
        var request = new InteropRequest
        {
            Version = InteropProtocol.Version,
            RequestId = requestId,
            Method = InteropProtocol.ContextGet,
            InstanceId = instanceId,
            SessionId = Guid.NewGuid(),
            SpaceId = Guid.NewGuid(),
            Token = InteropToken.Create()
        };
        await InteropWireCodec.WriteRequestAsync(
            client,
            request,
            cancellationToken);
        InteropResponse response = await InteropWireCodec.ReadResponseAsync(
            client,
            cancellationToken);

        Assert.Equal(requestId, response.RequestId);
        InteropContext context = Assert.IsType<InteropContext>(
            response.Context);
        Assert.Equal(instanceId, context.InstanceId);
        Assert.Null(response.Error);
        await listener.StopAsync(cancellationToken);
    }
}
