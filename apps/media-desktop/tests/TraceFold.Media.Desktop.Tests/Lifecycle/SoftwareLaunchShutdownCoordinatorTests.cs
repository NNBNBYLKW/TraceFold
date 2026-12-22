using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class SoftwareLaunchShutdownCoordinatorTests
{
    [Fact]
    public async Task Ready_releases_launch_owners_before_ui_and_host_teardown()
    {
        var sequence = new List<string>();
        var service = new RecordingLaunchService(
            sequence,
            _ => ValueTask.FromResult(SuccessClose()));
        var coordinator = CreateCoordinator(
            sequence,
            ReadyAdmission(sequence),
            service);

        bool stopped =
            await coordinator.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(stopped);
        Assert.Equal(["ui-stop", "admission", "service-close", "flush",
            "media-drain", "host-stop"], sequence);
        Assert.Equal(1, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task Maintenance_and_nonready_admission_do_not_close_or_teardown()
    {
        await AssertEarlyExitAsync(
            new SoftwareLaunchAdmissionException(
                SoftwareLaunchAdmissionErrorCode.AlreadySealed));

        foreach (SoftwareLaunchAdmissionState state in
            new[]
            {
                SoftwareLaunchAdmissionState.Blocked,
                SoftwareLaunchAdmissionState.Unknown
            })
        {
            await AssertEarlyExitAsync(observation:
                new SoftwareLaunchAdmissionSealObservation(
                    state,
                    new SoftwareLaunchLedgerBlockerProjection(
                        state == SoftwareLaunchAdmissionState.Blocked
                            ? SoftwareLaunchLedgerActivityState.Blocked
                            : SoftwareLaunchLedgerActivityState.Unknown,
                        Array.Empty<SoftwareLaunchLedgerActivityBlocker>())));
        }

    }

    [Fact]
    public async Task Close_exception_active_or_failed_owner_keeps_ui_and_host()
    {
        var activeOwner = ActiveOwner();
        var failures = new[]
        {
            new SoftwareLaunchProducerException(
                "software.launch.fixture_cleanup_unknown",
                SoftwareLaunchProducerStatus.Unknown),
            new InvalidOperationException("fixture close failed")
        };
        Func<int, ValueTask<SoftwareLaunchServiceCloseObservation>>[]
            closeBehaviors =
        [
            _ => ValueTask.FromException<
                SoftwareLaunchServiceCloseObservation>(
                new InvalidOperationException("close threw")),
            _ => ValueTask.FromException<
                SoftwareLaunchServiceCloseObservation>(
                new OperationCanceledException("close cancelled")),
            _ => ValueTask.FromResult(new SoftwareLaunchServiceCloseObservation(
                true, Array.AsReadOnly(new[] { activeOwner }),
                Array.Empty<Exception>())),
            _ => ValueTask.FromResult(new SoftwareLaunchServiceCloseObservation(
                false, Array.Empty<SoftwareLaunchRunOwner>(),
                Array.Empty<Exception>())),
            _ => ValueTask.FromResult(new SoftwareLaunchServiceCloseObservation(
                true, Array.Empty<SoftwareLaunchRunOwner>(),
                Array.AsReadOnly(failures)))
        ];

        foreach (var closeBehavior in closeBehaviors)
        {
            var sequence = new List<string>();
            var service =
                new RecordingLaunchService(sequence, closeBehavior);
            var coordinator = CreateCoordinator(
                sequence, ReadyAdmission(sequence), service);

            bool stopped = await coordinator.StopAsync(
                TestContext.Current.CancellationToken);

            Assert.False(stopped);
            Assert.Equal(["ui-stop", "admission", "service-close"], sequence);
            Assert.Equal(1, sequence.Count(item => item == "ui-stop"));
            Assert.DoesNotContain("host-stop", sequence);
            Assert.Equal(0, service.DisposeCalls);
            Assert.Contains(coordinator.Failures, failure =>
                failure.Code
                    == "desktop.shutdown.software_launch_owner_close_failed");
        }
    }

    [Fact]
    public async Task Failed_close_can_be_retried_by_the_same_coordinator()
    {
        var sequence = new List<string>();
        var service = new RecordingLaunchService(
            sequence,
            calls => calls == 1
                ? ValueTask.FromResult(
                    new SoftwareLaunchServiceCloseObservation(
                        false, Array.AsReadOnly(new[] { ActiveOwner() }),
                        Array.Empty<Exception>()))
                : ValueTask.FromResult(SuccessClose()));
        var coordinator = CreateCoordinator(
            sequence, ReadyAdmission(sequence), service);

        bool first =
            await coordinator.StopAsync(TestContext.Current.CancellationToken);

        Assert.False(first);
        Assert.Equal(1, service.CloseCalls);
        Assert.DoesNotContain("host-stop", sequence);

        bool second =
            await coordinator.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(second);
        Assert.Equal(2, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
        Assert.Equal(1, sequence.Count(item => item == "host-stop"));
        Assert.Equal(
            [
                "ui-stop",
                "admission",
                "service-close",
                "ui-stop",
                "admission",
                "service-close",
                "flush",
                "media-drain",
                "host-stop"
            ],
            sequence);
    }

    [Fact]
    public async Task Waiting_close_uses_linked_cancellation_then_retries_once()
    {
        var sequence = new List<string>();
        var service = new RecordingLaunchService(
            sequence,
            _ => ValueTask.FromResult(SuccessClose()))
        {
            WaitForCancellation = true
        };
        var coordinator = CreateCoordinator(
            sequence, ReadyAdmission(sequence), service);
        using var cancellation = new CancellationTokenSource();

        Task<bool> firstStop =
            coordinator.StopAsync(cancellation.Token);
        await service.Entered.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.False(await firstStop);
        Assert.True(service.LastToken.CanBeCanceled);
        Assert.True(service.LastToken.IsCancellationRequested);
        Assert.Equal(["ui-stop", "admission", "service-close"], sequence);
        Assert.Equal(1, sequence.Count(item => item == "ui-stop"));
        Assert.DoesNotContain("host-stop", sequence);

        service.WaitForCancellation = false;
        Assert.True(await coordinator.StopAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(2, service.CloseCalls);
        Assert.Equal(1, sequence.Count(item => item == "host-stop"));
        Assert.Equal(
            [
                "ui-stop",
                "admission",
                "service-close",
                "ui-stop",
                "admission",
                "service-close",
                "flush",
                "media-drain",
                "host-stop"
            ],
            sequence);
    }

    [Fact]
    public async Task Maintenance_blocked_and_unknown_admission_can_retry_to_ready()
    {
        Func<CancellationToken, Task<SoftwareLaunchAdmissionSealObservation>>[]
            firstResponses =
        [
            _ => Task.FromException<SoftwareLaunchAdmissionSealObservation>(
                new SoftwareLaunchAdmissionException(
                    SoftwareLaunchAdmissionErrorCode.AlreadySealed)),
            _ => Task.FromResult(NonreadyObservation(
                SoftwareLaunchAdmissionState.Blocked)),
            _ => Task.FromResult(NonreadyObservation(
                SoftwareLaunchAdmissionState.Unknown))
        ];

        foreach (var firstResponse in firstResponses)
        {
            var sequence = new List<string>();
            var admission = new RetryingAdmissionGate(
                sequence, firstResponse);
            var service = new RecordingLaunchService(
                sequence,
                _ => ValueTask.FromResult(SuccessClose()));
            var coordinator = CreateCoordinator(
                sequence, admission, service);

            Assert.False(await coordinator.StopAsync(
                TestContext.Current.CancellationToken));
            Assert.Equal(0, service.CloseCalls);
            Assert.DoesNotContain("host-stop", sequence);

            Assert.True(await coordinator.StopAsync(
                TestContext.Current.CancellationToken));
            Assert.Equal(1, service.CloseCalls);
            Assert.Equal(1, sequence.Count(item => item == "host-stop"));
        }
    }

    private static async Task AssertEarlyExitAsync(
        SoftwareLaunchAdmissionException? exception = null,
        SoftwareLaunchAdmissionSealObservation? observation = null)
    {
        var sequence = new List<string>();
        var service = new RecordingLaunchService(
            sequence,
            _ => ValueTask.FromResult(SuccessClose()));
        var admission = new RecordingAdmissionGate(
            sequence, exception, observation);
        var coordinator = CreateCoordinator(sequence, admission, service);

        bool stopped = await coordinator.StopAsync(
            TestContext.Current.CancellationToken);

        Assert.False(stopped);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
        Assert.Equal(["ui-stop", "admission"], sequence);
    }

    private static AppShutdownCoordinator CreateCoordinator(
        List<string> sequence,
        ISoftwareLaunchAdmissionGate admission,
        ISoftwareLaunchService service)
    {
        var media = new RecordingMediaOperations(sequence);
        return new AppShutdownCoordinator(
            new RecordingEditorRegistry(sequence),
            media,
            new RecordingUiWriteGate(sequence),
            new RecordingHostStopper(sequence),
            new RecordingLogger<AppShutdownCoordinator>(),
            admission,
            timeout: TimeSpan.FromSeconds(1),
            mediaDrainObserver: media,
            softwareLaunchService: service);
    }

    private static ISoftwareLaunchAdmissionGate ReadyAdmission(
        List<string> events) =>
        new RecordingAdmissionGate(
            events,
            observation: new SoftwareLaunchAdmissionSealObservation(
                SoftwareLaunchAdmissionState.Ready,
                new SoftwareLaunchLedgerBlockerProjection(
                    SoftwareLaunchLedgerActivityState.Clear,
                    Array.Empty<SoftwareLaunchLedgerActivityBlocker>())));

    private static SoftwareLaunchAdmissionSealObservation
        ReadyObservation() =>
        new(
            SoftwareLaunchAdmissionState.Ready,
            new SoftwareLaunchLedgerBlockerProjection(
                SoftwareLaunchLedgerActivityState.Clear,
                Array.Empty<SoftwareLaunchLedgerActivityBlocker>()));

    private static SoftwareLaunchAdmissionSealObservation
        NonreadyObservation(SoftwareLaunchAdmissionState state) =>
        new(
            state,
            new SoftwareLaunchLedgerBlockerProjection(
                state == SoftwareLaunchAdmissionState.Blocked
                    ? SoftwareLaunchLedgerActivityState.Blocked
                    : SoftwareLaunchLedgerActivityState.Unknown,
                Array.Empty<SoftwareLaunchLedgerActivityBlocker>()));

    private static SoftwareLaunchServiceCloseObservation SuccessClose() =>
        new(true, Array.Empty<SoftwareLaunchRunOwner>(),
            Array.Empty<Exception>());

    private static SoftwareLaunchRunOwner ActiveOwner() => new(
        Guid.Parse("10000000-0000-0000-0000-0000000000aa"),
        current: null,
        run: null,
        retainedResource: new DummyRetainer());

    private sealed class RecordingAdmissionGate(
        List<string> events,
        SoftwareLaunchAdmissionException? exception = null,
        SoftwareLaunchAdmissionSealObservation? observation = null)
        : ISoftwareLaunchAdmissionGate
    {
        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("admission");
            if (exception is not null)
                return Task.FromException<
                    SoftwareLaunchAdmissionSealObservation>(exception);
            return Task.FromResult(observation
                ?? throw new InvalidOperationException(
                    "fixture admission missing"));
        }
    }

    private sealed class RetryingAdmissionGate(
        List<string> events,
        Func<CancellationToken,
            Task<SoftwareLaunchAdmissionSealObservation>> firstResponse)
        : ISoftwareLaunchAdmissionGate
    {
        private int calls;

        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("admission");
            return Interlocked.Increment(ref calls) == 1
                ? firstResponse(cancellationToken)
                : Task.FromResult(ReadyObservation());
        }
    }

    private sealed class RecordingLaunchService(
        List<string> events,
        Func<int, ValueTask<SoftwareLaunchServiceCloseObservation>>
            closeBehavior) : ISoftwareLaunchService
    {
        public int CloseCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public bool WaitForCancellation { get; set; }
        public CancellationToken LastToken { get; private set; }
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<SoftwareLaunchServiceResult> StartAsync(
            SoftwareLaunchServiceRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public bool TryGetRunOwner(Guid launchId,
            out SoftwareLaunchRunOwner? owner)
        {
            owner = null;
            return false;
        }

        public bool TryGetObservationStatus(Guid launchId,
            out SoftwareLaunchServiceObservation? observation)
        {
            observation = null;
            return false;
        }

        public ValueTask<SoftwareLaunchServiceObservation>
            RetryObservationAsync(Guid launchId,
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async ValueTask<SoftwareLaunchServiceCloseObservation> CloseAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CloseCalls++;
            LastToken = cancellationToken;
            events.Add("service-close");
            Entered.TrySetResult();
            if (WaitForCancellation)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan,
                    cancellationToken);
            }
            return await closeBehavior(CloseCalls);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingEditorRegistry(List<string> events)
        : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor) { }

        public Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("flush");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingMediaOperations(List<string> events)
        : IMediaOperationCoordinator, IMediaOperationDrainObserver
    {
        private bool accepting = true;

        public IMediaOperationLease Begin(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StopAcceptingAndDrainAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public MediaOperationDrainObservation StopAccepting()
        {
            accepting = false;
            return Observe();
        }

        public Task<MediaOperationDrainObservation> DrainObservedAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("media-drain");
            accepting = false;
            return Task.FromResult(Observe());
        }

        public MediaOperationDrainObservation Observe() => new(
            Revision: 1,
            Accepting: accepting,
            ActiveLeaseCount: 0,
            CancelRequested: !accepting,
            Drained: !accepting,
            CancellationCallbackFailure: null,
            WaitCancellationFailure: null);
    }

    private sealed class RecordingUiWriteGate(List<string> events)
        : IUiWriteGate
    {
        public IMediaOperationLease Begin(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void StopAccepting() => events.Add("ui-stop");
    }

    private sealed class RecordingHostStopper(List<string> events)
        : IDesktopHostStopper
    {
        public Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("host-stop");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
        }
    }

    private sealed class DummyRetainer : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
