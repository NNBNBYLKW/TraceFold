using TraceFold.Media.Desktop.Interop;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Interop;

public sealed class ReadOnlyIpcViewModelTests
{
    [Fact]
    public async Task Explicit_enable_copy_and_revoke_do_not_put_the_token_in_status()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        var clipboard = new CapturingClipboard();
        var viewModel = new ReadOnlyIpcViewModel(
            harness.Service,
            clipboard,
            Strings());

        await viewModel.EnableCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsEnabled);
        Assert.True(
            viewModel.CopyConnectionInfoCommand.CanExecute(null));
        string token = harness.ConnectionToken();

        await viewModel.CopyConnectionInfoCommand.ExecuteAsync(null);
        string copied = Assert.IsType<string>(clipboard.Text);
        Assert.Contains(token, copied, StringComparison.Ordinal);
        Assert.DoesNotContain(token, viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain(token, viewModel.StatusText,
            StringComparison.Ordinal);

        await viewModel.RevokeCommand.ExecuteAsync(null);
        Assert.False(viewModel.IsEnabled);
        FakeListener listener = Assert.IsType<FakeListener>(
            harness.Listeners.Listener);
        Assert.Equal(1, listener.StopCount);
    }

    private static IUiStringProvider Strings() =>
        new InMemoryUiStringProvider(new Dictionary<string, string>(
            StringComparer.Ordinal)
        {
            [UiTextKey.ReadOnlyIpcDisabled] = "off",
            [UiTextKey.ReadOnlyIpcEnabledFormat] = "until {0}",
            [UiTextKey.ReadOnlyIpcUnavailable] = "unavailable",
            [UiTextKey.ReadOnlyIpcClosed] = "closed",
            [UiTextKey.ReadOnlyIpcBusy] = "busy",
            [UiTextKey.ReadOnlyIpcEnabled] = "enabled",
            [UiTextKey.ReadOnlyIpcAlreadyEnabled] = "already enabled",
            [UiTextKey.ReadOnlyIpcRevoked] = "revoked",
            [UiTextKey.ReadOnlyIpcCopySucceeded] = "copied",
            [UiTextKey.ReadOnlyIpcCopyFailed] = "copy failed",
            [UiTextKey.ReadOnlyIpcCancelled] = "cancelled",
            [UiTextKey.ReadOnlyIpcUnknownError] = "unknown",
            [UiTextKey.ReadOnlyIpcEnableFailedFormat] = "enable failed {0}",
            [UiTextKey.ReadOnlyIpcRevokeFailedFormat] = "revoke failed {0}",
            [UiTextKey.ReadOnlyIpcEndpointFormat] = "endpoint {0}",
            [UiTextKey.ReadOnlyIpcExpiresFormat] = "expires {0}"
        });

    private sealed class CapturingClipboard : IDiagnosticClipboardService
    {
        public string? Text { get; private set; }

        public Task<DiagnosticDesktopActionResult> CopyAsync(
            string text,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Text = text;
            return Task.FromResult(DiagnosticDesktopActionResult.Success());
        }
    }
}
