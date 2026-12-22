using System.Collections.Concurrent;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Strong owner for one launch result. The service keeps this object alive even
/// if a caller discards the returned task or result.
/// </summary>
public sealed class SoftwareLaunchRunOwner : IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly ISoftwareLaunchRun? _run;
    private readonly Action<SoftwareLaunchRunOwner>? _onReleased;
    private Action<Exception>? _observationFailureSink;
    private readonly SoftwareLaunchLedgerIntent? _boundIntent;
    private readonly SoftwareLaunchProcessMetadata? _runProcessMetadataBinding;
    private readonly List<IAsyncDisposable> _retainedResources = [];
    private readonly HashSet<IAsyncDisposable> _retainedCloseConfirmed =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAsyncDisposable>
        _retainedDisposeCompletedWithoutAck =
            new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IAsyncDisposable, Exception>
        _retainedCloseUnknown =
            new(ReferenceEqualityComparer.Instance);
    private SoftwareLaunchLedgerRecord? _current;
    private Exception? _bindingFailure;
    private bool _runReleased;
    private int _released;

    public SoftwareLaunchRunOwner(
        Guid launchId,
        SoftwareLaunchLedgerRecord? current,
        ISoftwareLaunchRun? run,
        IAsyncDisposable? retainedResource)
        : this(launchId, current, run, retainedResource, onReleased: null)
    {
    }

    internal SoftwareLaunchRunOwner(
        Guid launchId,
        SoftwareLaunchLedgerRecord? current,
        ISoftwareLaunchRun? run,
        IAsyncDisposable? retainedResource,
        Action<SoftwareLaunchRunOwner>? onReleased)
    {
        if (launchId == Guid.Empty)
            throw new ArgumentException(
                "software.launch.owner_launch_id_invalid",
                nameof(launchId));
        if (run is null && retainedResource is null)
            throw new ArgumentException(
                "software.launch.owner_empty",
                nameof(retainedResource));
        Exception? bindingFailure = null;
        if (run is not null && run.LaunchId != launchId)
            bindingFailure = new ArgumentException(
                "software.launch.owner_run_identity_mismatch", nameof(run));
        if (current is not null && current.Intent.LaunchId != launchId)
            bindingFailure ??= new ArgumentException(
                "software.launch.owner_record_identity_mismatch",
                nameof(current));
        if (current is null && run is not null)
            current = run.Current;
        if (current is not null)
        {
            try
            {
                SoftwareLaunchLedgerStateMachine.ValidateRecord(current);
            }
            catch (Exception error)
            {
                bindingFailure ??= error;
            }
        }
        if (run is not null && current is not null
            && run.Current != current)
            bindingFailure ??= new ArgumentException(
                "software.launch.owner_run_record_mismatch", nameof(run));
        if (run is not null && current?.ProcessMetadata is not null
            && run.ProcessMetadataBinding != current.ProcessMetadata)
            bindingFailure ??= new InvalidOperationException(
                "software.launch.owner_process_metadata_binding_unknown");
        LaunchId = launchId;
        _current = current;
        _boundIntent = current?.Intent;
        _bindingFailure = bindingFailure;
        _run = run;
        _runProcessMetadataBinding = run?.ProcessMetadataBinding;
        if (retainedResource is not null)
            AddRetainedResource(retainedResource);
        _onReleased = onReleased;
    }

    public Guid LaunchId { get; }
    public SoftwareLaunchLedgerRecord? Current => Volatile.Read(ref _current);
    public Exception? BindingFailure => _bindingFailure;
    public bool IsReleased => Volatile.Read(ref _released) != 0;
    internal bool HasRun => _run is not null;

    internal void SetObservationFailureSink(Action<Exception> sink) =>
        _observationFailureSink = sink
            ?? throw new ArgumentNullException(nameof(sink));

    internal void RecordObservationFailure(Exception error) =>
        _observationFailureSink?.Invoke(error);

    public async Task<SoftwareLaunchLedgerRecord> WaitForExitAsync(
        CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken);
        try
        {
            ThrowIfBindingInvalid();
            if (IsReleased)
                return Current ?? throw new SoftwareLaunchProducerException(
                    "software.launch.owner_record_missing",
                    SoftwareLaunchProducerStatus.Unknown);
            if (Current is { } terminal
                && SoftwareLaunchLedgerStateMachine.IsTerminal(terminal.State))
            {
                await ReleaseOwnedResourcesAsync(CancellationToken.None);
                return Current!;
            }
            if (_run is null)
                throw new SoftwareLaunchProducerException(
                    "software.launch.owner_no_run",
                    SoftwareLaunchProducerStatus.Unknown, Current, null,
                    retainedResource: FirstRetainedResource());
            SoftwareLaunchLedgerRecord before = Current
                ?? throw new SoftwareLaunchProducerException(
                    "software.launch.owner_record_missing",
                    SoftwareLaunchProducerStatus.Unknown, null, _run,
                    retainedResource: FirstRetainedResource());
            SoftwareLaunchLedgerRecord completed;
            try
            {
                completed = await _run.WaitForExitAsync(cancellationToken);
            }
            catch (Exception error)
            {
                AdoptRetainedResources(error);
                throw;
            }
            ValidateRunAdvance(before, completed);
            _current = completed;
            if (!SoftwareLaunchLedgerStateMachine.IsTerminal(completed.State))
                return completed;
            await ReleaseOwnedResourcesAsync(CancellationToken.None);
            return Current!;
        }
        finally
        {
            _serial.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _serial.WaitAsync();
        try
        {
            ThrowIfBindingInvalid();
            if (IsReleased)
                return;
            if (Current is not { } current
                || !SoftwareLaunchLedgerStateMachine.IsTerminal(
                    current.State))
                throw new SoftwareLaunchProducerException(
                    "software.launch.owner_active",
                    SoftwareLaunchProducerStatus.Unknown, Current, _run,
                    retainedResource: FirstRetainedResource());
            await ReleaseOwnedResourcesAsync(CancellationToken.None);
        }
        finally
        {
            _serial.Release();
        }
    }

    internal async Task DrainForServiceAsync(
        CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken);
        try
        {
            ThrowIfBindingInvalid();
            if (IsReleased)
                return;
            if (_run is not null
                && (Current is not { } current
                    || !SoftwareLaunchLedgerStateMachine.IsTerminal(
                        current.State)))
            {
                SoftwareLaunchLedgerRecord before = Current
                    ?? throw new SoftwareLaunchProducerException(
                        "software.launch.owner_record_missing",
                        SoftwareLaunchProducerStatus.Unknown, null, _run,
                        retainedResource: FirstRetainedResource());
                SoftwareLaunchLedgerRecord completed;
                try
                {
                    completed =
                        await _run.WaitForExitAsync(cancellationToken);
                }
                catch (Exception error)
                {
                    AdoptRetainedResources(error);
                    throw;
                }
                ValidateRunAdvance(before, completed);
                _current = completed;
                if (!SoftwareLaunchLedgerStateMachine.IsTerminal(
                        completed.State))
                    return;
            }
            await ReleaseOwnedResourcesAsync(CancellationToken.None);
        }
        finally
        {
            _serial.Release();
        }
    }

    private void ValidateRunAdvance(
        SoftwareLaunchLedgerRecord before,
        SoftwareLaunchLedgerRecord completed)
    {
        try
        {
            SoftwareLaunchLedgerStateMachine.ValidateRecord(completed);
            if (_boundIntent is null
                || _run is null
                || completed != _run.Current
                || completed.Intent != _boundIntent
                || completed.Revision <= before.Revision
                || completed.UpdatedAtUtc < before.UpdatedAtUtc
                || !AllowsRunAdvance(before.State, completed.State)
                || !PreservesOrEstablishesProcessMetadata(before, completed))
                throw new InvalidOperationException(
                    "software.launch.owner_receipt_binding_unknown");
        }
        catch (Exception error)
        {
            throw new SoftwareLaunchProducerException(
                "software.launch.owner_receipt_binding_unknown",
                SoftwareLaunchProducerStatus.Unknown, before, _run, error,
                FirstRetainedResource());
        }
    }

    private void ThrowIfBindingInvalid()
    {
        if (_bindingFailure is null)
            return;
        throw new SoftwareLaunchProducerException(
            "software.launch.owner_initial_binding_unknown",
            SoftwareLaunchProducerStatus.Unknown, Current, _run,
            _bindingFailure, FirstRetainedResource());
    }

    private static bool AllowsRunAdvance(
        SoftwareLaunchLedgerState before,
        SoftwareLaunchLedgerState completed) =>
        before switch
        {
            SoftwareLaunchLedgerState.Starting =>
                completed is SoftwareLaunchLedgerState.CreatedSuspended
                    or SoftwareLaunchLedgerState.Running
                    or SoftwareLaunchLedgerState.Unknown
                    or SoftwareLaunchLedgerState.Exited
                    or SoftwareLaunchLedgerState.NotStarted,
            SoftwareLaunchLedgerState.CreatedSuspended =>
                completed is SoftwareLaunchLedgerState.Running
                    or SoftwareLaunchLedgerState.Unknown
                    or SoftwareLaunchLedgerState.Exited,
            SoftwareLaunchLedgerState.Running =>
                completed is SoftwareLaunchLedgerState.Unknown
                    or SoftwareLaunchLedgerState.Exited,
            SoftwareLaunchLedgerState.Unknown =>
                completed == SoftwareLaunchLedgerState.Exited,
            _ => false
        };

    private bool PreservesOrEstablishesProcessMetadata(
        SoftwareLaunchLedgerRecord before,
        SoftwareLaunchLedgerRecord completed)
    {
        if (before.ProcessMetadata is not null)
            return completed.ProcessMetadata == before.ProcessMetadata;
        return completed.ProcessMetadata is null
            || _runProcessMetadataBinding is not null
                && completed.ProcessMetadata == _runProcessMetadataBinding;
    }

    private async Task ReleaseOwnedResourcesAsync(
        CancellationToken cancellationToken)
    {
        if (IsReleased)
            return;
        cancellationToken.ThrowIfCancellationRequested();
        var failures = new List<Exception>();
        IAsyncDisposable[] retained = _retainedResources.ToArray();
        for (int index = retained.Length - 1; index >= 0; index--)
        {
            IAsyncDisposable resource = retained[index];
            if (_retainedCloseConfirmed.Contains(resource))
                continue;
            if (resource is not
                ISoftwarePublicationCloseAcknowledgement acknowledgement)
            {
                failures.Add(new InvalidOperationException(
                    "software.launch.owner_child_ack_contract_missing"));
            }
            else if (_retainedDisposeCompletedWithoutAck.Contains(resource))
            {
                failures.Add(_retainedCloseUnknown.GetValueOrDefault(resource)
                    ?? new InvalidOperationException(
                        "software.launch.owner_child_close_unconfirmed"));
            }
            else
            {
                try
                {
                    await resource.DisposeAsync();
                    if (!acknowledgement
                            .SoftwarePublicationCloseConfirmed)
                    {
                        _retainedDisposeCompletedWithoutAck.Add(resource);
                        throw new InvalidOperationException(
                            "software.launch.owner_child_close_unconfirmed");
                    }
                    _retainedCloseConfirmed.Add(resource);
                    _retainedCloseUnknown.Remove(resource);
                }
                catch (Exception error)
                {
                    _retainedCloseUnknown[resource] = error;
                    failures.Add(error);
                }
            }
        }
        if (failures.Count != 0)
            throw new SoftwareLaunchProducerException(
                "software.launch.owner_child_cleanup_unknown",
                SoftwareLaunchProducerStatus.Unknown, Current, _run,
                new AggregateException(failures), FirstRetainedResource());

        if (!_runReleased && _run is not null)
        {
            try
            {
                await _run.DisposeAsync();
                _runReleased = true;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        if (failures.Count != 0)
            throw new SoftwareLaunchProducerException(
                "software.launch.owner_parent_cleanup_unknown",
                SoftwareLaunchProducerStatus.Unknown, Current, _run,
                new AggregateException(failures), FirstRetainedResource());
        Volatile.Write(ref _released, 1);
        _onReleased?.Invoke(this);
    }

    private void AdoptRetainedResources(Exception? primary)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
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
            if (retained is not null)
                AddRetainedResource(retained);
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
    }

    private void AddRetainedResource(IAsyncDisposable retained)
    {
        if (ReferenceEquals(this, retained)
            || ReferenceEquals(_run, retained)
            || retained is SoftwareLaunchRunOwner
            || retained is ISoftwareLaunchOwnerGroup)
            return;
        if (_retainedCloseConfirmed.Contains(retained)
            || _retainedResources.Any(item =>
                ReferenceEquals(item, retained)))
            return;
        _retainedResources.Add(retained);
    }

    private IAsyncDisposable? FirstRetainedResource() =>
        _retainedResources.FirstOrDefault(resource =>
            !_retainedCloseConfirmed.Contains(resource));
}

