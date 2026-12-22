using Microsoft.UI.System;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TraceFold.Media.Desktop.Reading;

internal interface IEBookReaderThemeNotificationSource
{
    void Subscribe(Action onChanged);

    void Unsubscribe(Action onChanged);
}

internal interface IEBookReaderHighContrastSource
{
    bool TryGetHighContrast(out bool enabled);
}

internal interface IEBookReaderSystemColorSource
    : IEBookReaderThemeNotificationSource
{
    bool TryGetHighContrastColors(
        out Color background,
        out Color foreground);
}

internal sealed class EBookReaderSystemThemeNotifications : IDisposable
{
    private readonly IEBookReaderHighContrastSource? _highContrast;
    private readonly IEBookReaderSystemColorSource? _systemColors;
    private readonly Action _onChanged;
    private readonly Action _onSourceChanged;
    private readonly Action<string, Exception> _reportFailure;
    private bool _systemColorsSubscribed;
    private int _callbacksEnabled;

    private EBookReaderSystemThemeNotifications(
        IEBookReaderHighContrastSource? highContrast,
        IEBookReaderSystemColorSource? systemColors,
        Action onChanged,
        Action<string, Exception> reportFailure)
    {
        _highContrast = highContrast;
        _systemColors = systemColors;
        _onChanged = onChanged
            ?? throw new ArgumentNullException(nameof(onChanged));
        _onSourceChanged = OnSourceChanged;
        _reportFailure = reportFailure
            ?? throw new ArgumentNullException(nameof(reportFailure));
    }

    public static EBookReaderSystemThemeNotifications Create(
        Func<IEBookReaderHighContrastSource>? highContrastFactory,
        Func<IEBookReaderSystemColorSource>? systemColorFactory,
        Action onChanged,
        Action<string, Exception> reportFailure)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        ArgumentNullException.ThrowIfNull(reportFailure);

        IEBookReaderHighContrastSource? highContrast = null;
        if (highContrastFactory is not null)
        {
            try
            {
                highContrast = highContrastFactory();
            }
            catch (Exception error)
            {
                reportFailure(
                    "LibraryEBookReaderHighContrastSourceUnavailable",
                    error);
            }
        }

        IEBookReaderSystemColorSource? systemColors = null;
        if (systemColorFactory is not null)
        {
            try
            {
                systemColors = systemColorFactory();
            }
            catch (Exception error)
            {
                reportFailure(
                    "LibraryEBookReaderSystemColorSourceUnavailable",
                    error);
            }
        }

        return new EBookReaderSystemThemeNotifications(
            highContrast,
            systemColors,
            onChanged,
            reportFailure);
    }

    public void Attach()
    {
        if (_systemColors is not null && !_systemColorsSubscribed)
        {
            try
            {
                _systemColors.Subscribe(_onSourceChanged);
                _systemColorsSubscribed = true;
            }
            catch (Exception error)
            {
                _reportFailure(
                    "LibraryEBookReaderSystemColorSubscribeFailed",
                    error);
            }
        }

        Volatile.Write(
            ref _callbacksEnabled,
            _systemColorsSubscribed ? 1 : 0);
    }

    public void Detach()
    {
        Volatile.Write(ref _callbacksEnabled, 0);

        if (_systemColors is not null && _systemColorsSubscribed)
        {
            try
            {
                _systemColors.Unsubscribe(_onSourceChanged);
            }
            catch (Exception error)
            {
                _reportFailure(
                    "LibraryEBookReaderSystemColorUnsubscribeFailed",
                    error);
            }
            finally
            {
                _systemColorsSubscribed = false;
            }
        }
    }

    public bool? TryGetHighContrast()
    {
        if (_highContrast is null)
        {
            return null;
        }

        try
        {
            return _highContrast.TryGetHighContrast(out bool enabled)
                ? enabled
                : null;
        }
        catch (Exception error)
        {
            _reportFailure(
                "LibraryEBookReaderHighContrastReadFailed",
                error);
            return null;
        }
    }

    public bool TryGetHighContrastColors(
        out Color background,
        out Color foreground)
    {
        background = default;
        foreground = default;
        if (_systemColors is null)
        {
            return false;
        }

        try
        {
            return _systemColors.TryGetHighContrastColors(
                out background,
                out foreground);
        }
        catch (Exception error)
        {
            background = default;
            foreground = default;
            _reportFailure(
                "LibraryEBookReaderSystemColorReadFailed",
                error);
            return false;
        }
    }

    public void Dispose() => Detach();

    private void OnSourceChanged()
    {
        if (Volatile.Read(ref _callbacksEnabled) != 0)
        {
            _onChanged();
        }
    }
}

internal sealed class WindowThemeSettingsHighContrastSource
    : IEBookReaderHighContrastSource
{
    private readonly Func<bool> _readHighContrast;

    public WindowThemeSettingsHighContrastSource(
        ThemeSettings settings)
        : this(
            () => (settings
                ?? throw new ArgumentNullException(nameof(settings)))
                .HighContrast)
    {
    }

    internal WindowThemeSettingsHighContrastSource(
        Func<bool> readHighContrast)
    {
        _readHighContrast = readHighContrast
            ?? throw new ArgumentNullException(nameof(readHighContrast));
    }

    public bool TryGetHighContrast(out bool enabled)
    {
        enabled = _readHighContrast();
        return true;
    }

}

internal sealed class UiSettingsHighContrastColorSource
    : IEBookReaderSystemColorSource
{
    private readonly UISettings _settings;
    private Action? _onChanged;

    public UiSettingsHighContrastColorSource(UISettings settings)
    {
        _settings = settings
            ?? throw new ArgumentNullException(nameof(settings));
    }

    public bool TryGetHighContrastColors(
        out Color background,
        out Color foreground)
    {
        background = _settings.GetColorValue(UIColorType.Background);
        foreground = _settings.GetColorValue(UIColorType.Foreground);
        return true;
    }

    public void Subscribe(Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        if (_onChanged is not null)
        {
            throw new InvalidOperationException(
                "UISettings notification is already subscribed.");
        }

        _onChanged = onChanged;
        try
        {
            _settings.ColorValuesChanged += OnColorValuesChanged;
        }
        catch
        {
            _onChanged = null;
            throw;
        }
    }

    public void Unsubscribe(Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        if (!Equals(_onChanged, onChanged))
        {
            return;
        }

        try
        {
            _settings.ColorValuesChanged -= OnColorValuesChanged;
        }
        finally
        {
            _onChanged = null;
        }
    }

    private void OnColorValuesChanged(UISettings sender, object args)
    {
        _ = sender;
        _ = args;
        _onChanged?.Invoke();
    }
}
