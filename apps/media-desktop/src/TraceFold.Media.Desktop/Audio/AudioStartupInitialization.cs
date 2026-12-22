using TraceFold.Media.Application.Startup;

namespace TraceFold.Media.Desktop.Audio;

internal sealed class AudioStartupAdmission
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private bool _closing;

    public async Task RunAsync(
        Func<CancellationToken, Task> initializeAudio)
    {
        ArgumentNullException.ThrowIfNull(initializeAudio);
        Task initialization;
        lock (_sync)
        {
            if (_closing)
                return;
            // Resolve the singleton and start its initialization while close
            // admission is still open. Later close cancels the same token.
            initialization = initializeAudio(_lifetime.Token);
        }
        await initialization;
    }

    public Exception? BeginClosing()
    {
        lock (_sync)
        {
            if (_closing)
                return null;
            _closing = true;
        }
        try
        {
            _lifetime.Cancel();
            return null;
        }
        catch (Exception failure)
        {
            return failure;
        }
    }
}

internal static class AudioStartupInitialization
{
    public static async Task InitializeWhenReadyAsync(
        IStartupCoordinator startupCoordinator,
        AudioStartupAdmission admission,
        Func<CancellationToken, Task> initializeAudio,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startupCoordinator);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(initializeAudio);

        await startupCoordinator.InitializeAsync(cancellationToken);
        if (startupCoordinator.Current.State == StartupState.Ready)
            await admission.RunAsync(
                token => initializeAudio(token));
    }
}
