using System.Runtime.InteropServices;
using TraceFold.Media.Desktop.Dialogs;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Dialogs;

public sealed class BookmarkDeleteDialogCloseGateTests
{
    [Fact]
    public void Current_open_dialog_is_hidden_once()
    {
        bool open = true;
        bool visible = true;
        int hideCalls = 0;
        var gate = new BookmarkDeleteDialogCloseGate(
            () => open,
            () => visible,
            () => true,
            _ => true,
            () =>
            {
                hideCalls += 1;
                visible = false;
            });

        Assert.True(gate.TryRequestHide());
        Assert.False(gate.TryRequestHide());
        Assert.Equal(1, hideCalls);
    }

    [Fact]
    public void Queued_hide_is_skipped_after_dialog_closes()
    {
        bool open = true;
        Action? queued = null;
        int hideCalls = 0;
        var gate = new BookmarkDeleteDialogCloseGate(
            () => open,
            () => true,
            () => false,
            callback =>
            {
                queued = callback;
                return true;
            },
            () => hideCalls += 1);

        Assert.True(gate.TryRequestHide());
        open = false;
        queued!();

        Assert.Equal(0, hideCalls);
    }

    [Fact]
    public void Rejected_or_unavailable_visibility_never_calls_hide()
    {
        bool open = false;
        bool uiOpen = false;
        int hideCalls = 0;
        var gate = new BookmarkDeleteDialogCloseGate(
            () => open,
            () => uiOpen,
            () => false,
            _ => false,
            () => hideCalls += 1);

        Assert.False(gate.TryRequestHide());
        open = true;
        Assert.False(gate.TryRequestHide());
        Assert.Equal(0, hideCalls);

        var availableGate = new BookmarkDeleteDialogCloseGate(
            () => true,
            () => uiOpen,
            () => false,
            _ => false,
            () => hideCalls += 1);
        Assert.False(availableGate.TryRequestHide());
        Assert.Equal(0, hideCalls);
    }

    [Fact]
    public void Native_hide_exceptions_are_contained()
    {
        var gate = new BookmarkDeleteDialogCloseGate(
            () => true,
            () => true,
            () => true,
            _ => true,
            () => throw new COMException("dialog already closed"));

        Assert.True(gate.TryRequestHide());
    }

    [Fact]
    public void Non_ui_request_defers_control_state_read_until_dispatch()
    {
        Action? queued = null;
        int uiReads = 0;
        int hideCalls = 0;
        var gate = new BookmarkDeleteDialogCloseGate(
            () => true,
            () =>
            {
                uiReads += 1;
                if (uiReads > 0 && queued is null)
                    throw new InvalidOperationException(
                        "Dialog state was read before dispatch.");
                return true;
            },
            () => false,
            callback =>
            {
                queued = callback;
                return true;
            },
            () => hideCalls += 1);

        Assert.False(uiReads > 0);
        Assert.True(gate.TryRequestHide());
        Assert.Equal(0, uiReads);
        Assert.NotNull(queued);
        queued!();
        Assert.Equal(1, uiReads);
        Assert.Equal(1, hideCalls);
    }
}
