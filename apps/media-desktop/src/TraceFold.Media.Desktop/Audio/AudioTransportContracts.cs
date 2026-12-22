using TraceFold.Media.Application.Audio;

namespace TraceFold.Media.Desktop.Audio;

public sealed record AudioTransportRequest(
    AudioTransportCommand Command,
    TimeSpan? Position = null);

public sealed record AudioTransportPresentation(
    bool IsReady,
    bool HasCurrentTarget,
    string Title,
    string? Artist,
    string? Album,
    AudioPlaybackState State,
    TimeSpan? Position,
    TimeSpan? Duration,
    bool CanPlay,
    bool CanPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek);

public sealed record AudioTransportPublication(
    AudioTransportPresentation Presentation,
    AudioTransportTicket? Ticket);

public interface IAudioTransportSource
{
    event Action? TransportPresentationChanged;

    AudioTransportTicket? CaptureTransportTicket();

    AudioTransportPresentation GetTransportPresentation();

    AudioTransportPublication CaptureTransportPublication();

    void SetTransportStatus(string? message);

    void SealTransportPresentation();

    Task DrainTransportPresentationAsync(CancellationToken cancellationToken);

    Task ExecuteTransportCommandAsync(
        AudioTransportTicket ticket,
        AudioTransportAdmission admission,
        AudioTransportRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// The Windows implementation owns one manually configured SMTC instance for the
/// exact main HWND. It never creates a MediaPlayer or enumerates another app.
/// </summary>
public interface ISystemMediaTransportAdapter : IAsyncDisposable
{
    event Action<AudioTransportRequest>? ControlRequested;

    Task InitializeAsync(nint windowHandle, CancellationToken cancellationToken);

    void Publish(AudioTransportPresentation presentation);

    void Clear();
}

public interface IAudioTransportShutdown
{
    void SealForShutdown();

    Task<Exception?> CloseForShutdownAsync(CancellationToken cancellationToken);
}
