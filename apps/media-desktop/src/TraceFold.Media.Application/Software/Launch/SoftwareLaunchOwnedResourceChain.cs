using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Resources-only child of one launch. It never stores or closes its A Host use,
/// session, borrowed parent or outer producer. Lifetime resolution and resource
/// closure are independent facts.
/// </summary>
internal sealed class SoftwareLaunchOwnedResourceChain
    : ISoftwareLaunchOwnedResources,
        ISoftwarePublicationCloseAcknowledgement
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _close = new(1, 1);
    private readonly List<IAsyncDisposable> _retained = [];
    private readonly HashSet<IAsyncDisposable> _retainedCloseConfirmed =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IAsyncDisposable, Exception>
        _retainedCloseUnknown =
            new(ReferenceEqualityComparer.Instance);
    private SoftwareLaunchLedgerIntent? _intent;
    private ISoftwareLaunchSuspendedProcess? _process;
    private bool _lifetimeResolved;
    private bool _resourcesClosed;
    private volatile bool _processCloseConfirmed;
    private bool _processDisposeCompletedWithoutAck;
    private Exception? _processCloseUnknown;
    private SoftwareLaunchTreeExitObservation? _resolvedExit;
    private Exception? _firstFailure;

    public bool SoftwareLaunchLifetimeResolved
    {
        get { lock (_sync) return _lifetimeResolved; }
    }

    public bool SoftwareLaunchResourcesClosed
    {
        get { lock (_sync) return _resourcesClosed; }
    }

    public bool SoftwarePublicationCloseConfirmed =>
        SoftwareLaunchResourcesClosed;

    internal SoftwareLaunchProcessMetadata? ProcessMetadata
    {
        get { lock (_sync) return _process?.Metadata; }
    }

    internal bool ProcessCloseConfirmed
    {
        get { lock (_sync) return _processCloseConfirmed; }
    }

    public void AttachIntent(SoftwareLaunchLedgerIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        lock (_sync)
        {
            if (_intent is not null && _intent != intent)
                throw new InvalidOperationException(
                    "software.launch.resources.intent_conflict");
            _intent = intent;
        }
    }

    public void AttachProcess(ISoftwareLaunchSuspendedProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        lock (_sync)
        {
            if (_resourcesClosed)
                throw new InvalidOperationException(
                    "software.launch.resources.already_closed");
            if (_process is not null && !ReferenceEquals(_process, process))
                throw new InvalidOperationException(
                    "software.launch.resources.process_conflict");
            _process = process;
        }
    }

    public void AttachRetainedResource(IAsyncDisposable retained)
    {
        ArgumentNullException.ThrowIfNull(retained);
        if (ReferenceEquals(retained, this)
            || retained is ISoftwareLaunchHostUse
            or ISoftwareLaunchRun
            or ISoftwareLaunchSuspendedProcess)
            throw new InvalidOperationException(
                "software.launch.resources.retained_resource_invalid");
        lock (_sync)
        {
            if (_resourcesClosed)
                throw new InvalidOperationException(
                    "software.launch.resources.already_closed");
            if (!_retained.Any(item => ReferenceEquals(item, retained)))
                _retained.Add(retained);
        }
    }

    public void RetainPrimary(Exception? primary)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var owners = new List<IAsyncDisposable>();
        Exception? root = primary;
        var pending = new Stack<Exception>();
        if (primary is not null)
            pending.Push(primary);
        while (pending.Count != 0)
        {
            Exception current = pending.Pop();
            if (!seen.Add(current))
                continue;
            IAsyncDisposable? retained = current switch
            {
                SoftwareImportException import => import.RetainedResource,
                SoftwareStagingException staging => staging.RetainedOperation,
                SoftwareLaunchProducerException launch =>
                    launch.RetainedResource,
                _ => null
            };
            if (retained is not null && !ReferenceEquals(retained, this)
                && retained is not (ISoftwareLaunchHostUse
                    or ISoftwareLaunchRun
                    or ISoftwareLaunchSuspendedProcess))
                owners.Add(retained);
            if (current is AggregateException aggregate)
            {
                for (int index = aggregate.InnerExceptions.Count - 1;
                    index >= 0; index--)
                    pending.Push(aggregate.InnerExceptions[index]);
            }
            else if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }
        _close.Wait();
        try
        {
            lock (_sync)
            {
                _firstFailure ??= root;
                bool addedAfterClose = false;
                foreach (IAsyncDisposable owner in owners.AsEnumerable().Reverse())
                    if (!_retained.Any(item => ReferenceEquals(item, owner)))
                    {
                        _retained.Add(owner);
                        addedAfterClose |= _resourcesClosed;
                    }
                if (addedAfterClose)
                    _resourcesClosed = false;
            }
        }
        finally
        {
            _close.Release();
        }
    }

    public void MarkNoProcessCreated()
    {
        lock (_sync)
        {
            if (_process is not null)
                throw new InvalidOperationException(
                    "software.launch.resources.process_exists");
            _lifetimeResolved = true;
        }
    }

    public async Task<SoftwareLaunchTreeExitObservation>
        WaitForTreeExitAsync(CancellationToken cancellationToken)
    {
        ISoftwareLaunchSuspendedProcess process;
        lock (_sync)
        {
            if (_resolvedExit is { } resolved)
                return resolved;
            process = _process ?? throw new InvalidOperationException(
                "software.launch.resources.process_missing");
        }
        SoftwareLaunchTreeExitObservation observation =
            await process.WaitForTreeExitAsync(cancellationToken);
        SoftwareLaunchControlledTreeExitEvidence? evidence =
            observation.Evidence;
        SoftwareLaunchLedgerIntent? intent;
        lock (_sync)
            intent = _intent;
        if (observation.Knowledge == SoftwareLaunchTreeExitKnowledge.Exited
            && evidence is not null
            && evidence.EvidenceId != Guid.Empty
            && intent is not null
            && evidence.LaunchId == intent.LaunchId
            && StringComparer.Ordinal.Equals(evidence.ConfigFingerprint,
                intent.ConfigFingerprint))
        {
            // The ledger/state machine remains the authoritative binding
            // check. The holder only accepts a complete non-empty observation
            // here and never promotes a bare Exited result.
            lock (_sync)
                if (_intent == intent
                    && StringComparer.Ordinal.Equals(
                        evidence.ConfigFingerprint,
                        intent.ConfigFingerprint))
                {
                    _lifetimeResolved = true;
                    _resolvedExit = observation;
                }
        }
        return observation;
    }

    public async Task<SoftwareLaunchTreeExitObservation>
        TerminateNeverResumedAndWaitAsync(
            CancellationToken cancellationToken)
    {
        ISoftwareLaunchSuspendedProcess process;
        lock (_sync)
        {
            process = _process ?? throw new InvalidOperationException(
                "software.launch.resources.process_missing");
        }
        SoftwareLaunchTreeExitObservation observation =
            await process.TerminateNeverResumedAndWaitAsync(cancellationToken);
        SoftwareLaunchControlledTreeExitEvidence? evidence =
            observation.Evidence;
        SoftwareLaunchLedgerIntent? intent;
        lock (_sync)
            intent = _intent;
        if (observation.Knowledge == SoftwareLaunchTreeExitKnowledge.Exited
            && evidence is not null
            && evidence.EvidenceId != Guid.Empty
            && intent is not null
            && evidence.LaunchId == intent.LaunchId
            && StringComparer.Ordinal.Equals(evidence.ConfigFingerprint,
                intent.ConfigFingerprint))
        {
            lock (_sync)
                if (_intent == intent)
                {
                    _lifetimeResolved = true;
                    _resolvedExit = observation;
                }
        }
        return observation;
    }

    public async ValueTask DisposeAsync()
    {
        await _close.WaitAsync();
        try
        {
            if (_resourcesClosed) return;
            if (!_lifetimeResolved)
                throw new InvalidOperationException(
                    "software.launch.resources.lifetime_unresolved");

            ISoftwareLaunchSuspendedProcess? process;
            IAsyncDisposable[] retained;
            lock (_sync)
            {
                process = _process;
                retained = _retained.ToArray();
            }

            var failures = new List<Exception>();
            if (process is not null && !_processCloseConfirmed)
            {
                if (_processDisposeCompletedWithoutAck)
                {
                    failures.Add(_processCloseUnknown
                        ?? new InvalidOperationException(
                            "software.launch.process.close_unconfirmed"));
                }
                else
                {
                    try
                    {
                        await process.DisposeAsync();
                        if (!process.SoftwarePublicationCloseConfirmed)
                        {
                            _processDisposeCompletedWithoutAck = true;
                            throw new InvalidOperationException(
                                "software.launch.process.close_unconfirmed");
                        }
                        _processCloseConfirmed = true;
                        _processCloseUnknown = null;
                    }
                    catch (Exception error)
                    {
                        _processCloseUnknown = error;
                        failures.Add(error);
                    }
                }
            }
            for (int index = retained.Length - 1; index >= 0; index--)
            {
                IAsyncDisposable owner = retained[index];
                if (_retainedCloseConfirmed.Contains(owner))
                    continue;
                if (_retainedCloseUnknown.TryGetValue(owner,
                        out Exception? unknown))
                {
                    failures.Add(unknown);
                    continue;
                }
                try
                {
                    await owner.DisposeAsync();
                    if (owner is not
                            ISoftwarePublicationCloseAcknowledgement
                            {
                                SoftwarePublicationCloseConfirmed: true
                            })
                        throw new InvalidOperationException(
                            "software.launch.resources.child_close_unconfirmed");
                    _retainedCloseConfirmed.Add(owner);
                }
                catch (Exception error)
                {
                    _retainedCloseUnknown.Add(owner, error);
                    failures.Add(error);
                }
            }
            if (failures.Count != 0)
            {
                _firstFailure ??= failures[0];
                throw new AggregateException(
                    "software.launch.resources.close_unknown", failures);
            }

            lock (_sync)
            {
                _process = null;
                _retained.Clear();
                _retainedCloseConfirmed.Clear();
                _retainedCloseUnknown.Clear();
                _resourcesClosed = true;
            }
        }
        finally
        {
            _close.Release();
        }
    }

    internal Exception? FirstFailure => _firstFailure;
}
