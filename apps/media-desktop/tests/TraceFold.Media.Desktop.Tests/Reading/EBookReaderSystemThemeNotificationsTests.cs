using System.Runtime.InteropServices;
using TraceFold.Media.Desktop.Reading;
using Windows.UI;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderSystemThemeNotificationsTests
{
    [Fact]
    public void High_contrast_factory_failure_preserves_system_color_source()
    {
        var systemColors = new FakeSystemColorSource();
        var failures = new List<(string EventName, Exception Error)>();
        int changed = 0;

        using EBookReaderSystemThemeNotifications notifications =
            EBookReaderSystemThemeNotifications.Create(
                () => throw CreateNotFoundComException(),
                () => systemColors,
                () => changed += 1,
                (eventName, error) =>
                    failures.Add((eventName, error)));

        Exception? error = Record.Exception(notifications.Attach);
        systemColors.Fire();

        Assert.Null(error);
        Assert.Equal(1, systemColors.SubscribeCallCount);
        Assert.Equal(1, changed);
        Assert.Equal(
            "LibraryEBookReaderHighContrastSourceUnavailable",
            Assert.Single(failures).EventName);
        Assert.Equal(
            unchecked((int)0x80070490),
            Assert.Single(failures).Error.HResult);
    }

    [Fact]
    public void Detach_continues_after_first_failure_and_rejects_late_callbacks()
    {
        var highContrast = new FakeHighContrastSource();
        var systemColors = new FakeSystemColorSource
        {
            UnsubscribeException = CreateNotFoundComException()
        };
        var failures = new List<(string EventName, Exception Error)>();
        int changed = 0;
        using EBookReaderSystemThemeNotifications notifications =
            Create(
                highContrast,
                systemColors,
                failures,
                () => changed += 1);
        notifications.Attach();
        systemColors.Fire();
        Assert.Equal(1, changed);

        Exception? error = Record.Exception(notifications.Detach);
        systemColors.Fire();

        Assert.Null(error);
        Assert.Equal(1, systemColors.UnsubscribeCallCount);
        Assert.Equal(1, changed);
        Assert.Equal(
            "LibraryEBookReaderSystemColorUnsubscribeFailed",
            Assert.Single(failures).EventName);
    }

    [Fact]
    public void Attach_and_detach_use_the_same_cached_callback_delegate()
    {
        var highContrast = new FakeHighContrastSource();
        var systemColors = new IdentityBoundSystemColorSource();
        var failures = new List<(string EventName, Exception Error)>();
        using EBookReaderSystemThemeNotifications notifications =
            EBookReaderSystemThemeNotifications.Create(
                () => highContrast,
                () => systemColors,
                () => { },
                (eventName, error) =>
                    failures.Add((eventName, error)));
        notifications.Attach();

        Exception? error = Record.Exception(notifications.Detach);

        Assert.Null(error);
        Assert.True(systemColors.ReceivedSameDelegate);
        Assert.Empty(failures);
    }

    [Fact]
    public void Unavailable_high_contrast_and_system_colors_fail_closed()
    {
        var highContrast = new FakeHighContrastSource
        {
            ReadException = CreateNotFoundComException()
        };
        var systemColors = new FakeSystemColorSource
        {
            ReadException = CreateNotFoundComException()
        };
        var failures = new List<(string EventName, Exception Error)>();
        using EBookReaderSystemThemeNotifications notifications =
            Create(highContrast, systemColors, failures);
        notifications.Attach();

        bool? highContrastValue =
            notifications.TryGetHighContrast();
        bool hasColors =
            notifications.TryGetHighContrastColors(
                out Color background,
                out Color foreground);

        Assert.Null(highContrastValue);
        Assert.False(hasColors);
        Assert.Equal(default, background);
        Assert.Equal(default, foreground);
        Assert.Equal(2, failures.Count);
        Assert.Contains(
            failures,
            failure => failure.EventName
                == "LibraryEBookReaderHighContrastReadFailed");
        Assert.Contains(
            failures,
            failure => failure.EventName
                == "LibraryEBookReaderSystemColorReadFailed");
    }

    [Fact]
    public void Available_sources_report_values_and_changes()
    {
        var highContrast = new FakeHighContrastSource
        {
            Enabled = true
        };
        var systemColors = new FakeSystemColorSource
        {
            Background = Color.FromArgb(255, 1, 2, 3),
            Foreground = Color.FromArgb(255, 250, 251, 252)
        };
        var failures = new List<(string EventName, Exception Error)>();
        int changed = 0;
        using EBookReaderSystemThemeNotifications notifications =
            Create(
                highContrast,
                systemColors,
                failures,
                () => changed += 1);
        notifications.Attach();

        Assert.True(notifications.TryGetHighContrast());
        Assert.True(
            notifications.TryGetHighContrastColors(
                out Color background,
                out Color foreground));
        systemColors.Fire();

        Assert.True(systemColors.SubscribeCallCount == 1);
        Assert.Equal(systemColors.Background, background);
        Assert.Equal(systemColors.Foreground, foreground);
        Assert.Equal(1, changed);
        Assert.Empty(failures);
    }

    [Fact]
    public void Window_theme_settings_source_reads_high_contrast_value()
    {
        var source = new WindowThemeSettingsHighContrastSource(() => true);

        bool read = source.TryGetHighContrast(out bool enabled);

        Assert.True(read);
        Assert.True(enabled);
    }

    private static EBookReaderSystemThemeNotifications Create(
        FakeHighContrastSource highContrast,
        FakeSystemColorSource systemColors,
        List<(string EventName, Exception Error)> failures,
        Action? onChanged = null) =>
        EBookReaderSystemThemeNotifications.Create(
            () => highContrast,
            () => systemColors,
            onChanged ?? (() => { }),
            (eventName, error) =>
                failures.Add((eventName, error)));

    private static COMException CreateNotFoundComException() =>
        new(
            "The requested accessibility setting is unavailable.",
            unchecked((int)0x80070490));

    private class FakeThemeNotificationSource
    {
        private Action? _onChanged;

        public Exception? SubscribeException { get; set; }

        public Exception? UnsubscribeException { get; set; }

        public int SubscribeCallCount { get; private set; }

        public int UnsubscribeCallCount { get; private set; }

        public void Subscribe(Action onChanged)
        {
            SubscribeCallCount += 1;
            if (SubscribeException is not null)
            {
                throw SubscribeException;
            }

            _onChanged = onChanged;
        }

        public void Unsubscribe(Action onChanged)
        {
            UnsubscribeCallCount += 1;
            if (UnsubscribeException is not null)
            {
                throw UnsubscribeException;
            }

            if (ReferenceEquals(_onChanged, onChanged))
            {
                _onChanged = null;
            }
        }

        public void Fire() => _onChanged?.Invoke();
    }

    private sealed class FakeHighContrastSource
        : IEBookReaderHighContrastSource
    {
        public bool Enabled { get; set; }

        public Exception? ReadException { get; set; }

        public bool TryGetHighContrast(out bool enabled)
        {
            if (ReadException is not null)
            {
                throw ReadException;
            }

            enabled = Enabled;
            return true;
        }
    }

    private sealed class FakeSystemColorSource
        : FakeThemeNotificationSource, IEBookReaderSystemColorSource
    {
        public Color Background { get; set; }

        public Color Foreground { get; set; }

        public Exception? ReadException { get; set; }

        public bool TryGetHighContrastColors(
            out Color background,
            out Color foreground)
        {
            if (ReadException is not null)
            {
                throw ReadException;
            }

            background = Background;
            foreground = Foreground;
            return true;
        }

        void IEBookReaderThemeNotificationSource.Subscribe(
            Action onChanged) => Subscribe(onChanged);

        void IEBookReaderThemeNotificationSource.Unsubscribe(
            Action onChanged) => Unsubscribe(onChanged);
    }

    private sealed class IdentityBoundSystemColorSource
        : IEBookReaderSystemColorSource
    {
        private Action? _subscribed;

        public bool ReceivedSameDelegate { get; private set; }

        public bool TryGetHighContrastColors(
            out Color background,
            out Color foreground)
        {
            background = default;
            foreground = default;
            return true;
        }

        public void Subscribe(Action onChanged) =>
            _subscribed = onChanged;

        public void Unsubscribe(Action onChanged)
        {
            ReceivedSameDelegate =
                ReferenceEquals(_subscribed, onChanged);
            if (!ReceivedSameDelegate)
            {
                throw new InvalidOperationException(
                    "The exact theme callback delegate was not preserved.");
            }

            _subscribed = null;
        }
    }
}
