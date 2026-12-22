using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

/// <summary>
/// Source-defined controller contracts only. No SMTC, HWND, MediaPlayer or UI
/// behavior is opened or executed by these definitions until explicitly run.
/// </summary>
public sealed class AudioTransportControllerTests
{
    private static readonly InMemoryUiStringProvider TransportStrings =
        UiStringTestData.FromResources(
            "zh-Hans",
            UiTextKey.AudioSystemControlsUnavailable);

    [Fact]
    public async Task Not_ready_start_does_not_initialize_smtc_or_block_playback()
    {
        var source = new FakeSource(notReady: true);
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);

        Assert.False(await controller.StartAsync(
            TestContext.Current.CancellationToken));

        Assert.Equal(0, adapter.InitializeCount);
        Assert.False(controller.IsStarted);
        Assert.Equal(
            TransportStrings.Get(
                UiTextKey.AudioSystemControlsUnavailable),
            source.LastTransportStatus);
    }

    [Fact]
    public async Task Not_ready_start_waits_for_the_first_ready_publication()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource(notReady: true)
        {
            Ticket = fixture.Ticket
        };
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);

        Assert.False(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(0, adapter.InitializeCount);
        Assert.False(controller.IsStarted);
        Assert.Equal(1, source.TransportStatusChangeCount);

        source.Emit(new AudioTransportPresentation(
            IsReady: true,
            HasCurrentTarget: true,
            Title: "First track",
            Artist: "Artist",
            Album: "Album",
            State: AudioPlaybackState.Playing,
            Position: TimeSpan.Zero,
            Duration: TimeSpan.FromMinutes(1),
            CanPlay: false,
            CanPause: true,
            CanNext: true,
            CanPrevious: false,
            CanSeek: true));
        await adapter.WaitForPublishCountAsync(1);

        Assert.True(controller.IsStarted);
        Assert.Equal(1, adapter.InitializeCount);
        Assert.Equal("First track", adapter.LastPublished?.Title);
        Assert.Equal(
            AudioPlaybackState.Playing,
            adapter.LastPublished?.State);

        source.Emit(source.Presentation with
        {
            State = AudioPlaybackState.Paused
        });
        await adapter.WaitForPublishCountAsync(2);
        Assert.Equal(1, adapter.InitializeCount);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Ready_during_not_ready_status_publish_is_not_lost()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource(notReady: true)
        {
            Ticket = fixture.Ticket
        };
        int readyEmitted = 0;
        source.TransportStatusChanged = message =>
        {
            if (message is not null
                && Interlocked.Exchange(ref readyEmitted, 1) == 0)
            {
                source.Emit(new AudioTransportPresentation(
                    IsReady: true,
                    HasCurrentTarget: true,
                    Title: "First track",
                    Artist: null,
                    Album: null,
                    State: AudioPlaybackState.Playing,
                    Position: TimeSpan.Zero,
                    Duration: TimeSpan.FromMinutes(1),
                    CanPlay: false,
                    CanPause: true,
                    CanNext: false,
                    CanPrevious: false,
                    CanSeek: true));
            }
        };
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);

        Assert.False(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);

        Assert.Equal(1, readyEmitted);
        Assert.Equal(1, adapter.InitializeCount);
        Assert.True(controller.IsStarted);
        Assert.Equal("First track", adapter.LastPublished?.Title);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Closed_controller_ignores_a_late_ready_publication()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource(notReady: true)
        {
            Ticket = fixture.Ticket
        };
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);
        Assert.False(await controller.StartAsync(
            TestContext.Current.CancellationToken));

        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        source.Emit(source.Presentation with
        {
            IsReady = true,
            HasCurrentTarget = true,
            State = AudioPlaybackState.Playing,
            CanPlay = false,
            CanPause = true
        });
        await Task.Yield();

        Assert.False(controller.IsStarted);
        Assert.Equal(0, adapter.InitializeCount);
        Assert.Equal(0, adapter.PublishCount);
    }

    [Fact]
    public async Task Failed_ready_start_does_not_retry_on_presentation_updates()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = fixture.Ticket };
        var adapter = new FakeAdapter
        {
            InitializeFailure = new IOException(
                "fixture SMTC unavailable")
        };
        var controller = Controller(source, adapter);

        Assert.False(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        for (int index = 0; index < 8; index++)
        {
            source.Emit(source.Presentation with
            {
                State = index % 2 == 0
                    ? AudioPlaybackState.Paused
                    : AudioPlaybackState.Playing
            });
        }
        await Task.Yield();

        Assert.Equal(1, adapter.InitializeCount);
        Assert.False(controller.IsStarted);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Explicit_play_and_pause_are_distinct_and_keep_callback_ticket()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource();
        source.Ticket = fixture.Ticket;
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);
        AudioTransportTicket captured = fixture.Ticket;

        adapter.Raise(new(AudioTransportCommand.Play));
        adapter.Raise(new(AudioTransportCommand.Pause));
        await source.WaitForExecutionsAsync(2);

        Assert.Equal(
            new[]
            {
                AudioTransportCommand.Play,
                AudioTransportCommand.Pause
            },
            source.Commands);
        Assert.All(source.Tickets, ticket => Assert.Same(captured, ticket));
        Assert.Equal(2, source.CaptureCount);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Request_queue_is_bounded_while_one_command_is_blocked()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource
        {
            Ticket = fixture.Ticket,
            ExecutionGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);

        adapter.Raise(new(AudioTransportCommand.Play));
        for (int index = 0; index < 20; index++)
        {
            adapter.Raise(new(index % 2 == 0
                ? AudioTransportCommand.Next
                : AudioTransportCommand.Previous));
        }
        source.ExecutionGate!.TrySetResult();
        await source.WaitForExecutionsAsync(9);

        Assert.Equal(21, source.CaptureCount);
        Assert.Equal(9, source.Executions);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Close_drains_then_can_retry_after_owned_cleanup_failure()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = fixture.Ticket };
        var adapter = new FakeAdapter { DisposeFailuresRemaining = 1 };
        var controller = Controller(source, adapter);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);
        IAudioTransportShutdown shutdown =
            new AudioTransportShutdown(controller);

        shutdown.SealForShutdown();
        adapter.Raise(new(AudioTransportCommand.Next));
        Assert.False(controller.IsStarted);
        Assert.Equal(0, source.Executions);

        Exception? first = await shutdown.CloseForShutdownAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.False(controller.IsStarted);
        Assert.Equal(1, adapter.ClearCount);
        Assert.Equal(1, adapter.DisposeCount);

        Exception? retry = await shutdown.CloseForShutdownAsync(
            TestContext.Current.CancellationToken);
        Assert.Null(retry);
        Assert.Equal(2, adapter.ClearCount);
        Assert.Equal(2, adapter.DisposeCount);
    }

    [Fact]
    public async Task Close_waits_for_a_registered_start_before_owned_clear()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = fixture.Ticket };
        var adapter = new FakeAdapter
        {
            InitializeGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var controller = Controller(source, adapter);
        Task<bool> starting = controller.StartAsync(
            TestContext.Current.CancellationToken);
        await adapter.InitializeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Task<Exception?> closing = controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken);

        Assert.False(closing.IsCompleted);
        Assert.Equal(0, adapter.ClearCount);
        adapter.InitializeGate!.TrySetResult();
        Assert.False(await starting);
        Assert.Null(await closing);
        Assert.Equal(1, adapter.ClearCount);
        Assert.Equal(1, adapter.DisposeCount);
    }

    [Fact]
    public async Task Canceled_close_does_not_claim_drain_or_destroy_inflight_work()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource
        {
            Ticket = fixture.Ticket,
            ExecutionGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);
        adapter.Raise(new(AudioTransportCommand.Play));
        await source.ExecutionStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Exception? canceled = await controller.CloseForShutdownAsync(
            cancellation.Token);

        Assert.IsAssignableFrom<OperationCanceledException>(canceled);
        Assert.Equal(0, adapter.ClearCount);
        Assert.Equal(0, adapter.DisposeCount);
        source.ExecutionGate!.TrySetResult();
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(1, adapter.ClearCount);
        Assert.Equal(1, adapter.DisposeCount);
    }

    [Fact]
    public async Task Publication_pump_consumes_latest_pending_state()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = fixture.Ticket };
        var adapter = new FakeAdapter();
        var dispatcher = new ControlledDispatcher();
        var controller = Controller(source, adapter, dispatcher);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);
        int baseline = adapter.PublishCount;
        dispatcher.AutoRun = false;

        _ = Task.Run(() => source.Emit(
            source.Presentation with
            {
                State = AudioPlaybackState.Playing
            }), TestContext.Current.CancellationToken);
        await dispatcher.WaitForPendingAsync(1);
        source.Emit(
            source.Presentation with
            {
                State = AudioPlaybackState.Buffering
            });
        dispatcher.RunNext();
        await adapter.WaitForPublishCountAsync(baseline + 1);
        await dispatcher.WaitForPendingAsync(1);
        dispatcher.RunNext();
        await adapter.WaitForPublishCountAsync(baseline + 2);

        Assert.Equal(baseline + 2, adapter.PublishCount);
        Assert.Equal(
            AudioPlaybackState.Buffering,
            adapter.LastPublished?.State);
        dispatcher.AutoRun = true;
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(1, adapter.ClearCount);
        Assert.Equal(1, adapter.DisposeCount);
    }

    [Fact]
    public async Task Start_failure_keeps_in_app_audio_available()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = fixture.Ticket };
        var adapter = new FakeAdapter
        {
            InitializeFailure = new IOException(
                "fixture SMTC unavailable")
        };
        var controller = Controller(source, adapter);

        Assert.False(await controller.StartAsync(
            TestContext.Current.CancellationToken));

        Assert.False(controller.IsStarted);
        Assert.Equal(
            TransportStrings.Get(
                UiTextKey.AudioSystemControlsUnavailable),
            source.LastTransportStatus);
        Assert.Equal(0, source.Executions);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Callback_target_must_match_last_successfully_published_target()
    {
        await using Fixture published = await Fixture.CreateAsync();
        await using Fixture newer = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = published.Ticket };
        var adapter = new FakeAdapter();
        var controller = Controller(source, adapter);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        await adapter.WaitForPublishCountAsync(1);

        source.Ticket = newer.Ticket;
        adapter.Raise(new(AudioTransportCommand.Next));
        await Task.Yield();

        Assert.Equal(0, source.Executions);
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Timed_out_cleanup_retains_the_same_dispatch_task_for_retry()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var source = new FakeSource { Ticket = fixture.Ticket };
        var adapter = new FakeAdapter();
        var dispatcher = new ControlledDispatcher();
        var controller = Controller(source, adapter, dispatcher);
        Assert.True(await controller.StartAsync(
            TestContext.Current.CancellationToken));
        dispatcher.AutoRun = false;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Exception? timedOut = await controller.CloseForShutdownAsync(
            cancellation.Token);

        Assert.IsAssignableFrom<OperationCanceledException>(timedOut);
        Assert.Equal(1, dispatcher.PendingCount);
        Assert.Equal(0, adapter.ClearCount);
        dispatcher.RunNext();
        Assert.Null(await controller.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(0, dispatcher.PendingCount);
        Assert.Equal(1, adapter.ClearCount);
        Assert.Equal(1, adapter.DisposeCount);
    }

    private static AudioTransportController Controller(
        IAudioTransportSource source,
        ISystemMediaTransportAdapter adapter,
        IUiDispatcher? dispatcher = null) =>
        new(
            source,
            adapter,
            () => 42,
            dispatcher ?? new ImmediateUiDispatcher(),
            TransportStrings);

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }

    private sealed class ControlledDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _callbacks = [];
        private readonly object _sync = new();
        private TaskCompletionSource? _pendingCompletion;
        private int _expectedPending = -1;

        public bool AutoRun { get; set; } = true;
        public int PendingCount
        {
            get
            {
                lock (_sync)
                {
                    return _callbacks.Count;
                }
            }
        }

        public void Enqueue(Action callback)
        {
            TaskCompletionSource? completion = null;
            lock (_sync)
            {
                if (AutoRun)
                {
                    callback();
                    return;
                }
                _callbacks.Enqueue(callback);
                if (_callbacks.Count == _expectedPending)
                {
                    completion = _pendingCompletion;
                }
            }
            completion?.TrySetResult();
        }

        public void RunNext()
        {
            Action callback;
            lock (_sync)
            {
                callback = _callbacks.Dequeue();
            }
            callback();
        }

        public async Task WaitForPendingAsync(int expected)
        {
            Task wait;
            lock (_sync)
            {
                if (_callbacks.Count >= expected)
                {
                    return;
                }
                _pendingCompletion = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _expectedPending = expected;
                wait = _pendingCompletion.Task;
            }
            await wait.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        }
    }

    private sealed class FakeSource : IAudioTransportSource
    {
        private int _executions;
        private TaskCompletionSource? _expectedExecution;
        private int _expectedCount = -1;

        public FakeSource(bool notReady = false)
        {
            Presentation = new(
                !notReady,
                !notReady,
                "Track",
                null,
                null,
                AudioPlaybackState.Paused,
                null,
                null,
                !notReady,
                false,
                false,
                false,
                false);
        }

        public event Action? TransportPresentationChanged;

        public AudioTransportPresentation Presentation { get; set; }
        public AudioTransportTicket? Ticket { get; set; }
        public TaskCompletionSource? ExecutionGate { get; set; }
        public TaskCompletionSource ExecutionStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public int CaptureCount { get; private set; }
        public int Executions => Volatile.Read(ref _executions);
        public List<AudioTransportCommand> Commands { get; } = [];
        public List<AudioTransportTicket> Tickets { get; } = [];
        public List<AudioTransportAdmission> Admissions { get; } = [];
        public string? LastTransportStatus { get; private set; }
        public Action<string?>? TransportStatusChanged { get; set; }
        public int TransportStatusChangeCount { get; private set; }
        public bool PresentationSealed { get; private set; }

        public AudioTransportTicket? CaptureTransportTicket()
        {
            CaptureCount++;
            return Ticket;
        }

        public AudioTransportPresentation GetTransportPresentation() =>
            Presentation;

        public AudioTransportPublication CaptureTransportPublication() =>
            new(Presentation, Ticket);

        public void SetTransportStatus(string? message)
        {
            LastTransportStatus = message;
            TransportStatusChangeCount++;
            TransportStatusChanged?.Invoke(message);
        }

        public void SealTransportPresentation()
        {
            PresentationSealed = true;
            Ticket = null;
        }

        public Task DrainTransportPresentationAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            return Task.CompletedTask;
        }

        public async Task ExecuteTransportCommandAsync(
            AudioTransportTicket ticket,
            AudioTransportAdmission admission,
            AudioTransportRequest request,
            CancellationToken cancellationToken)
        {
            Tickets.Add(ticket);
            Admissions.Add(admission);
            Commands.Add(request.Command);
            int count = Interlocked.Increment(ref _executions);
            ExecutionStarted.TrySetResult();
            if (count == _expectedCount)
            {
                _expectedExecution?.TrySetResult();
            }
            if (ExecutionGate is not null)
            {
                await ExecutionGate.Task.WaitAsync(cancellationToken);
            }
            TransportPresentationChanged?.Invoke();
        }

        public void Emit(AudioTransportPresentation presentation)
        {
            Presentation = presentation;
            TransportPresentationChanged?.Invoke();
        }

        public async Task WaitForExecutionsAsync(int expected)
        {
            Task wait;
            TaskCompletionSource completion;
            lock (this)
            {
                if (Executions >= expected)
                {
                    return;
                }
                completion = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _expectedExecution = completion;
                _expectedCount = expected;
                wait = completion.Task;
            }
            await wait.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        }
    }

    private sealed class FakeAdapter : ISystemMediaTransportAdapter
    {
        public event Action<AudioTransportRequest>? ControlRequested;

        public int InitializeCount { get; private set; }
        public int PublishCount { get; private set; }
        public int ClearCount { get; private set; }
        public int DisposeCount { get; private set; }
        public int DisposeFailuresRemaining { get; set; }
        public TaskCompletionSource? InitializeGate { get; set; }
        public Exception? InitializeFailure { get; set; }
        public TaskCompletionSource InitializeStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public AudioTransportPresentation? LastPublished { get; private set; }
        private TaskCompletionSource? _publishCompletion;
        private int _expectedPublishCount = -1;

        public async Task InitializeAsync(
            nint windowHandle,
            CancellationToken cancellationToken)
        {
            _ = windowHandle;
            cancellationToken.ThrowIfCancellationRequested();
            InitializeCount++;
            InitializeStarted.TrySetResult();
            if (InitializeFailure is not null)
            {
                throw InitializeFailure;
            }
            if (InitializeGate is not null)
            {
                await InitializeGate.Task.WaitAsync(cancellationToken);
            }
        }

        public void Publish(AudioTransportPresentation presentation)
        {
            int count;
            lock (this)
            {
                count = ++PublishCount;
                LastPublished = presentation;
                if (count == _expectedPublishCount)
                {
                    _publishCompletion?.TrySetResult();
                }
            }
        }

        public async Task WaitForPublishCountAsync(int expected)
        {
            Task wait;
            lock (this)
            {
                if (PublishCount >= expected)
                {
                    return;
                }
                _publishCompletion = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _expectedPublishCount = expected;
                wait = _publishCompletion.Task;
            }
            await wait.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        }

        public void Clear() => ClearCount++;

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            if (DisposeFailuresRemaining > 0)
            {
                DisposeFailuresRemaining--;
                return ValueTask.FromException(
                    new InvalidOperationException(
                        "fixture SMTC disposal failure"));
            }
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        public void Raise(AudioTransportRequest request) =>
            ControlRequested?.Invoke(request);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            AudioPlaybackSession session,
            AudioTransportTicket ticket)
        {
            Session = session;
            Ticket = ticket;
        }

        public AudioPlaybackSession Session { get; }
        public AudioTransportTicket Ticket { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var binding = new AudioSpaceBinding(
                WriterSessionReference.ForLegacy(
                    new LegacyOwnerInstanceId(Guid.NewGuid()),
                    Guid.NewGuid(),
                    Guid.NewGuid()),
                new RootIdentity(
                    1,
                    "00000000000000000000000000000001"),
                Path.Combine(AppContext.BaseDirectory, "transport.db"),
                Path.Combine(AppContext.BaseDirectory, "transport-library"));
            var session = new AudioPlaybackSession(
                new NoSourceAccess(binding),
                new NoPlaybackAdapter());
            AudioQueueEntry entry = new(
                Guid.NewGuid(),
                new(Guid.NewGuid(), 0));
            await session.SetQueueAsync(
                [entry],
                entry.EntryId,
                TestContext.Current.CancellationToken);
            AudioTransportTicket ticket =
                Assert.IsType<AudioTransportTicket>(
                    session.TryCreateTransportTicket());
            return new(session, ticket);
        }

        public async ValueTask DisposeAsync() => await Session.DisposeAsync();
    }

    private sealed class NoSourceAccess(AudioSpaceBinding binding)
        : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding => binding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "fixture must not open a source");
    }

    private sealed class NoPlaybackAdapter : IAudioPlaybackAdapter
    {
        public event Action<AudioPlaybackObservation>? PlaybackChanged
        {
            add { }
            remove { }
        }

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "fixture must not prepare");

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "fixture must not play");

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "fixture must not pause");

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "fixture must not seek");

        public Task StopAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
