using TraceFold.Media.Desktop.Dialogs;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Dialogs;

public sealed class SoftwareImportDialogCloseCoordinatorTests
{
    [Fact]
    public void Normal_ui_thread_close_hides_once()
    {
        using var stopping = new CancellationTokenSource();
        int hides = 0;
        var coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () => hides++,
            () => true,
            _ => throw new InvalidOperationException());

        Assert.True(coordinator.TryRequestHide());
        Assert.False(coordinator.TryRequestHide());
        Assert.Equal(1, hides);
    }

    [Fact]
    public void Normal_cross_thread_close_is_reevaluated_when_callback_runs()
    {
        using var stopping = new CancellationTokenSource();
        Action? queued = null;
        int hides = 0;
        var coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () => hides++,
            () => false,
            callback =>
            {
                queued = callback;
                return true;
            });

        Assert.True(coordinator.TryRequestHide());
        Assert.NotNull(queued);
        stopping.Cancel();
        queued();

        Assert.Equal(0, hides);
        Assert.False(coordinator.IsOpenForUiWork);
    }

    [Fact]
    public void Application_stopping_blocks_an_already_queued_hide()
    {
        using var stopping = new CancellationTokenSource();
        Action? queued = null;
        int hides = 0;
        var coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () => hides++,
            () => false,
            callback =>
            {
                queued = callback;
                return true;
            });

        Assert.True(coordinator.TryRequestHide());
        stopping.Cancel();
        queued!();

        Assert.Equal(0, hides);
    }

    [Fact]
    public void Closed_dialog_blocks_an_already_queued_hide()
    {
        using var stopping = new CancellationTokenSource();
        Action? queued = null;
        int hides = 0;
        var coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () => hides++,
            () => false,
            callback =>
            {
                queued = callback;
                return true;
            });

        Assert.True(coordinator.TryRequestHide());
        coordinator.MarkClosed();
        queued!();

        Assert.Equal(0, hides);
        Assert.False(coordinator.IsOpenForUiWork);
    }

    [Fact]
    public void Rejected_enqueue_can_be_retried_and_does_not_pretend_to_hide()
    {
        using var stopping = new CancellationTokenSource();
        int hides = 0;
        int enqueues = 0;
        var coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () => hides++,
            () => false,
            _ =>
            {
                enqueues++;
                return false;
            });

        Assert.False(coordinator.TryRequestHide());
        Assert.False(coordinator.TryRequestHide());

        Assert.Equal(2, enqueues);
        Assert.Equal(0, hides);
    }

    [Fact]
    public void Already_stopping_host_never_schedules_or_hides()
    {
        using var stopping = new CancellationTokenSource();
        stopping.Cancel();
        int enqueues = 0;
        int hides = 0;
        var coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () => hides++,
            () => true,
            _ =>
            {
                enqueues++;
                return true;
            });

        Assert.False(coordinator.IsOpenForUiWork);
        Assert.False(coordinator.TryRequestHide());
        Assert.Equal(0, enqueues);
        Assert.Equal(0, hides);
    }

    [Fact]
    public void Vetoed_hide_can_be_retried_by_a_later_real_close()
    {
        using var stopping = new CancellationTokenSource();
        int hides = 0;
        SoftwareImportDialogCloseCoordinator? coordinator = null;
        coordinator = new SoftwareImportDialogCloseCoordinator(
            stopping.Token,
            () =>
            {
                hides++;
                coordinator!.NotifyHideVetoed();
            },
            () => true,
            _ => true);

        Assert.True(coordinator.TryRequestHide());
        Assert.True(coordinator.TryRequestHide());

        Assert.Equal(2, hides);
    }
}
