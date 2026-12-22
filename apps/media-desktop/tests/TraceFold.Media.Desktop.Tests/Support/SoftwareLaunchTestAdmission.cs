using TraceFold.Media.Application.Software.Launch;

namespace TraceFold.Media.Desktop.Tests.Support;

internal static class SoftwareLaunchTestAdmission
{
    public static ISoftwareLaunchAdmissionGate Empty() =>
        new SoftwareLaunchAdmissionCoordinator(new EmptyLedgerReader());

    private sealed class EmptyLedgerReader : ISoftwareLaunchLedgerReader
    {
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
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SoftwareLaunchLedgerActivityObservation(true, []));
        }
    }
}
