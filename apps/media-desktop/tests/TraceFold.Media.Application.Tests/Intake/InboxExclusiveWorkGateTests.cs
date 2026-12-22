using TraceFold.Media.Application.Intake;
using Xunit;

namespace TraceFold.Media.Application.Tests.Intake;

public sealed class InboxExclusiveWorkGateTests
{
    [Fact]
    public async Task Reports_pending_and_serializes_explicit_import_with_scan()
    {
        var gate = new InboxExclusiveWorkGate();
        IAsyncDisposable first = await gate.EnterAsync(
            InboxExclusiveWorkKind.ExplicitImport,
            TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(
                new InboxExclusiveWorkStatus(
                    ScanActive: false,
                    ScanPending: false,
                    ExplicitImportActive: true,
                    ExplicitImportPending: false),
                gate.Status);

            Task<IAsyncDisposable> pendingScan = gate.EnterAsync(
                InboxExclusiveWorkKind.Scan,
                TestContext.Current.CancellationToken);
            Assert.True(
                SpinWait.SpinUntil(
                    () => gate.Status.ScanPending,
                    TimeSpan.FromSeconds(2)));

            await first.DisposeAsync();
            first = null!;
            IAsyncDisposable scan = await pendingScan.WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
            try
            {
                Assert.Equal(
                    new InboxExclusiveWorkStatus(
                        ScanActive: true,
                        ScanPending: false,
                        ExplicitImportActive: false,
                        ExplicitImportPending: false),
                    gate.Status);
            }
            finally
            {
                await scan.DisposeAsync();
            }

            Assert.Equal(
                InboxExclusiveWorkStatus.Idle,
                gate.Status);
        }
        finally
        {
            if (first is not null)
                await first.DisposeAsync();
        }
    }

    [Fact]
    public async Task Cancellation_removes_a_pending_waiter()
    {
        var gate = new InboxExclusiveWorkGate();
        await using IAsyncDisposable active = await gate.EnterAsync(
            InboxExclusiveWorkKind.ExplicitImport,
            TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => gate.EnterAsync(
                InboxExclusiveWorkKind.Scan,
                cancellation.Token));

        Assert.Equal(
            new InboxExclusiveWorkStatus(
                ScanActive: false,
                ScanPending: false,
                ExplicitImportActive: true,
                ExplicitImportPending: false),
            gate.Status);
    }
}
