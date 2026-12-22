using TraceFold.Media.Application.Preview;

namespace TraceFold.Media.Desktop.Controls;

internal sealed class MediaPreviewReadLeaseOwner
{
    private IPreviewReadLease? _applied;
    private readonly List<RetiredReadLease> _retired = [];

    public IPreviewReadLease? Applied => _applied;

    public int RetiredCount => _retired.Count;

    public void SetApplied(IPreviewReadLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        _applied = lease;
    }

    public async Task ReleaseAppliedAsync(
        IPreviewReadLease expectedLease,
        Func<Task> closePresentation)
    {
        ArgumentNullException.ThrowIfNull(expectedLease);
        ArgumentNullException.ThrowIfNull(closePresentation);
        if (!ReferenceEquals(_applied, expectedLease))
            return;

        // Resource/native and media-operation cleanup must be confirmed before
        // the lifecycle read-use leaves this owner. Any failure leaves the same
        // lease reachable for an explicit later retry.
        await closePresentation();
        await expectedLease.DisposeAsync();
        if (ReferenceEquals(_applied, expectedLease))
            _applied = null;
    }

    public async Task RetireUnappliedAsync(IPreviewReadLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (ReferenceEquals(_applied, lease))
            return;

        RetiredReadLease? existing = _retired.FirstOrDefault(
            item => ReferenceEquals(item.Lease, lease));
        try
        {
            await lease.DisposeAsync();
            if (existing is not null)
                _retired.Remove(existing);
        }
        catch (Exception firstFailure)
        {
            if (existing is null)
            {
                _retired.Add(new RetiredReadLease(
                    lease,
                    firstFailure));
            }
            throw;
        }
    }

    public async Task RetryRetiredAsync()
    {
        var failures = new List<Exception>();
        foreach (RetiredReadLease retired in _retired.ToArray())
        {
            try
            {
                await retired.Lease.DisposeAsync();
                _retired.Remove(retired);
            }
            catch (Exception retryFailure)
            {
                failures.Add(new AggregateException(
                    retired.FirstFailure,
                    retryFailure));
            }
        }

        if (failures.Count == 1)
            throw failures[0];
        if (failures.Count > 1)
            throw new AggregateException(failures);
    }

    private sealed record RetiredReadLease(
        IPreviewReadLease Lease,
        Exception FirstFailure);
}

internal sealed class MediaPreviewLeaseCancellation
{
    private CancellationTokenRegistration _registration;

    public void Bind(
        CancellationToken cancellationToken,
        Action scheduleStop)
    {
        ArgumentNullException.ThrowIfNull(scheduleStop);
        CancellationTokenRegistration replacement =
            cancellationToken.Register(scheduleStop);
        CancellationTokenRegistration previous = _registration;
        _registration = replacement;
        previous.Dispose();
    }

    public void Clear()
    {
        CancellationTokenRegistration current = _registration;
        _registration = default;
        current.Dispose();
    }
}