/// <summary>
/// Stable set of strongly owned launch runs that can be repeatedly joined,
/// observed and drained without substituting a new owner.
/// </summary>
public sealed class SoftwareLaunchOwnerGroup(
    IEnumerable<SoftwareLaunchRunOwner> owners) : ISoftwareLaunchOwnerGroup
{
    private readonly SoftwareLaunchRunOwner[] _owners =
        CopyDistinctOwners(owners);
    private int _released;

    public IReadOnlyList<SoftwareLaunchRunOwner> Owners =>
        Array.AsReadOnly(_owners);
    public bool IsReleased => Volatile.Read(ref _released) != 0;

    public async ValueTask<SoftwareLaunchServiceCloseObservation> DrainAsync(
        CancellationToken cancellationToken)
    {
        var failures = new ConcurrentQueue<Exception>();
        await Task.WhenAll(_owners.Select(owner =>
            DrainOwnerAsync(owner, failures, cancellationToken)));
        SoftwareLaunchRunOwner[] active = _owners
            .Where(owner => !owner.IsReleased)
            .ToArray();
        if (active.Length == 0)
            Volatile.Write(ref _released, 1);
        return new(active.Length == 0, Array.AsReadOnly(active),
            Array.AsReadOnly(failures.ToArray()));
    }

    private static async Task DrainOwnerAsync(
        SoftwareLaunchRunOwner owner,
        ConcurrentQueue<Exception> failures,
        CancellationToken cancellationToken)
    {
        try
        {
            await owner.DrainForServiceAsync(cancellationToken);
        }
        catch (Exception error)
        {
            owner.RecordObservationFailure(error);
            failures.Enqueue(error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        SoftwareLaunchServiceCloseObservation observation =
            await DrainAsync(CancellationToken.None);
        if (observation.AllOwnersReleased)
            return;
        throw new SoftwareLaunchProducerException(
            "software.launch.owner_group_active",
            SoftwareLaunchProducerStatus.Unknown,
            innerException: observation.Failures.Count == 0
                ? null
                : new AggregateException(observation.Failures),
            retainedResource: this);
    }

    private static SoftwareLaunchRunOwner[] CopyDistinctOwners(
        IEnumerable<SoftwareLaunchRunOwner>? owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        var seen = new HashSet<SoftwareLaunchRunOwner>(
            ReferenceEqualityComparer.Instance);
        var distinct = new List<SoftwareLaunchRunOwner>();
        foreach (SoftwareLaunchRunOwner owner in owners)
            if (seen.Add(owner))
                distinct.Add(owner);
        return distinct.ToArray();
    }
}
