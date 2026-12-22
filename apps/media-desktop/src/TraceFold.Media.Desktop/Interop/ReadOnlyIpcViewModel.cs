using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Interop;

public sealed partial class ReadOnlyIpcViewModel : ObservableObject
{
    private readonly ReadOnlyIpcAccessService _access;
    private readonly IDiagnosticClipboardService _clipboard;
    private readonly IUiStringProvider _strings;
    private ReadOnlyIpcStatus _status;

    public ReadOnlyIpcViewModel(
        ReadOnlyIpcAccessService access,
        IDiagnosticClipboardService clipboard,
        IUiStringProvider strings)
    {
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _clipboard = clipboard
            ?? throw new ArgumentNullException(nameof(clipboard));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _status = access.Status;
        EnableCommand = new AsyncRelayCommand(
            EnableAsync,
            CanEnable);
        RevokeCommand = new AsyncRelayCommand(
            RevokeAsync,
            CanRevoke);
        CopyConnectionInfoCommand = new AsyncRelayCommand(
            CopyConnectionInfoAsync,
            CanCopyConnectionInfo);
        ApplyStatus();
    }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EndpointText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ExpiresAtText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    public IAsyncRelayCommand EnableCommand { get; }
    public IAsyncRelayCommand RevokeCommand { get; }
    public IAsyncRelayCommand CopyConnectionInfoCommand { get; }

    public bool IsAvailable => _status.Available;
    public bool IsEnabled => _status.Enabled;

    public void Refresh()
    {
        _status = _access.Status;
        ApplyStatus();
    }

    private bool CanEnable() =>
        !IsBusy && _status.Available && !_status.Enabled;

    private bool CanRevoke() =>
        !IsBusy && _status.Available && _status.Enabled;

    private bool CanCopyConnectionInfo() =>
        !IsBusy && _status.Available && _status.Enabled;

    private async Task EnableAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            ReadOnlyIpcEnableResult result = await _access.EnableAsync(
                cancellationToken);
            Refresh();
            StatusMessage = result.State switch
            {
                ReadOnlyIpcEnableState.Enabled =>
                    _strings.Get(UiTextKey.ReadOnlyIpcEnabled),
                ReadOnlyIpcEnableState.AlreadyEnabled =>
                    _strings.Get(UiTextKey.ReadOnlyIpcAlreadyEnabled),
                ReadOnlyIpcEnableState.Unavailable =>
                    _strings.Get(UiTextKey.ReadOnlyIpcUnavailable),
                ReadOnlyIpcEnableState.Busy =>
                    _strings.Get(UiTextKey.ReadOnlyIpcBusy),
                _ => FormatFailure(
                    UiTextKey.ReadOnlyIpcEnableFailedFormat,
                    result.ErrorCode)
            };
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.ReadOnlyIpcCancelled);
        }
        catch (Exception)
        {
            StatusMessage = FormatFailure(
                UiTextKey.ReadOnlyIpcEnableFailedFormat,
                errorCode: null);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RevokeAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            ReadOnlyIpcActionState result =
                await _access.DisableAsync(cancellationToken);
            Refresh();
            StatusMessage = result.Succeeded
                ? _strings.Get(UiTextKey.ReadOnlyIpcRevoked)
                : FormatFailure(
                    UiTextKey.ReadOnlyIpcRevokeFailedFormat,
                    result.ErrorCode);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.ReadOnlyIpcCancelled);
        }
        catch (Exception)
        {
            StatusMessage = FormatFailure(
                UiTextKey.ReadOnlyIpcRevokeFailedFormat,
                errorCode: null);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CopyConnectionInfoAsync(
        CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            if (!_access.TryCreateConnectionInfoText(out string text))
            {
                Refresh();
                StatusMessage = _strings.Get(
                    UiTextKey.ReadOnlyIpcCopyFailed);
                return;
            }

            DiagnosticDesktopActionResult result =
                await _clipboard.CopyAsync(text, cancellationToken);
            StatusMessage = result.Succeeded
                ? _strings.Get(UiTextKey.ReadOnlyIpcCopySucceeded)
                : _strings.Get(UiTextKey.ReadOnlyIpcCopyFailed);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.ReadOnlyIpcCancelled);
        }
        catch (Exception)
        {
            StatusMessage = _strings.Get(UiTextKey.ReadOnlyIpcCopyFailed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyStatus()
    {
        StatusText = _status switch
        {
            { Availability: ReadOnlyIpcAvailability.Closed } =>
                _strings.Get(UiTextKey.ReadOnlyIpcClosed),
            { Availability: ReadOnlyIpcAvailability.LegacyUnavailable } =>
                _strings.Get(UiTextKey.ReadOnlyIpcUnavailable),
            { Enabled: true, ExpiresAtUtc: DateTimeOffset expires } =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.ReadOnlyIpcEnabledFormat),
                    expires.ToLocalTime().ToString(
                        "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.CurrentCulture)),
            _ => _strings.Get(UiTextKey.ReadOnlyIpcDisabled)
        };
        EndpointText = _status.Enabled && _status.Endpoint is not null
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ReadOnlyIpcEndpointFormat),
                _status.Endpoint)
            : string.Empty;
        ExpiresAtText = _status.Enabled
            && _status.ExpiresAtUtc is DateTimeOffset expiresAt
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.ReadOnlyIpcExpiresFormat),
                    expiresAt.ToLocalTime().ToString(
                        "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.CurrentCulture))
                : string.Empty;
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(IsEnabled));
        NotifyCommandStates();
    }

    private string FormatFailure(string formatKey, string? errorCode) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(formatKey),
            errorCode ?? _strings.Get(UiTextKey.ReadOnlyIpcUnknownError));

    private void NotifyCommandStates()
    {
        EnableCommand.NotifyCanExecuteChanged();
        RevokeCommand.NotifyCanExecuteChanged();
        CopyConnectionInfoCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        NotifyCommandStates();
    }
}
