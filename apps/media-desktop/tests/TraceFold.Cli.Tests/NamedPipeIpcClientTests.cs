using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Interop;
using Xunit;

namespace TraceFold.Cli.Tests;

/// <summary>
/// Definitions only. These bodies use a same-process pipe server and remain
/// separate from Host, managed lease, database, product, and GUI execution.
/// </summary>
[Trait("Requires", "WindowsNamedPipe")]
public sealed class NamedPipeIpcClientTests
{
    [Fact]
    public async Task One_connection_round_trips_exact_protocol_request_and_response()
    {
        Guid instanceId = Guid.NewGuid();
        string endpoint = InteropProtocol.Endpoint(instanceId);
        InteropRequest request = Request(instanceId);
        var response = new InteropResponse(
            InteropProtocol.Version,
            request.RequestId,
            Context: Context(instanceId));
        using var lifetime = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));
        var failures = new List<Exception>();
        var releaseServer = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        NamedPipeServerStream? server = null;
        Task? serverTask = null;
        InteropResponse? actual = null;
        try
        {
            server = CreateOwnedServer(endpoint);
            serverTask = RunServerAsync(
                server,
                request,
                response,
                releaseServer.Task,
                lifetime.Token);
            actual = await new NamedPipeIpcClient().SendAsync(
                request,
                lifetime.Token);
            Assert.False(serverTask.IsCompleted);
            releaseServer.TrySetResult(true);
            await serverTask;
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        finally
        {
            releaseServer.TrySetResult(true);
            lifetime.Cancel();
            if (serverTask is not null)
            {
                try
                {
                    await serverTask;
                }
                catch (OperationCanceledException)
                    when (lifetime.IsCancellationRequested
                        && failures.Count != 0)
                {
                }
                catch (Exception error)
                {
                    if (!failures.Contains(error)) failures.Add(error);
                }
            }
            if (server is not null)
            {
                try
                {
                    await server.DisposeAsync();
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
        }

        ThrowIfFailures(failures);
        InteropResponse actualResponse =
            Assert.IsType<InteropResponse>(actual);
        AssertResponseEqual(response, actualResponse);
    }

    [Fact]
    public async Task Missing_host_is_a_stable_unavailable_or_timeout_error()
    {
        using var lifetime = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));
        try
        {
            InteropException error = await Assert.ThrowsAsync<InteropException>(
                () => new NamedPipeIpcClient().SendAsync(
                    Request(Guid.NewGuid()),
                    lifetime.Token));

            Assert.Contains(
                error.Code,
                new[] { InteropErrorCode.Unavailable, InteropErrorCode.TimedOut });
        }
        finally
        {
            lifetime.Cancel();
        }
    }

    private static async Task RunServerAsync(
        NamedPipeServerStream server,
        InteropRequest expected,
        InteropResponse response,
        Task releaseAfterResponse,
        CancellationToken cancellationToken)
    {
        await server.WaitForConnectionAsync(cancellationToken);
        InteropRequest actual = await InteropWireCodec.ReadRequestAsync(
            server,
            cancellationToken);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.RequestId, actual.RequestId);
        Assert.Equal(expected.Method, actual.Method);
        Assert.Equal(expected.InstanceId, actual.InstanceId);
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.SpaceId, actual.SpaceId);
        Assert.Equal(expected.Query, actual.Query);
        Assert.Equal(expected.Limit, actual.Limit);
        Assert.Equal(expected.Token, actual.Token);
        await InteropWireCodec.WriteResponseAsync(
            server,
            response,
            cancellationToken);
        await releaseAfterResponse.WaitAsync(cancellationToken);
    }

    private static NamedPipeServerStream CreateOwnedServer(string endpoint) =>
        new(
            endpoint,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous
                | PipeOptions.CurrentUserOnly
                | PipeOptions.FirstPipeInstance);

    private static void AssertResponseEqual(
        InteropResponse expected,
        InteropResponse actual)
    {
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.RequestId, actual.RequestId);
        Assert.Null(actual.Search);
        Assert.Null(actual.Error);

        InteropContext expectedContext =
            Assert.IsType<InteropContext>(expected.Context);
        InteropContext actualContext =
            Assert.IsType<InteropContext>(actual.Context);
        Assert.Equal(
            expectedContext.ProtocolVersion,
            actualContext.ProtocolVersion);
        Assert.Equal(
            expectedContext.ApplicationVersion,
            actualContext.ApplicationVersion);
        Assert.Equal(expectedContext.InstanceId, actualContext.InstanceId);
        Assert.Equal(expectedContext.SessionId, actualContext.SessionId);
        Assert.Equal(expectedContext.SpaceId, actualContext.SpaceId);
        Assert.Equal(expectedContext.ExpiresAtUtc, actualContext.ExpiresAtUtc);
        Assert.Equal(
            expectedContext.ReadCapabilities.ToArray(),
            actualContext.ReadCapabilities.ToArray());
    }

    private static void ThrowIfFailures(List<Exception> failures)
    {
        if (failures.Count == 1)
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1)
            throw new AggregateException(failures);
    }

    private static InteropRequest Request(Guid instanceId) => new()
    {
        RequestId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        InstanceId = instanceId,
        SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        SpaceId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        Method = InteropProtocol.ContextGet,
        Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
    };

    private static InteropContext Context(Guid instanceId) => new(
        InteropProtocol.Version,
        "fixture-version",
        instanceId,
        Guid.Parse("33333333-3333-3333-3333-333333333333"),
        Guid.Parse("44444444-4444-4444-4444-444444444444"),
        new DateTimeOffset(2026, 10, 30, 12, 15, 0, TimeSpan.Zero),
        [InteropProtocol.ContextGet, InteropProtocol.SearchQuery]);
}
