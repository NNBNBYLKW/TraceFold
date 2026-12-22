using TraceFold.Media.Desktop.Audio;

namespace TraceFold.Media.Desktop.Lifecycle;

public sealed class AudioTransportShutdown(
    AudioTransportController controller)
    : IAudioTransportShutdown
{
    private readonly AudioTransportController _controller =
        controller ?? throw new ArgumentNullException(nameof(controller));

    public void SealForShutdown() => _controller.SealForShutdown();

    public Task<Exception?> CloseForShutdownAsync(
        CancellationToken cancellationToken) =>
        _controller.CloseForShutdownAsync(cancellationToken);
}
