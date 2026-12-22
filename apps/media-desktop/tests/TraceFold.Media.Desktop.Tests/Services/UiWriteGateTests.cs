using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class UiWriteGateTests
{
    [Fact]
    public async Task Shared_media_drain_waits_for_an_inflight_ui_write()
    {
        var operations = new MediaOperationCoordinator();
        var gate = new UiWriteGate(operations);
        IMediaOperationLease write = gate.Begin(CancellationToken.None);
        gate.StopAccepting();

        Task drain = operations.StopAcceptingAndDrainAsync(
            CancellationToken.None);

        Assert.False(drain.IsCompleted);
        await write.DisposeAsync();
        await drain.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Closed_gate_rejects_new_ui_writes()
    {
        var gate = new UiWriteGate(new MediaOperationCoordinator());
        gate.StopAccepting();

        await Assert.ThrowsAsync<MediaOperationRejectedException>(async () =>
        {
            await using IMediaOperationLease write =
                gate.Begin(TestContext.Current.CancellationToken);
            await Task.CompletedTask;
        });
    }
}
