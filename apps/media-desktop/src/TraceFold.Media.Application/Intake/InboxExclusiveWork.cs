namespace TraceFold.Media.Application.Intake;

public enum InboxExclusiveWorkKind
{
    Scan,
    ExplicitImport
}

public sealed record InboxExclusiveWorkStatus(
    bool ScanActive,
    bool ScanPending,
    bool ExplicitImportActive,
    bool ExplicitImportPending)
{
    public static InboxExclusiveWorkStatus Idle { get; } =
        new(false, false, false, false);
}

public interface IInboxExclusiveWorkGate
{
    InboxExclusiveWorkStatus Status { get; }

    Task<IAsyncDisposable> EnterAsync(
        InboxExclusiveWorkKind kind,
        CancellationToken cancellationToken);
}

/// <summary>
/// Serializes Inbox scans and explicit folder imports without changing either
/// operation's existing cancellation or persistence semantics.
/// </summary>
public sealed class InboxExclusiveWorkGate : IInboxExclusiveWorkGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private int _scanActive;
    private int _scanPending;
    private int _explicitActive;
    private int _explicitPending;

    public InboxExclusiveWorkStatus Status
    {
        get
        {
            lock (_sync)
            {
                return new InboxExclusiveWorkStatus(
                    _scanActive != 0,
                    _scanPending != 0,
                    _explicitActive != 0,
                    _explicitPending != 0);
            }
        }
    }

    public async Task<IAsyncDisposable> EnterAsync(
        InboxExclusiveWorkKind kind,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        ChangePending(kind, +1);
        try
        {
            await _gate.WaitAsync(cancellationToken);
        }
        catch
        {
            ChangePending(kind, -1);
            throw;
        }

        ChangeEntered(kind);
        return new Lease(this, kind);
    }

    private void ChangePending(InboxExclusiveWorkKind kind, int delta)
    {
        lock (_sync)
        {
            if (kind == InboxExclusiveWorkKind.Scan)
                _scanPending += delta;
            else
                _explicitPending += delta;
            EnsureNonNegative();
        }
    }

    private void ChangeEntered(InboxExclusiveWorkKind kind)
    {
        lock (_sync)
        {
            if (kind == InboxExclusiveWorkKind.Scan)
            {
                _scanPending--;
                _scanActive++;
            }
            else
            {
                _explicitPending--;
                _explicitActive++;
            }

            EnsureNonNegative();
        }
    }

    private void Release(InboxExclusiveWorkKind kind)
    {
        lock (_sync)
        {
            if (kind == InboxExclusiveWorkKind.Scan)
                _scanActive--;
            else
                _explicitActive--;
            EnsureNonNegative();
        }

        _gate.Release();
    }

    private void EnsureNonNegative()
    {
        if (_scanActive < 0 || _scanPending < 0
            || _explicitActive < 0 || _explicitPending < 0)
            throw new InvalidOperationException(
                "The exclusive inbox work counters are invalid.");
    }

    private sealed class Lease(
        InboxExclusiveWorkGate owner,
        InboxExclusiveWorkKind kind) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.Release(kind);
            return ValueTask.CompletedTask;
        }
    }
}
