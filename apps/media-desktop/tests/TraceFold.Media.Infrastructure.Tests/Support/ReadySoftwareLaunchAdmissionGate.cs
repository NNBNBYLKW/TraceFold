using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Infrastructure.Tests.Support;

internal sealed class ReadySoftwareLaunchAdmissionGate
    : ISoftwareLaunchAdmissionGate
{
    public int BeginStartupCalls { get; private set; }
    public int ActiveStartupLeases { get; private set; }
    public int ReleasedStartupLeases { get; private set; }
    public int BeginAttemptCalls { get; private set; }
    public int MaintenanceSealCalls { get; private set; }
    public int ReleasedMaintenanceLeases { get; private set; }
    public int ActiveMaintenanceLeases { get; private set; }

    public ISoftwareLaunchStartupAdmissionLease BeginStartup(
        SoftwareLaunchAdmissionRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeginStartupCalls++;
        ActiveStartupLeases++;
        return new StartupLease(this, request, cancellationToken);
    }

    public ISoftwareLaunchAdmissionLease BeginAttempt(
        SoftwareLaunchLedgerIntent intent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeginAttemptCalls++;
        return new AttemptLease(intent, cancellationToken);
    }

    public Task<ISoftwareLaunchMaintenanceLease>
        SealForMaintenanceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MaintenanceSealCalls++;
        ActiveMaintenanceLeases++;
        return Task.FromResult<ISoftwareLaunchMaintenanceLease>(
            new MaintenanceLease(this));
    }

    public Task<SoftwareLaunchAdmissionSealObservation>
        SealForShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SoftwareLaunchAdmissionSealObservation(
            SoftwareLaunchAdmissionState.Ready,
            new SoftwareLaunchLedgerBlockerProjection(
                SoftwareLaunchLedgerActivityState.Clear,
                [])));
    }

    private sealed class AttemptLease(
        SoftwareLaunchLedgerIntent intent,
        CancellationToken cancellationToken)
        : ISoftwareLaunchAdmissionLease
    {
        private readonly CancellationToken _cancellationToken =
            cancellationToken;

        public SoftwareLaunchLedgerIntent Intent { get; } = intent;
        public CancellationToken CancellationToken =>
            _cancellationToken;

        public void EnsureActive() =>
            _cancellationToken.ThrowIfCancellationRequested();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StartupLease(
        ReadySoftwareLaunchAdmissionGate owner,
        SoftwareLaunchAdmissionRequest request,
        CancellationToken cancellationToken)
        : ISoftwareLaunchStartupAdmissionLease
    {
        private readonly CancellationToken _cancellationToken =
            cancellationToken;
        private int _disposed;

        public SoftwareLaunchAdmissionRequest Request { get; } = request;
        public CancellationToken CancellationToken =>
            _cancellationToken;

        public void EnsureActive()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ActiveStartupLeases--;
                owner.ReleasedStartupLeases++;
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MaintenanceLease(
        ReadySoftwareLaunchAdmissionGate owner)
        : ISoftwareLaunchMaintenanceLease
    {
        public SoftwareLaunchAdmissionSealObservation Observation { get; } =
            new(
                SoftwareLaunchAdmissionState.Ready,
                new SoftwareLaunchLedgerBlockerProjection(
                    SoftwareLaunchLedgerActivityState.Clear,
                    []));

        public ValueTask DisposeAsync()
        {
            owner.ActiveMaintenanceLeases--;
            owner.ReleasedMaintenanceLeases++;
            return ValueTask.CompletedTask;
        }
    }
}
