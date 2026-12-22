using TraceFold.Media.Application.Ingest;

namespace TraceFold.Media.Desktop.Services;

public interface IUiWriteGate
{
    IMediaOperationLease Begin(CancellationToken cancellationToken);

    void StopAccepting();
}

public sealed class UiWriteGate(
    IMediaOperationCoordinator operations) : IUiWriteGate
{
    private readonly object _sync = new();
    private readonly IMediaOperationCoordinator _operations =
        operations ?? throw new ArgumentNullException(nameof(operations));
    private bool _accepting = true;

    public IMediaOperationLease Begin(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_accepting)
            {
                throw new MediaOperationRejectedException();
            }

            return _operations.Begin(cancellationToken);
        }
    }

    public void StopAccepting()
    {
        lock (_sync)
        {
            _accepting = false;
        }
    }
}
