using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class AppShutdownCoordinatorTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public void Missing_coordinator_is_safe_only_with_no_owned_work(
        bool hasHost,
        bool hasLaunchSession,
        bool hasMigrationWork)
    {
        Assert.Equal(
            !hasHost && !hasLaunchSession && !hasMigrationWork,
            AppShutdownCoordinator.CanCompleteWithoutShutdownCoordinator(
                hasHost,
                hasLaunchSession,
                hasMigrationWork));
    }

    [Fact]
    public void Constructor_rejects_a_missing_launch_admission_gate()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new AppShutdownCoordinator(
                new RecordingEditorRegistry(),
                new RecordingMediaOperationCoordinator(),
                new RecordingUiWriteGate(),
                new RecordingComicReaderShutdown(),
                new RecordingHostStopper(),
                new RecordingLogger<AppShutdownCoordinator>(),
                softwareLaunchAdmission: null!));
    }

    [Fact]
    public async Task StopAsync_called_concurrently_stops_the_host_once()
    {
        var stopper = new RecordingHostStopper();
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            new RecordingMediaOperationCoordinator(),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            stopper,
            logger,
            NoLaunchLedger(),
            TimeSpan.FromSeconds(1));

        bool[] results = await Task.WhenAll(
            coordinator.StopAsync(CancellationToken.None),
            coordinator.StopAsync(CancellationToken.None));

        Assert.Equal(1, stopper.CallCount);
        Assert.All(results, value => Assert.True(value));
        Assert.True(HasReceipt(logger, "Terminal", "Completed"));
    }

    [Fact]
    public async Task StopAsync_waits_for_host_join_beyond_initial_budget()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stopper = new RecordingHostStopper(_ => release.Task);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            new RecordingMediaOperationCoordinator(),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            stopper,
            logger,
            NoLaunchLedger(),
            TimeSpan.FromMilliseconds(20));

        Task<bool> stopping = coordinator.StopAsync(
            CancellationToken.None);
        await Task.Delay(
            TimeSpan.FromMilliseconds(50),
            TestContext.Current.CancellationToken);

        Assert.False(stopping.IsCompleted);
        Assert.Equal(1, stopper.CallCount);
        Assert.True(HasReceipt(logger, "HostJoin", "Started"));
        release.TrySetResult();
        Assert.True(await stopping);
        Assert.False(stopper.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task StopAsync_reports_host_stop_failure_as_not_stopped()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            new RecordingMediaOperationCoordinator(),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            new RecordingHostStopper(_ =>
                Task.FromException(new InvalidOperationException("stop failed"))),
            logger,
            NoLaunchLedger());

        bool stopped = await coordinator.StopAsync(CancellationToken.None);

        Assert.False(stopped);
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code == "desktop.shutdown.host_failed");
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "DesktopShutdownFailed",
                StringComparison.Ordinal));
        Assert.True(HasReceipt(logger, "Terminal", "Deferred"));
    }

    [Fact]
    public async Task StopAsync_waits_for_an_inflight_ui_write_after_timeout()
    {
        var operations = new MediaOperationCoordinator();
        var uiWrites = new UiWriteGate(operations);
        IMediaOperationLease write = uiWrites.Begin(CancellationToken.None);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            operations,
            uiWrites,
            new RecordingComicReaderShutdown(),
            new RecordingHostStopper(),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            TimeSpan.FromMilliseconds(20));

        Task<bool> stopping = coordinator.StopAsync(CancellationToken.None);
        await Task.Delay(
            TimeSpan.FromMilliseconds(50),
            TestContext.Current.CancellationToken);

        Assert.False(stopping.IsCompleted);
        await write.DisposeAsync();
        Assert.True(await stopping);
    }

    [Fact]
    public async Task StopAsync_flushes_metadata_before_draining_and_stopping_host()
    {
        var sequence = new List<string>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger());

        bool stopped = await coordinator.StopAsync(CancellationToken.None);

        Assert.True(stopped);
        Assert.Equal(["flush", "drain", "stop"], sequence);
    }

    [Fact]
    public async Task StopAsync_closes_ui_writes_before_flushing_metadata()
    {
        var sequence = new List<string>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger());

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(
            ["ui-close", "reader-close", "flush", "drain", "stop"],
            sequence);
    }

    [Fact]
    public async Task StopAsync_keeps_lifecycle_open_after_metadata_flush_failure()
    {
        var sequence = new List<string>();
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence, throwOnFlush: true),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("stop");
                return Task.CompletedTask;
            }),
            logger,
            NoLaunchLedger());

        bool stopped = await coordinator.StopAsync(CancellationToken.None);

        Assert.False(stopped);
        Assert.Equal(["flush", "drain"], sequence);
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "MetadataFlushDuringShutdownFailed",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task StopAsync_records_timeout_then_waits_for_real_drain_join()
    {
        var sequence = new List<string>();
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var stopper = new RecordingHostStopper(_ =>
        {
            sequence.Add("stop");
            return Task.CompletedTask;
        });
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(
                sequence,
                token => release.Task.WaitAsync(token)),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            stopper,
            logger,
            NoLaunchLedger(),
            TimeSpan.FromMilliseconds(20));

        Task<bool> stopping = coordinator.StopAsync(
            CancellationToken.None);
        await Task.Delay(
            TimeSpan.FromMilliseconds(60),
            TestContext.Current.CancellationToken);

        Assert.False(stopping.IsCompleted);
        Assert.Equal(0, stopper.CallCount);
        Assert.Equal(["flush", "drain", "drain"], sequence);
        Assert.True(HasReceipt(logger, "MediaJoin", "Started"));
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "MediaOperationDrainTimedOut",
                StringComparison.Ordinal));

        release.TrySetResult();
        Assert.True(await stopping);
        Assert.Equal(["flush", "drain", "drain", "stop"], sequence);
        Assert.Equal(1, stopper.CallCount);
    }

    [Fact]
    public async Task StopAsync_awaits_reader_close_before_flush_drain_and_host_stop()
    {
        var sequence = new List<string>();
        var closeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var closeRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new RecordingComicReaderShutdown(
            sequence,
            async _ =>
            {
                sequence.Add("reader-wait");
                closeStarted.TrySetResult(true);
                await closeRelease.Task;
                return true;
            });
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            reader,
            new RecordingHostStopper(_ =>
            {
                sequence.Add("stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger());

        Task<bool> stop = coordinator.StopAsync(CancellationToken.None);
        await closeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.False(stop.IsCompleted);
        Assert.Equal(["ui-close", "reader-close", "reader-wait"], sequence);
        closeRelease.TrySetResult(true);

        Assert.True(await stop);
        Assert.Equal(
            ["ui-close", "reader-close", "reader-wait", "flush", "drain", "stop"],
            sequence);
    }

    [Fact]
    public async Task StopAsync_reports_reader_close_failure_as_not_stopped()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            new RecordingMediaOperationCoordinator(),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(
                close: _ => Task.FromResult(false)),
            new RecordingHostStopper(),
            logger,
            NoLaunchLedger());

        bool stopped = await coordinator.StopAsync(CancellationToken.None);

        Assert.False(stopped);
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "ComicReaderShutdownIncomplete",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task StopAsync_reports_reader_close_exception_as_not_stopped()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            new RecordingMediaOperationCoordinator(),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(
                close: _ => Task.FromException<bool>(
                    new InvalidOperationException("reader close failed"))),
            new RecordingHostStopper(),
            logger,
            NoLaunchLedger());

        bool stopped = await coordinator.StopAsync(CancellationToken.None);

        Assert.False(stopped);
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "ComicReaderShutdownFailed",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task StopAsync_closes_audio_sessions_before_host_and_space_release()
    {
        var sequence = new List<string>();
        var audio = new RecordingAudioSessionShutdown(sequence);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("host-stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            audioSessions: audio);

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.True(
            sequence.IndexOf("audio-close") < sequence.IndexOf("host-stop"));
        Assert.Equal(1, audio.CallCount);
    }

    [Fact]
    public async Task StopAsync_closes_audio_transport_before_hub_and_host()
    {
        var sequence = new List<string>();
        var transport = new RecordingAudioTransportShutdown(sequence);
        var audio = new RecordingAudioSessionShutdown(sequence);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("host-stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            audioSessions: audio,
            audioTransport: transport);

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.True(
            sequence.IndexOf("transport-close")
            < sequence.IndexOf("audio-close"));
        Assert.True(
            sequence.IndexOf("audio-close")
            < sequence.IndexOf("host-stop"));
        Assert.Equal(1, transport.SealCount);
        Assert.Equal(1, transport.CloseCount);
        Assert.Equal(1, audio.CallCount);
    }

    [Fact]
    public async Task Transport_close_failure_keeps_ownership_but_still_drains_hub()
    {
        var sequence = new List<string>();
        var transport = new RecordingAudioTransportShutdown(
            sequence,
            new IOException("transport cleanup failed"));
        var audio = new RecordingAudioSessionShutdown(sequence);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("host-stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            audioSessions: audio,
            audioTransport: transport);

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(1, transport.CloseCount);
        Assert.Equal(1, audio.CallCount);
        Assert.DoesNotContain("host-stop", sequence);
    }

    [Fact]
    public async Task Transport_timeout_still_starts_hub_drain_with_independent_token()
    {
        var sequence = new List<string>();
        var transport = new BlockingAudioTransportShutdown(sequence);
        var audio = new RecordingAudioSessionShutdown(sequence);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("host-stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            TimeSpan.FromMilliseconds(20),
            audioSessions: audio,
            audioTransport: transport);

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(1, transport.CloseCount);
        Assert.Equal(1, audio.CallCount);
        Assert.False(audio.LastToken.IsCancellationRequested);
        Assert.DoesNotContain("host-stop", sequence);
    }

    [Fact]
    public async Task StopAsync_reports_audio_release_unknown_as_not_fully_stopped()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(),
            new RecordingMediaOperationCoordinator(),
            new RecordingUiWriteGate(),
            new RecordingComicReaderShutdown(),
            new RecordingHostStopper(),
            logger,
            NoLaunchLedger(),
            audioSessions: new RecordingAudioSessionShutdown(
                failure: new IOException("audio release unknown")));

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code == "desktop.shutdown.audio_failed");
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "AudioSessionShutdownFailed",
                StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAsync_retries_hub_after_terminal_failure_or_cancel(
        bool canceled)
    {
        var sequence = new List<string>();
        Task terminal = canceled
            ? Task.FromCanceled(new CancellationToken(canceled: true))
            : Task.FromException(new IOException("audio close failed"));
        var audio = new SequencedAudioSessionShutdown(
            sequence,
            terminal,
            Task.CompletedTask);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("host-stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            audioSessions: audio);

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(1, audio.CallCount);
        Assert.DoesNotContain("host-stop", sequence);
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code == "desktop.shutdown.audio_failed");

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(2, audio.CallCount);
        Assert.Contains("host-stop", sequence);
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code == "desktop.shutdown.audio_failed");
    }

    [Fact]
    public async Task StopAsync_reuses_inflight_hub_close_after_outer_timeout()
    {
        var sequence = new List<string>();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var audio = new RecordingAudioSessionShutdown(
            sequence,
            close: _ => release.Task);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("host-stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            TimeSpan.FromMilliseconds(20),
            audioSessions: audio);

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(1, audio.CallCount);
        Assert.DoesNotContain("host-stop", sequence);

        release.TrySetResult();

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(1, audio.CallCount);
        Assert.Contains("host-stop", sequence);
    }

    [Fact]
    public async Task StopAsync_checks_clear_launch_ledger_before_releasing_resources()
    {
        var sequence = new List<string>();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => new SoftwareLaunchLedgerActivityObservation(true, []));
        var admission = new SoftwareLaunchAdmissionCoordinator(ledger);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("stop");
                return Task.CompletedTask;
            }),
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission: admission);

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(
            new SoftwareLaunchLedgerActivityQuery(),
            ledger.LastQuery);
        Assert.Equal(
            ["ui-close", "launch-read", "reader-close", "flush", "drain", "stop"],
            sequence);
        Assert.Throws<SoftwareLaunchAdmissionException>(
            () => admission.BeginAttempt(
                LaunchIntent(),
                CancellationToken.None));
    }

    [Fact]
    public async Task StopAsync_seals_ui_and_audio_before_admission_check()
    {
        var sequence = new List<string>();
        var transport = new RecordingAudioTransportShutdown(sequence);
        var stopper = new RecordingHostStopper();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => LaunchObservation(
                SoftwareLaunchLedgerState.Running));
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            stopper,
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission:
                new SoftwareLaunchAdmissionCoordinator(ledger),
            audioTransport: transport);

        Assert.False(await coordinator.StopAsync(
            CancellationToken.None));

        Assert.Equal(
            ["ui-close", "transport-seal", "launch-read"],
            sequence);
        Assert.Equal(1, transport.SealCount);
        Assert.Equal(0, transport.CloseCount);
        Assert.Equal(0, stopper.CallCount);
        Assert.DoesNotContain("reader-close", sequence);
        Assert.DoesNotContain("flush", sequence);
        Assert.DoesNotContain("drain", sequence);
    }

    [Fact]
    public async Task StopAsync_receipt_logger_failure_does_not_interrupt_original_shutdown()
    {
        var sequence = new List<string>();
        var logger = new FailingReceiptLogger<AppShutdownCoordinator>();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => new SoftwareLaunchLedgerActivityObservation(true, []));
        var admission = new SoftwareLaunchAdmissionCoordinator(ledger);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(_ =>
            {
                sequence.Add("stop");
                return Task.CompletedTask;
            }),
            logger,
            softwareLaunchAdmission: admission);

        bool stopped = await coordinator.StopAsync(CancellationToken.None);

        Assert.True(stopped);
        Assert.Equal(
            ["ui-close", "launch-read", "reader-close", "flush", "drain", "stop"],
            sequence);
        Assert.True(logger.ReceiptAttempts > 0);
        Assert.Empty(coordinator.Failures);
        Assert.Throws<SoftwareLaunchAdmissionException>(
            () => admission.BeginAttempt(
                LaunchIntent(),
                CancellationToken.None));
    }

    [Theory]
    [InlineData(SoftwareLaunchLedgerState.Starting)]
    [InlineData(SoftwareLaunchLedgerState.Running)]
    [InlineData(SoftwareLaunchLedgerState.Unknown)]
    public async Task StopAsync_blocks_every_nonterminal_launch_before_resource_release(
        SoftwareLaunchLedgerState launchState)
    {
        var sequence = new List<string>();
        var stopper = new RecordingHostStopper();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => LaunchObservation(launchState));
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            stopper,
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission:
                new SoftwareLaunchAdmissionCoordinator(ledger));

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(["ui-close", "launch-read"], sequence);
        Assert.Equal(0, stopper.CallCount);
        Assert.DoesNotContain("reader-close", sequence);
        Assert.DoesNotContain("flush", sequence);
        Assert.DoesNotContain("drain", sequence);
        Assert.Contains(
            coordinator.Failures,
            failure =>
                failure.Code ==
                    "desktop.shutdown.software_launch_blocked");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAsync_blocks_when_launch_activity_is_unknown(
        bool readFails)
    {
        var sequence = new List<string>();
        var stopper = new RecordingHostStopper();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => new SoftwareLaunchLedgerActivityObservation(false, []),
            readFails
                ? new IOException("launch ledger unavailable")
                : null);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            stopper,
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission:
                new SoftwareLaunchAdmissionCoordinator(ledger));

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(["ui-close", "launch-read"], sequence);
        Assert.Equal(0, stopper.CallCount);
        Assert.DoesNotContain("reader-close", sequence);
        Assert.DoesNotContain("flush", sequence);
        Assert.DoesNotContain("drain", sequence);
        Assert.Contains(
            coordinator.Failures,
            failure =>
                failure.Code ==
                    "desktop.shutdown.software_launch_unknown");
    }

    [Fact]
    public async Task DrainSourceForMaintenanceAsync_blocks_before_sealing_for_a_running_launch()
    {
        var sequence = new List<string>();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => LaunchObservation(SoftwareLaunchLedgerState.Running));
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(),
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission:
                new SoftwareLaunchAdmissionCoordinator(ledger));
        var sourceLease = new RootClaimLeaseReference(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            new SpaceId(
                Guid.Parse("33333333-3333-3333-3333-333333333333")),
            new RootIdentity(1, new string('1', 32)));

        ManagedSpaceMigrationQuiescence quiescence =
            await coordinator.DrainSourceForMaintenanceAsync(
                sourceLease,
                CancellationToken.None);

        Assert.Equal(
            ManagedSpaceMigrationQuiescenceState.Blocked,
            quiescence.State);
        Assert.Contains(
            "software-launches:blocked",
            quiescence.UnconfirmedResources);
        Assert.Equal(["launch-read"], sequence);
    }

    [Fact]
    public async Task Maintenance_drain_closes_transport_before_audio_hub()
    {
        var sequence = new List<string>();
        var transport = new RecordingAudioTransportShutdown(sequence);
        var audio = new RecordingAudioSessionShutdown(sequence);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(),
            new RecordingLogger<AppShutdownCoordinator>(),
            NoLaunchLedger(),
            audioSessions: audio,
            audioTransport: transport);
        var sourceLease = new RootClaimLeaseReference(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            new SpaceId(
                Guid.Parse("33333333-3333-3333-3333-333333333333")),
            new RootIdentity(1, new string('1', 32)));

        ManagedSpaceMigrationQuiescence quiescence =
            await coordinator.DrainSourceForMaintenanceAsync(
                sourceLease,
                CancellationToken.None);

        Assert.Equal(
            ManagedSpaceMigrationQuiescenceState.Confirmed,
            quiescence.State);
        Assert.True(
            sequence.IndexOf("transport-close")
            < sequence.IndexOf("audio-close"));
        Assert.Equal(1, transport.SealCount);
        Assert.Equal(1, transport.CloseCount);
        Assert.Equal(1, audio.CallCount);
    }

    [Fact]
    public async Task StopAsync_can_retry_after_an_active_launch_exits()
    {
        var sequence = new List<string>();
        int readCount = 0;
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => ++readCount == 1
                ? LaunchObservation(SoftwareLaunchLedgerState.Running)
                : new SoftwareLaunchLedgerActivityObservation(true, []));
        var stopper = new RecordingHostStopper(_ =>
        {
            sequence.Add("stop");
            return Task.CompletedTask;
        });
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            stopper,
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission:
                new SoftwareLaunchAdmissionCoordinator(ledger));

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.True(await coordinator.StopAsync(CancellationToken.None));

        Assert.Equal(2, readCount);
        Assert.Equal(1, stopper.CallCount);
        Assert.Equal(
            [
                "ui-close",
                "launch-read",
                "ui-close",
                "launch-read",
                "reader-close",
                "flush",
                "drain",
                "stop"
            ],
            sequence);
    }

    [Fact]
    public async Task Maintenance_admission_stays_closed_until_explicit_release()
    {
        var sequence = new List<string>();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => new SoftwareLaunchLedgerActivityObservation(true, []));
        var admission = new SoftwareLaunchAdmissionCoordinator(ledger);
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            new RecordingHostStopper(),
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission: admission);
        var sourceLease = new RootClaimLeaseReference(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            new SpaceId(
                Guid.Parse("33333333-3333-3333-3333-333333333333")),
            new RootIdentity(1, new string('1', 32)));

        ManagedSpaceMigrationQuiescence quiescence =
            await coordinator.DrainSourceForMaintenanceAsync(
                sourceLease,
                CancellationToken.None);

        Assert.Equal(
            ManagedSpaceMigrationQuiescenceState.Confirmed,
            quiescence.State);
        Assert.Throws<SoftwareLaunchAdmissionException>(
            () => admission.BeginAttempt(
                LaunchIntent(),
                CancellationToken.None));

        await coordinator.ReleaseSoftwareLaunchMaintenanceAsync();
        ISoftwareLaunchAdmissionLease lease = admission.BeginAttempt(
            LaunchIntent(),
            CancellationToken.None);
        await lease.DisposeAsync();
    }

    [Fact]
    public async Task StopAsync_defers_without_host_release_when_maintenance_is_sealed()
    {
        var sequence = new List<string>();
        var ledger = new RecordingSoftwareLaunchLedgerReader(
            sequence,
            () => new SoftwareLaunchLedgerActivityObservation(true, []));
        var admission = new SoftwareLaunchAdmissionCoordinator(ledger);
        ISoftwareLaunchMaintenanceLease maintenance =
            await admission.SealForMaintenanceAsync(
                CancellationToken.None);
        var stopper = new RecordingHostStopper(_ =>
        {
            sequence.Add("stop");
            return Task.CompletedTask;
        });
        var coordinator = new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new RecordingComicReaderShutdown(sequence),
            stopper,
            new RecordingLogger<AppShutdownCoordinator>(),
            softwareLaunchAdmission: admission);

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(0, stopper.CallCount);
        Assert.Equal(["launch-read", "ui-close"], sequence);
        Assert.DoesNotContain("reader-close", sequence);
        Assert.DoesNotContain("flush", sequence);
        Assert.DoesNotContain("drain", sequence);
        Assert.Contains(
            coordinator.Failures,
            failure =>
                failure.Code ==
                    "desktop.shutdown.software_launch_maintenance_sealed");

        sequence.Clear();
        await maintenance.DisposeAsync();
        ISoftwareLaunchAdmissionLease reopened =
            admission.BeginAttempt(
                LaunchIntent(),
                CancellationToken.None);
        await reopened.DisposeAsync();
        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(1, stopper.CallCount);
        Assert.Equal(
            [
                "ui-close",
                "launch-read",
                "reader-close",
                "flush",
                "drain",
                "stop"
            ],
            sequence);
    }

    private static SoftwareLaunchLedgerActivityObservation LaunchObservation(
        SoftwareLaunchLedgerState state)
    {
        SoftwareLaunchLedgerIntent intent = LaunchIntent();
        var record = new SoftwareLaunchLedgerRecord(
            intent,
            state == SoftwareLaunchLedgerState.Starting ? 0 : 1,
            state,
            new DateTimeOffset(
                2026,
                10,
                30,
                12,
                0,
                0,
                TimeSpan.Zero),
            ReasonCode: state == SoftwareLaunchLedgerState.Unknown
                ? "process.unknown"
                : null);
        return new(
            true,
            Array.AsReadOnly(new[] { record }));
    }

    private static SoftwareLaunchLedgerIntent LaunchIntent()
    {
        Guid launchId =
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        Guid assetId =
            Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        Guid importOperationId =
            Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        Guid publicationId =
            Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        string payloadPath =
            ".tracefold-software-publication-"
            + publicationId.ToString("N")
            + "/payload";
        return new SoftwareLaunchLedgerIntent(
            launchId,
            assetId,
            assetId,
            importOperationId,
            publicationId,
            LaunchOrdinal: 0,
            MetadataVersion: 1,
            LifecycleVersion: 1,
            ConfigFingerprint: new string('A', 64),
            ImportFingerprint: new string('B', 64),
            RelativePayloadPath: payloadPath,
            PayloadSha256: new string('C', 64),
            PayloadVersion: 1,
            RelativeExecutablePath: payloadPath + "/app.exe",
            ExecutableLength: 1,
            ExecutableSha256: new string('D', 64));
    }

    private static ISoftwareLaunchAdmissionGate NoLaunchLedger() =>
        new SoftwareLaunchAdmissionCoordinator(
            new RecordingSoftwareLaunchLedgerReader(
                [],
                () => new SoftwareLaunchLedgerActivityObservation(true, [])));

    private sealed class RecordingEditorRegistry(
        List<string>? sequence = null,
        bool throwOnFlush = false) : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor) => _ = editor;

        public Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence?.Add("flush");
            return throwOnFlush
                ? Task.FromException(new InvalidOperationException("flush failed"))
                : Task.CompletedTask;
        }
    }

    private sealed class RecordingMediaOperationCoordinator(
        List<string>? sequence = null,
        Func<CancellationToken, Task>? drain = null)
        : IMediaOperationCoordinator, IMediaOperationDrainObserver
    {
        private bool _accepting = true;

        public IMediaOperationLease Begin(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StopAcceptingAndDrainAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence?.Add("drain");
            return drain?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }

        public MediaOperationDrainObservation StopAccepting()
        {
            _accepting = false;
            return Observe();
        }

        public async Task<MediaOperationDrainObservation>
            DrainObservedAsync(CancellationToken cancellationToken)
        {
            sequence?.Add("drain");
            try
            {
                if (drain is not null)
                    await drain(cancellationToken);
                return Observe();
            }
            catch (OperationCanceledException exception)
            {
                return Observe() with
                {
                    WaitCancellationFailure = exception
                };
            }
        }

        public MediaOperationDrainObservation Observe() =>
            new(
                Revision: 1,
                Accepting: _accepting,
                ActiveLeaseCount: 0,
                CancelRequested: !_accepting,
                Drained: !_accepting,
                CancellationCallbackFailure: null,
                WaitCancellationFailure: null);
    }

    private sealed class RecordingHostStopper(
        Func<CancellationToken, Task>? callback = null) : IDesktopHostStopper
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public CancellationToken LastToken { get; private set; }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            LastToken = cancellationToken;
            return callback?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }
    }

    private sealed class RecordingComicReaderShutdown(
        List<string>? sequence = null,
        Func<CancellationToken, Task<bool>>? close = null)
        : IComicReaderShutdown
    {
        public Task<bool> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence?.Add("reader-close");
            return close?.Invoke(cancellationToken) ?? Task.FromResult(true);
        }
    }

    private sealed class RecordingAudioSessionShutdown(
        List<string>? sequence = null,
        Exception? failure = null,
        Func<CancellationToken, Task>? close = null) : IAudioSessionShutdown
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);
        public CancellationToken LastToken { get; private set; }

        public Task CloseForShutdownAsync(CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _callCount);
            sequence?.Add("audio-close");
            return close?.Invoke(cancellationToken)
                ?? (failure is null
                    ? Task.CompletedTask
                    : Task.FromException(failure));
        }
    }

    private sealed class SequencedAudioSessionShutdown(
        List<string> sequence,
        params Task[] outcomes) : IAudioSessionShutdown
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task CloseForShutdownAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int call = Interlocked.Increment(ref _callCount) - 1;
            sequence.Add("audio-close");
            return call < outcomes.Length
                ? outcomes[call]
                : Task.CompletedTask;
        }
    }

    private sealed class RecordingAudioTransportShutdown(
        List<string>? sequence = null,
        Exception? failure = null) : IAudioTransportShutdown
    {
        private int _closeCount;
        private int _sealCount;

        public int CloseCount => Volatile.Read(ref _closeCount);
        public int SealCount => Volatile.Read(ref _sealCount);

        public void SealForShutdown()
        {
            Interlocked.Increment(ref _sealCount);
            sequence?.Add("transport-seal");
        }

        public Task<Exception?> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _closeCount);
            sequence?.Add("transport-close");
            return Task.FromResult(failure);
        }
    }

    private sealed class BlockingAudioTransportShutdown(
        List<string> sequence) : IAudioTransportShutdown
    {
        private int _closeCount;

        public int CloseCount => Volatile.Read(ref _closeCount);

        public void SealForShutdown() =>
            sequence.Add("transport-seal");

        public async Task<Exception?> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _closeCount);
            sequence.Add("transport-close");
            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);
            return null;
        }
    }

    private sealed class RecordingUiWriteGate(
        List<string>? sequence = null)
        : IUiWriteGate
    {
        public IMediaOperationLease Begin(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void StopAccepting() => sequence?.Add("ui-close");
    }

    private sealed class RecordingSoftwareLaunchLedgerReader(
        List<string> sequence,
        Func<SoftwareLaunchLedgerActivityObservation> observe,
        Exception? failure = null)
        : ISoftwareLaunchLedgerReader
    {
        public SoftwareLaunchLedgerActivityQuery? LastQuery { get; private set; }

        public Task<SoftwareLaunchLedgerRecord?> FindAsync(
            Guid launchId,
            CancellationToken cancellationToken)
        {
            _ = launchId;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public Task<SoftwareLaunchLedgerActivityObservation>
            ReadNonterminalAsync(
                SoftwareLaunchLedgerActivityQuery query,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("launch-read");
            LastQuery = query;
            return failure is null
                ? Task.FromResult(observe())
                : Task.FromException<
                    SoftwareLaunchLedgerActivityObservation>(failure);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Events { get; } = [];
        public List<StructuredEvent> StructuredEvents { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Events.Add(formatter(state, exception));
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                StructuredEvents.Add(new(
                    eventId,
                    values.ToDictionary(pair => pair.Key, pair => pair.Value)));
            }
        }
    }

    private sealed class FailingReceiptLogger<T> : ILogger<T>
    {
        private int _receiptAttempts;

        public int ReceiptAttempts => Volatile.Read(ref _receiptAttempts);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _ = logLevel;
            _ = state;
            _ = exception;
            _ = formatter;
            if (eventId.Id == 2300)
            {
                Interlocked.Increment(ref _receiptAttempts);
                throw new InvalidOperationException(
                    "fixture.receipt_logger_failed");
            }
        }
    }

    private sealed record StructuredEvent(
        EventId EventId,
        IReadOnlyDictionary<string, object?> Values);

    private static bool HasReceipt<T>(
        RecordingLogger<T> logger,
        string phase,
        string status) =>
        logger.StructuredEvents.Any(entry =>
            entry.EventId.Id == 2300
            && entry.Values.TryGetValue("Phase", out object? actualPhase)
            && actualPhase?.ToString() == phase
            && entry.Values.TryGetValue("Status", out object? actualStatus)
            && actualStatus?.ToString() == status);
}
