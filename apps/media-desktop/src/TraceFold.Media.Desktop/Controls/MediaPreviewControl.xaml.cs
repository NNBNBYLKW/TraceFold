using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Desktop.Services;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace TraceFold.Media.Desktop.Controls;

public sealed partial class MediaPreviewControl : UserControl
{
    public static readonly DependencyProperty DescriptorProperty =
        DependencyProperty.Register(
            nameof(Descriptor),
            typeof(PreviewDescriptor),
            typeof(MediaPreviewControl),
            new PropertyMetadata(null, OnDescriptorChanged));

    public static readonly DependencyProperty OperationCoordinatorProperty =
        DependencyProperty.Register(
            nameof(OperationCoordinator),
            typeof(IMediaOperationCoordinator),
            typeof(MediaPreviewControl),
            new PropertyMetadata(null, OnOperationCoordinatorChanged));

    public static readonly DependencyProperty ReadLeaseProperty =
        DependencyProperty.Register(
            nameof(ReadLease),
            typeof(IPreviewReadLease),
            typeof(MediaPreviewControl),
            new PropertyMetadata(null, OnReadLeaseChanged));

    private readonly SemaphoreSlim _changeGate = new(1, 1);
    private long _generation;
    private CancellationTokenSource? _requestCancellation;
    private IMediaOperationLease? _operationLease;
    private readonly MediaPreviewReadLeaseOwner _readLeaseOwner = new();
    private readonly MediaPreviewLeaseCancellation _leaseCancellation = new();
    private ExceptionRoutedEventHandler? _imageFailedHandler;
    private MediaSource? _mediaSource;
    private MediaPlayer? _mediaPlayer;
    private IRandomAccessStream? _mediaStream;
    private FileStream? _mediaFile;
    private bool _loaded;

    private IPreviewReadLease? _readLease => _readLeaseOwner.Applied;

    public MediaPreviewControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public PreviewDescriptor? Descriptor
    {
        get => (PreviewDescriptor?)GetValue(DescriptorProperty);
        set => SetValue(DescriptorProperty, value);
    }

    public IMediaOperationCoordinator? OperationCoordinator
    {
        get => (IMediaOperationCoordinator?)GetValue(
            OperationCoordinatorProperty);
        set => SetValue(OperationCoordinatorProperty, value);
    }

    public IPreviewReadLease? ReadLease
    {
        get => (IPreviewReadLease?)GetValue(ReadLeaseProperty);
        set => SetValue(ReadLeaseProperty, value);
    }

