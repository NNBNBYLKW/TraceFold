using TraceFold.Media.Application.Audio;
using Windows.Media;

namespace TraceFold.Media.Desktop.Audio;

/// <summary>
/// Manual SMTC transport for the exact owned main window. This is independent of
/// the MediaPlayer command manager and never enumerates or controls another app.
/// </summary>
public sealed class WindowsSystemMediaTransportAdapter
    : ISystemMediaTransportAdapter
{
    private SystemMediaTransportControls? _controls;
    private bool _buttonSubscribed;
    private bool _positionSubscribed;
    private bool _initialized;
    private bool _timelinePublished;
    private bool _disposed;

    public event Action<AudioTransportRequest>? ControlRequested;

    public Task InitializeAsync(
        nint windowHandle,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_controls is not null)
        {
            if (_initialized)
            {
                return Task.CompletedTask;
            }
            return InitializeCoreAsync(_controls);
        }
        if (windowHandle == 0)
        {
            throw new InvalidOperationException(
                "audio.transport.window_unavailable");
        }

        _controls =
            SystemMediaTransportControlsInterop.GetForWindow(windowHandle);
        return InitializeCoreAsync(_controls);
    }

    public void Publish(AudioTransportPresentation presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        SystemMediaTransportControls controls = RequireControls();
        if (!_initialized)
        {
            throw new InvalidOperationException(
                "audio.transport.controls_not_initialized");
        }
        if (!presentation.IsReady || !presentation.HasCurrentTarget)
        {
            Exception? clearFailure = TryClearCore(controls);
            if (clearFailure is not null)
            {
                throw new InvalidOperationException(
                    "audio.transport.clear_failed",
                    clearFailure);
            }
            return;
        }

        controls.IsPlayEnabled = presentation.CanPlay;
        controls.IsPauseEnabled = presentation.CanPause;
        controls.IsNextEnabled = presentation.CanNext;
        controls.IsPreviousEnabled = presentation.CanPrevious;
        controls.IsStopEnabled = false;
        controls.IsRecordEnabled = false;
        controls.IsFastForwardEnabled = false;
        controls.IsRewindEnabled = false;
        controls.IsChannelUpEnabled = false;
        controls.IsChannelDownEnabled = false;
        controls.PlaybackStatus = PlaybackStatus(presentation.State);

        SystemMediaTransportControlsDisplayUpdater updater =
            controls.DisplayUpdater;
        updater.ClearAll();
        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title =
            SingleLine(presentation.Title);
        updater.MusicProperties.Artist =
            SingleLine(presentation.Artist);
        updater.MusicProperties.AlbumArtist = string.Empty;
        updater.MusicProperties.AlbumTitle =
            SingleLine(presentation.Album);
        updater.Update();

        if (presentation.CanSeek
            && presentation.Position is TimeSpan position
            && presentation.Duration is TimeSpan duration
            && position >= TimeSpan.Zero
            && duration > TimeSpan.Zero
            && position <= duration)
        {
            var timeline = new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = position,
                MaxSeekTime = duration,
                EndTime = duration
            };
            controls.UpdateTimelineProperties(timeline);
            _timelinePublished = true;
        }
        else if (_timelinePublished)
        {
            controls.IsEnabled = false;
            ResetTimeline(controls);
            _timelinePublished = false;
        }

        controls.IsEnabled = true;
    }

    public void Clear()
    {
        if (_controls is { } controls)
        {
            Exception? failure = TryClearCore(controls);
            if (failure is not null)
            {
                throw new InvalidOperationException(
                    "audio.transport.clear_failed",
                    failure);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }
        SystemMediaTransportControls? controls = _controls;
        if (controls is null)
        {
            _disposed = true;
            return ValueTask.CompletedTask;
        }

        Exception? failure = null;
        Exception? Attempt(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        if (_buttonSubscribed)
        {
            Exception? removeFailure = Attempt(
                () => controls.ButtonPressed -= OnButtonPressed);
            if (removeFailure is null)
            {
                _buttonSubscribed = false;
            }
            else
            {
                failure ??= removeFailure;
            }
        }
        if (_positionSubscribed)
        {
            Exception? removeFailure = Attempt(() =>
                controls.PlaybackPositionChangeRequested -=
                    OnPlaybackPositionChangeRequested);
            if (removeFailure is null)
            {
                _positionSubscribed = false;
            }
            else
            {
                failure ??= removeFailure;
            }
        }
        Exception? clearFailure = TryClearCore(controls);
        failure ??= clearFailure;
        if (failure is null)
        {
            _controls = null;
            _initialized = false;
            _disposed = true;
            ControlRequested = null;
        }
        else
        {
            throw new InvalidOperationException(
                "audio.transport.dispose_failed",
                failure);
        }
        return ValueTask.CompletedTask;
    }

    private void OnButtonPressed(
        SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        _ = sender;
        AudioTransportRequest? request = args.Button switch
        {
            SystemMediaTransportControlsButton.Play =>
                new(AudioTransportCommand.Play),
            SystemMediaTransportControlsButton.Pause =>
                new(AudioTransportCommand.Pause),
            SystemMediaTransportControlsButton.Next =>
                new(AudioTransportCommand.Next),
            SystemMediaTransportControlsButton.Previous =>
                new(AudioTransportCommand.Previous),
            _ => null
        };
        if (request is not null)
        {
            RaiseControlRequested(request);
        }
    }

    private void OnPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        _ = sender;
        TimeSpan position = args.RequestedPlaybackPosition;
        if (position >= TimeSpan.Zero)
        {
            RaiseControlRequested(new(
                AudioTransportCommand.Seek,
                position));
        }
    }

    private void RaiseControlRequested(AudioTransportRequest request)
    {
        Action<AudioTransportRequest>? observers = ControlRequested;
        if (observers is null)
        {
            return;
        }

        foreach (Action<AudioTransportRequest> observer in observers
            .GetInvocationList()
            .Cast<Action<AudioTransportRequest>>())
        {
            try
            {
                observer(request);
            }
            catch
            {
                // WinRT event callbacks must not be faulted by app consumers.
            }
        }
    }

    private Task InitializeCoreAsync(
        SystemMediaTransportControls controls)
    {
        Exception? failure = null;
        void Attempt(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        if (!_buttonSubscribed)
        {
            _buttonSubscribed = true;
            Attempt(() => controls.ButtonPressed += OnButtonPressed);
        }
        if (!_positionSubscribed)
        {
            _positionSubscribed = true;
            Attempt(() =>
                controls.PlaybackPositionChangeRequested +=
                    OnPlaybackPositionChangeRequested);
        }
        Attempt(() => controls.IsPlayEnabled = false);
        Attempt(() => controls.IsPauseEnabled = false);
        Attempt(() => controls.IsNextEnabled = false);
        Attempt(() => controls.IsPreviousEnabled = false);
        Attempt(() => controls.IsStopEnabled = false);
        Attempt(() => controls.IsRecordEnabled = false);
        Attempt(() => controls.IsFastForwardEnabled = false);
        Attempt(() => controls.IsRewindEnabled = false);
        Attempt(() => controls.IsChannelUpEnabled = false);
        Attempt(() => controls.IsChannelDownEnabled = false);
        Attempt(() =>
            controls.PlaybackStatus = MediaPlaybackStatus.Closed);
        Attempt(() => controls.IsEnabled = false);

        if (failure is not null)
        {
            throw new InvalidOperationException(
                "audio.transport.initialize_failed",
                failure);
        }
        _initialized = true;
        return Task.CompletedTask;
    }

    private Exception? TryClearCore(
        SystemMediaTransportControls controls)
    {
        Exception? failure = null;
        void Attempt(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        Attempt(() => controls.IsPlayEnabled = false);
        Attempt(() => controls.IsPauseEnabled = false);
        Attempt(() => controls.IsNextEnabled = false);
        Attempt(() => controls.IsPreviousEnabled = false);
        Attempt(() => controls.IsStopEnabled = false);
        Attempt(() => controls.IsRecordEnabled = false);
        Attempt(() => controls.IsFastForwardEnabled = false);
        Attempt(() => controls.IsRewindEnabled = false);
        Attempt(() => controls.IsChannelUpEnabled = false);
        Attempt(() => controls.IsChannelDownEnabled = false);
        Attempt(() =>
            controls.PlaybackStatus = MediaPlaybackStatus.Closed);
        Exception? timelineFailure = null;
        if (_timelinePublished)
        {
            try
            {
                ResetTimeline(controls);
                _timelinePublished = false;
            }
            catch (Exception exception)
            {
                timelineFailure = exception;
                failure ??= exception;
            }
        }
        Attempt(() => controls.DisplayUpdater.ClearAll());
        Attempt(() =>
            controls.DisplayUpdater.Type = MediaPlaybackType.Music);
        Attempt(() => controls.DisplayUpdater.Update());
        Attempt(() => controls.IsEnabled = false);
        _ = timelineFailure;
        return failure;
    }

    private static void ResetTimeline(
        SystemMediaTransportControls controls)
    {
        // SMTC has no explicit clear-timeline method. A zero seek window revokes
        // the previously published seek range while the app model remains Unknown.
        controls.UpdateTimelineProperties(
            new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = TimeSpan.Zero,
                MaxSeekTime = TimeSpan.Zero,
                EndTime = TimeSpan.Zero
            });
    }

    private SystemMediaTransportControls RequireControls() =>
        _controls ?? throw new InvalidOperationException(
            "audio.transport.controls_unavailable");

    private static MediaPlaybackStatus PlaybackStatus(
        AudioPlaybackState state) =>
        state switch
        {
            AudioPlaybackState.Playing => MediaPlaybackStatus.Playing,
            AudioPlaybackState.Buffering => MediaPlaybackStatus.Changing,
            AudioPlaybackState.Paused => MediaPlaybackStatus.Paused,
            AudioPlaybackState.Closed
                or AudioPlaybackState.Failed
                or AudioPlaybackState.ReleaseUnknown =>
                MediaPlaybackStatus.Closed,
            _ => MediaPlaybackStatus.Stopped
        };

    private static string SingleLine(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