    private static void OnDescriptorChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        _ = args;
        ((MediaPreviewControl)sender).QueueApplyDescriptor();
    }

    private static void OnOperationCoordinatorChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        _ = args;
        ((MediaPreviewControl)sender).QueueApplyDescriptor();
    }

    private static void OnReadLeaseChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (MediaPreviewControl)sender;
        if (args.OldValue is IPreviewReadLease previousLease
            && !ReferenceEquals(control._readLease, previousLease))
        {
            _ = control.ReleaseUnappliedReadLeaseAsync(previousLease);
        }
        control.QueueApplyDescriptor();
    }

    private async Task ReleaseUnappliedReadLeaseAsync(
        IPreviewReadLease lease)
    {
        await _changeGate.WaitAsync();
        try
        {
            // A transition can race the application of the previous binding.
            // Once that lease owns the presentation, only the normal resource
            // release path may retire it.
            await _readLeaseOwner.RetireUnappliedAsync(lease);
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "MediaPreviewUnappliedReadLeaseReleaseFailed");
        }
        finally
        {
            _changeGate.Release();
        }
    }

    public async Task StopAsync()
    {
        await StopForGenerationAsync(
            Volatile.Read(ref _generation));
    }

    public async Task<bool> StopIfOwnedByAsync(
        Guid assetId,
        IPreviewReadLease? expectedReadLease,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A preview asset id is required.",
                nameof(assetId));
        }

        await _changeGate.WaitAsync(cancellationToken);
        try
        {
            IPreviewReadLease? currentReadLease =
                _readLease ?? ReadLease;
            Guid? currentAssetId =
                currentReadLease?.ReadUse.AssetId
                ?? Descriptor?.AssetId;
            if (expectedReadLease is not null)
            {
                if (!ReferenceEquals(
                    currentReadLease,
                    expectedReadLease))
                {
                    return false;
                }
                if (currentAssetId is not null
                    && currentAssetId != assetId)
                {
                    return false;
                }
            }
            else
            {
                if (currentAssetId is null)
                {
                    return true;
                }
                return false;
            }

            await ReleasePresentationAsync();
            ShowEmpty();
            await _readLeaseOwner.RetryRetiredAsync();
            return true;
        }
        finally
        {
            _changeGate.Release();
        }
    }

    private async Task StopForGenerationAsync(
        long expectedGeneration)
    {
        long stopGeneration = checked(expectedGeneration + 1);
        if (Interlocked.CompareExchange(
                ref _generation,
                stopGeneration,
                expectedGeneration) != expectedGeneration)
        {
            return;
        }

        CancellationTokenSource? request = Interlocked.Exchange(
            ref _requestCancellation,
            null);
        Exception? firstFailure = TryCancel(request);
        try
        {
            await _changeGate.WaitAsync();
            try
            {
                if (Volatile.Read(ref _generation) == stopGeneration)
                {
                    try
                    {
                        await ReleasePresentationAsync();
                        ShowEmpty();
                    }
                    catch (Exception exception)
                    {
                        firstFailure ??= exception;
                    }
                }

                try
                {
                    await _readLeaseOwner.RetryRetiredAsync();
                }
                catch (Exception exception)
                {
                    firstFailure ??= exception;
                }
            }
            finally
            {
                _changeGate.Release();
            }
        }
        finally
        {
            request?.Dispose();
        }
        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _loaded = true;
        QueueApplyDescriptor();
    }

    private async void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _loaded = false;
        try
        {
            await StopAsync();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "MediaPreviewUnloadStopFailed");
        }
    }

    private void QueueApplyDescriptor()
    {
        long generation = Interlocked.Increment(ref _generation);
        var request = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(
            ref _requestCancellation,
            request);
        Exception? cancellationFailure = TryCancel(previous);
        if (cancellationFailure is not null)
        {
            Log.Error(
                cancellationFailure,
                "MediaPreviewSupersedeCancelFailed");
        }
        previous?.Dispose();
        _ = ApplyDescriptorAsync(generation, request);
    }

    private async Task ApplyDescriptorAsync(
        long generation,
        CancellationTokenSource request)
    {
        await _changeGate.WaitAsync();
        try
        {
            IPreviewReadLease? readLease = ReadLease;
            await ReleasePresentationAsync(readLease);
            if (generation != Volatile.Read(ref _generation)
                || !_loaded)
            {
                return;
            }

            ResetPresentation();
            PreviewDescriptor? descriptor =
                readLease?.Descriptor ?? Descriptor;
            if (descriptor is null)
                return;
            if (readLease is not null)
                _readLeaseOwner.SetApplied(readLease);

            FallbackIcon.Glyph = descriptor.MediaKind switch
            {
                MediaKind.Video => "\uE714",
                MediaKind.Comic => "\uE736",
                MediaKind.Audio => "\uE8D6",
                MediaKind.EBook => "\uE82D",
                _ => "\uEB9F"
            };
            if (!descriptor.Exists)
            {
                await ReleasePresentationAsync();
                ShowFailure();
                return;
            }

            CancellationToken token;
            if (readLease is not null)
            {
                readLease.EnsureActive();
                token = readLease is IPreviewReadLeaseCancellation tracked
                    ? tracked.CancellationToken
                    : request.Token;
            }
            else
            {
                IMediaOperationCoordinator? coordinator =
                    OperationCoordinator;
                if (coordinator is null)
                {
                    ShowFailure();
                    return;
                }

                _operationLease = coordinator.Begin(request.Token);
                token = _operationLease.CancellationToken;
            }
            _leaseCancellation.Bind(
                token,
                () => DispatcherQueue.TryEnqueue(
                    () => _ = StopFromLeaseAsync(generation)));
            if (descriptor.MediaKind == MediaKind.Image)
            {
                BitmapImage image = await LoadImageAsync(
                    descriptor.TrustedFullPath);
                token.ThrowIfCancellationRequested();
                if (generation != Volatile.Read(ref _generation))
                    return;

                readLease?.EnsureActive();
                TrackImageFailure(generation);
                FallbackPanel.Visibility = Visibility.Collapsed;
                ImagePreview.Source = image;
                ImagePreview.Visibility = Visibility.Visible;
            }
            else if (descriptor.MediaKind == MediaKind.Video)
            {
                await ShowVideoAsync(
                    descriptor.TrustedFullPath,
                    token,
                    generation);
                readLease?.EnsureActive();
            }
            else
            {
                await ReleasePresentationAsync();
                ShowFailure();
            }
        }
        catch (OperationCanceledException)
            when (request.IsCancellationRequested
                || _operationLease?.CancellationToken
                    .IsCancellationRequested == true
                || _readLease is not null)
        {
            try
            {
                await ReleasePresentationAsync();
            }
            catch (Exception exception)
            {
                Log.Error(
                    exception,
                    "MediaPreviewCancellationCleanupFailed");
            }
        }
        catch (Exception)
        {
            try
            {
                await ReleasePresentationAsync();
            }
            catch
            {
                // Preserve the original preview failure; lease release remains
                // the final operation in the helper.
            }
            if (generation == Volatile.Read(ref _generation))
                ShowFailure();
        }
        finally
        {
            _changeGate.Release();
        }
    }

    private static async Task<BitmapImage> LoadImageAsync(string path)
    {
        var image = new BitmapImage();
        FileStream file = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            using IRandomAccessStream stream =
                file.AsRandomAccessStream();
            await image.SetSourceAsync(stream);
        }
        finally
        {
            file.Dispose();
        }
        return image;
    }

    private async Task ShowVideoAsync(
        string path,
        CancellationToken cancellationToken,
        long generation)
    {
        _mediaFile = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        _mediaStream = _mediaFile.AsRandomAccessStream();
        _mediaSource = MediaSource.CreateFromStream(
            _mediaStream,
            ContentType(path));
        _mediaPlayer = new MediaPlayer
        {
            AutoPlay = false
        };
        var opened = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void OnOpened(MediaPlayer sender, object args)
        {
            _ = sender;
            _ = args;
            opened.TrySetResult();
        }

        void OnFailed(
            MediaPlayer sender,
            MediaPlayerFailedEventArgs args)
        {
            _ = sender;
            opened.TrySetException(
                new InvalidOperationException(args.Error.ToString()));
        }

        _mediaPlayer.MediaOpened += OnOpened;
        _mediaPlayer.MediaFailed += OnFailed;
        try
        {
            VideoPreview.SetMediaPlayer(_mediaPlayer);
            VideoPreview.Source = _mediaSource;
            await opened.Task.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _generation))
                return;
            FallbackPanel.Visibility = Visibility.Collapsed;
            VideoPreview.Visibility = Visibility.Visible;
        }
        finally
        {
            _mediaPlayer.MediaOpened -= OnOpened;
            _mediaPlayer.MediaFailed -= OnFailed;
        }
    }

    private async Task ReleasePresentationAsync(
        IPreviewReadLease? retainedReadLease = null)
    {
        IPreviewReadLease? currentReadLease =
            _readLease ?? ReadLease;
        if (currentReadLease is not null
            && ReferenceEquals(currentReadLease, _readLease)
            && !ReferenceEquals(currentReadLease, retainedReadLease))
        {
            await _readLeaseOwner.ReleaseAppliedAsync(
                currentReadLease,
                ReleasePresentationResourcesAndOperationAsync);
            return;
        }

        await ReleasePresentationResourcesAndOperationAsync();
        if (currentReadLease is not null
            && !ReferenceEquals(currentReadLease, retainedReadLease))
        {
            await currentReadLease.DisposeAsync();
        }
    }

    private async Task ReleasePresentationResourcesAndOperationAsync()
    {
        Exception? firstFailure = null;

        void Attempt(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }

        Attempt(DetachImageFailure);
        bool mediaTransportReleased = true;
        if (_mediaPlayer is not null || _mediaSource is not null)
        {
            mediaTransportReleased = MediaPreviewReleaseSequence.Release(
                () => VideoPreview.Source = null,
                () => VideoPreview.SetMediaPlayer(null),
                () =>
                {
                    MediaSource? source = _mediaSource;
                    if (source is null)
                        return;
                    source.Dispose();
                    _mediaSource = null;
                },
                () =>
                {
                    MediaPlayer? player = _mediaPlayer;
                    if (player is null)
                        return;
                    player.Dispose();
                    _mediaPlayer = null;
                },
                exception => firstFailure ??= exception);
        }
        if (mediaTransportReleased && _mediaStream is not null)
        {
            try
            {
                _mediaStream.Dispose();
                _mediaStream = null;
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        if (mediaTransportReleased && _mediaFile is not null)
        {
            try
            {
                _mediaFile.Dispose();
                _mediaFile = null;
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        Attempt(() => ImagePreview.Source = null);
        if (firstFailure is not null)
        {
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
        }

        Attempt(_leaseCancellation.Clear);
        if (firstFailure is null && _operationLease is not null)
        {
            IMediaOperationLease lease = _operationLease;
            try
            {
                await lease.DisposeAsync();
                if (ReferenceEquals(_operationLease, lease))
                    _operationLease = null;
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }

        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
    }

    private void ResetPresentation()
    {
        ImagePreview.Source = null;
        ImagePreview.Visibility = Visibility.Collapsed;
        VideoPreview.Visibility = Visibility.Collapsed;
        FailureMessage.Visibility = Visibility.Collapsed;
        FallbackPanel.Visibility = Visibility.Visible;
    }

    private void TrackImageFailure(long generation)
    {
        DetachImageFailure();
        ExceptionRoutedEventHandler handler = (_, _) =>
            _ = FailForGenerationAsync(generation);
        _imageFailedHandler = handler;
        ImagePreview.ImageFailed += handler;
    }

    private void DetachImageFailure()
    {
        ExceptionRoutedEventHandler? handler = _imageFailedHandler;
        _imageFailedHandler = null;
        if (handler is not null)
            ImagePreview.ImageFailed -= handler;
    }

    private async Task FailForGenerationAsync(long expectedGeneration)
    {
        long failureGeneration = checked(expectedGeneration + 1);
        if (Interlocked.CompareExchange(
                ref _generation,
                failureGeneration,
                expectedGeneration) != expectedGeneration)
        {
            return;
        }

        CancellationTokenSource? request = Interlocked.Exchange(
            ref _requestCancellation,
            null);
        Exception? firstFailure = TryCancel(request);
        try
        {
            await _changeGate.WaitAsync();
            try
            {
                if (Volatile.Read(ref _generation) != failureGeneration)
                    return;
                await ReleasePresentationAsync();
                ShowFailure();
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
            finally
            {
                _changeGate.Release();
            }
        }
        finally
        {
            request?.Dispose();
        }
        if (firstFailure is not null)
        {
            Log.Error(firstFailure, "MediaPreviewCleanupFailed");
        }
    }

    private void ShowEmpty()
    {
        ImagePreview.Source = null;
        ImagePreview.Visibility = Visibility.Collapsed;
        VideoPreview.Visibility = Visibility.Collapsed;
        FailureMessage.Visibility = Visibility.Collapsed;
        FallbackPanel.Visibility = Visibility.Visible;
    }

    private void ShowFailure()
    {
        ImagePreview.Source = null;
        ImagePreview.Visibility = Visibility.Collapsed;
        VideoPreview.Visibility = Visibility.Collapsed;
        FallbackPanel.Visibility = Visibility.Visible;
        FailureMessage.Visibility = Visibility.Visible;
    }

    private static string ContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".webm" => "video/webm",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            _ => "video/mp4"
        };

    private async Task StopFromLeaseAsync(long expectedGeneration)
    {
        if (expectedGeneration != Volatile.Read(ref _generation))
            return;
        try
        {
            await StopForGenerationAsync(expectedGeneration);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "MediaPreviewLeaseStopFailed");
        }
    }

    private static Exception? TryCancel(
        CancellationTokenSource? source)
    {
        if (source is null)
            return null;
        try
        {
            source.Cancel();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}
