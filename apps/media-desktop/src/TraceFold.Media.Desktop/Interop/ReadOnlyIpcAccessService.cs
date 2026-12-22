using System.Text.Json;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Interop;

public interface IReadOnlyIpcShutdown
{
    Task<bool> CloseForShutdownAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Disabled-by-default management and real Host session provider for external
/// read-only requests. User enable creates a short in-memory grant. Revoke,
/// expiry, Host close, and migration sealing cancel every session before the
/// Host/lease may be released.
/// </summary>
public sealed class ReadOnlyIpcAccessService :
    IInteropReadSessionProvider,
    IReadOnlyIpcShutdown,
    IAsyncDisposable
{
    private static readonly TimeSpan GrantLifetime =
        InteropProtocol.MaximumGrantLifetime;
    private static readonly JsonSerializerOptions ConnectionInfoJson = new(
        JsonSerializerDefaults.Web);
    private readonly object _stateSync = new();
    private readonly object _disposeSync = new();
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly ReadOnlyIpcHostTarget _target;
    private readonly IUnifiedSearchService _search;
    private readonly IRecentSoftwareImportService? _softwareImports;
    private readonly IPreprocessingHistoryService? _processingHistory;
    private readonly IReadOnlyIpcListenerFactory _listeners;
    private readonly Lazy<IInteropReadHostUseFactory> _hostUseFactory;
    private readonly TimeProvider _clock;
    private readonly List<ReadOnlyIpcGrant> _retainedGrants = [];
    private readonly List<PendingHandlerClose> _retainedHandlers = [];
    private readonly List<IReadOnlyIpcListener> _retainedListeners = [];
    private readonly List<IInteropReadHostUse> _retainedHostUses = [];
    private ReadOnlyIpcGrant? _grant;
    private IReadOnlyIpcListener? _listener;
    private InteropQueryHandler? _queryHandler;
    private bool _hostReady;
    private bool _closed;
    private TaskCompletionSource? _disposeAttempt;
    private bool _disposeSucceeded;

    internal ReadOnlyIpcAccessService(
        ReadOnlyIpcHostTarget target,
        IUnifiedSearchService search,
        IReadOnlyIpcListenerFactory listeners,
        Lazy<IInteropReadHostUseFactory> hostUseFactory,
        TimeProvider? clock = null,
        IRecentSoftwareImportService? softwareImports = null,
        IPreprocessingHistoryService? processingHistory = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _softwareImports = softwareImports;
        _processingHistory = processingHistory;
        _listeners = listeners
            ?? throw new ArgumentNullException(nameof(listeners));
        _hostUseFactory = hostUseFactory
            ?? throw new ArgumentNullException(nameof(hostUseFactory));
        _clock = clock ?? TimeProvider.System;
    }

    internal void MarkHostReady()
    {
        lock (_stateSync)
        {
            if (_closed) return;
            _hostReady = true;
        }
    }

    public ReadOnlyIpcStatus Status
    {
        get
        {
            lock (_stateSync)
            {
                if (_closed)
                {
                    return new(
                        ReadOnlyIpcAvailability.Closed,
                        Enabled: false,
                        Endpoint: null,
                        InstanceId: _target.Identity.InstanceId.ToString("D"),
                        ExpiresAtUtc: null,
                        ErrorCode: InteropErrorCode.Closing);
                }
                if (!_target.IsAvailable)
                {
                    return new(
                        ReadOnlyIpcAvailability.LegacyUnavailable,
                        Enabled: false,
                        Endpoint: null,
                        InstanceId: _target.Identity.InstanceId.ToString("D"),
                        ExpiresAtUtc: null,
                        ErrorCode: InteropErrorCode.Unavailable);
                }
                if (!_hostReady)
                {
                    return new(
                        ReadOnlyIpcAvailability.HostNotReady,
                        Enabled: false,
                        Endpoint: null,
                        InstanceId: _target.Identity.InstanceId.ToString("D"),
                        ExpiresAtUtc: null,
                        ErrorCode: InteropErrorCode.Unavailable);
                }
                ReadOnlyIpcGrant? grant = _grant;
                if (grant is null)
                {
                    return new(
                        ReadOnlyIpcAvailability.Available,
                        Enabled: false,
                        Endpoint: null,
                        InstanceId: _target.Identity.InstanceId.ToString("D"),
                        ExpiresAtUtc: null,
                        ErrorCode: InteropErrorCode.Unavailable);
                }

                bool expired = grant.IsExpired(_clock.GetUtcNow());
                return new(
                    ReadOnlyIpcAvailability.Available,
                    Enabled: !expired,
                    Endpoint: expired ? null : grant.Endpoint,
                    InstanceId: grant.InstanceId.ToString("D"),
                    ExpiresAtUtc: grant.ExpiresAtUtc,
                    ErrorCode: expired ? InteropErrorCode.Expired : null);
            }
        }
    }

    public async Task<ReadOnlyIpcEnableResult> EnableAsync(
        CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closed)
            {
                return new(
                    ReadOnlyIpcEnableState.Unavailable,
                    InteropErrorCode.Closing);
            }
            if (!_target.IsAvailable || _target.Space is null)
            {
                return new(
                    ReadOnlyIpcEnableState.Unavailable,
                    InteropErrorCode.Unavailable);
            }
            if (!_hostReady)
            {
                return new(
                    ReadOnlyIpcEnableState.Unavailable,
                    InteropErrorCode.Unavailable);
            }

            DateTimeOffset now = _clock.GetUtcNow();
            if (_grant is not null && !_grant.IsExpired(now))
            {
                return new(
                    ReadOnlyIpcEnableState.AlreadyEnabled,
                    ErrorCode: null);
            }
            if (_grant is not null
                && !await StopUnderGateAsync(
                    expected: _grant,
                    cancellationToken).ConfigureAwait(false))
            {
                return new(
                    ReadOnlyIpcEnableState.Busy,
                    InteropErrorCode.Busy);
            }
            if (!await DrainRetainedUnderGateAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                return new(
                    ReadOnlyIpcEnableState.Busy,
                    InteropErrorCode.CloseUnknown);
            }

            IInteropReadHostUseFactory hostUseFactory;
            InteropReadHostBinding? hostBinding = null;
            try
            {
                hostUseFactory = _hostUseFactory.Value;
                IInteropReadHostUse? validation = null;
                Exception? validationFailure = null;
                try
                {
                    validation = await hostUseFactory.AcquireAsync(
                        cancellationToken)
                        .ConfigureAwait(false);
                    RequireTargetBinding(validation);
                    hostBinding = validation.Binding;
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    validationFailure = exception;
                }

                if (validation is not null)
                {
                    try
                    {
                        await validation.DisposeAsync().ConfigureAwait(false);
                        if (!validation.CloseConfirmed)
                        {
                            throw new InteropReadHostUseException(
                                InteropReadHostUseCode.CloseUnknown,
                                new InvalidOperationException(
                                    "interop.host_use.close_not_confirmed"));
                        }
                    }
                    catch (Exception)
                    {
                        RetainHostUse(validation);
                        return new(
                            ReadOnlyIpcEnableState.Failed,
                            InteropErrorCode.CloseUnknown);
                    }
                }
                if (validationFailure is not null)
                {
                    return new(
                        ReadOnlyIpcEnableState.Failed,
                        MapHostUseErrorCode(validationFailure));
                }
                if (hostBinding is null)
                {
                    return new(
                        ReadOnlyIpcEnableState.Failed,
                        InteropErrorCode.Unavailable);
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                return new(
                    ReadOnlyIpcEnableState.Failed,
                    MapHostUseErrorCode(exception));
            }

            var grant = new ReadOnlyIpcGrant(
                _target,
                InteropToken.Create(),
                now,
                now.Add(GrantLifetime),
                _clock,
                hostBinding!,
                hostUseFactory);
            var queryHandler = new InteropQueryHandler(this, _clock);
            IReadOnlyIpcListener listener;
            try
            {
                listener = _listeners.Create(grant.Endpoint);
            }
            catch (Exception)
            {
                try
                {
                    await queryHandler.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
                finally
                {
                    grant.Dispose();
                }
                return new(
                    ReadOnlyIpcEnableState.Failed,
                    InteropErrorCode.Unavailable);
            }

            lock (_stateSync)
            {
                _grant = grant;
                _queryHandler = queryHandler;
                _listener = listener;
            }
            _ = WatchExpiryObservedAsync(grant);

            try
            {
                await listener.StartAsync(
                    (stream, token) => ServeRequestAsync(
                        queryHandler,
                        grant,
                        stream,
                        token),
                    grant.Lifetime.Token).ConfigureAwait(false);
                return new(ReadOnlyIpcEnableState.Enabled, ErrorCode: null);
            }
            catch (OperationCanceledException)
            {
                await StopUnderGateAsync(
                    grant,
                    CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (Exception)
            {
                await StopUnderGateAsync(
                    grant,
                    CancellationToken.None).ConfigureAwait(false);
                return new(
                    ReadOnlyIpcEnableState.Failed,
                    InteropErrorCode.Unavailable);
            }
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task<ReadOnlyIpcActionState> DisableAsync(
        CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool stopped = await StopUnderGateAsync(
                expected: null,
                cancellationToken).ConfigureAwait(false);
            bool drained = await DrainRetainedUnderGateAsync(cancellationToken)
                .ConfigureAwait(false);
            return stopped && drained
                ? new(Succeeded: true, ErrorCode: null)
                : new(
                    Succeeded: false,
                    InteropErrorCode.CloseUnknown);
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateSync) _closed = true;
            bool stopped = await StopUnderGateAsync(
                expected: null,
                cancellationToken).ConfigureAwait(false);
            bool drained = await DrainRetainedUnderGateAsync(cancellationToken)
                .ConfigureAwait(false);
            return stopped && drained;
        }
        finally
        {
            _transition.Release();
        }
    }

    public async ValueTask<IInteropReadSession> AcquireAsync(
        InteropRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        InteropWireCodec.ValidateRequest(request);

        ReadOnlyIpcGrant? grant;
        bool closed;
        lock (_stateSync)
        {
            grant = _grant;
            closed = _closed;
            if (_retainedHostUses.Count != 0)
                throw new InteropException(InteropErrorCode.CloseUnknown);
        }
        if (closed)
            throw new InteropException(InteropErrorCode.Closing);
        if (grant is null || !grant.MatchesBinding(_target))
            throw new InteropException(InteropErrorCode.Unavailable);
        if (grant.IsExpired(_clock.GetUtcNow()))
            throw new InteropException(InteropErrorCode.Expired);
        if (!grant.MatchesSecret(request.Token))
            throw new InteropException(InteropErrorCode.Unauthorized);
        if (request.InstanceId != grant.InstanceId)
            throw new InteropException(InteropErrorCode.WrongInstance);
        if (request.SessionId != grant.SessionId)
            throw new InteropException(InteropErrorCode.WrongInstance);
        if (request.SpaceId != grant.SpaceId.Value)
            throw new InteropException(InteropErrorCode.WrongSpace);

        IInteropReadHostUse? hostUse = null;
        try
        {
            hostUse = await grant.HostUseFactory.AcquireAsync(
                cancellationToken).ConfigureAwait(false);
            RequireTargetBinding(hostUse);
            if (!grant.MatchesHostUse(hostUse.Binding))
                throw new InteropException(InteropErrorCode.Unavailable);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_stateSync)
            {
                if (_closed)
                    throw new InteropException(InteropErrorCode.Closing);
                if (!ReferenceEquals(_grant, grant))
                    throw new InteropException(InteropErrorCode.Revoked);
                if (_retainedHostUses.Count != 0)
                    throw new InteropException(InteropErrorCode.CloseUnknown);
            }
            if (grant.IsExpired(_clock.GetUtcNow()))
                throw new InteropException(InteropErrorCode.Expired);
            if (!grant.TryBeginSession())
                throw new InteropException(InteropErrorCode.Revoked);
            return new ReadOnlyIpcSession(this, grant, hostUse);
        }
        catch (OperationCanceledException)
        {
            if (hostUse is not null)
            {
                if (!await CloseHostUseOrRetainAsync(hostUse)
                    .ConfigureAwait(false))
                {
                    throw new InteropException(
                        InteropErrorCode.CloseUnknown);
                }
            }
            throw;
        }
        catch (Exception exception)
        {
            if (hostUse is not null
                && !await CloseHostUseOrRetainAsync(hostUse)
                    .ConfigureAwait(false))
            {
                throw new InteropException(InteropErrorCode.CloseUnknown);
            }
            throw MapHostUseFailure(exception);
        }
    }

    internal bool TryCreateConnectionInfoText(out string text)
    {
        lock (_stateSync)
        {
            ReadOnlyIpcGrant? grant = _grant;
            if (_closed || grant is null
                || grant.IsExpired(_clock.GetUtcNow()))
            {
                text = string.Empty;
                return false;
            }

            text = JsonSerializer.Serialize(
                new ReadOnlyIpcConnectionInfo(
                    InteropProtocol.Version,
                    "windowsNamedPipe",
                    "currentUserOnly",
                    grant.Endpoint,
                    grant.Secret,
                    "base64url32",
                    grant.InstanceId,
                    grant.SessionId,
                    grant.SpaceId.Value,
                    grant.ExpiresAtUtc,
                    [InteropProtocol.ContextGet, InteropProtocol.SearchQuery]),
                ConnectionInfoJson);
            return true;
        }
    }

    public ValueTask DisposeAsync()
    {
        Task attempt;
        lock (_disposeSync)
        {
            if (_disposeSucceeded) return ValueTask.CompletedTask;
            TaskCompletionSource pending;
            if (_disposeAttempt is null)
            {
                pending = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _disposeAttempt = pending;
                _ = RunDisposeAttemptAsync(pending);
            }
            else
            {
                pending = _disposeAttempt;
            }
            attempt = pending.Task;
        }
        return new ValueTask(attempt);
    }

    private async Task RunDisposeAttemptAsync(
        TaskCompletionSource completion)
    {
        try
        {
            bool closed = await CloseForShutdownAsync(CancellationToken.None)
                .ConfigureAwait(false);
            if (closed)
            {
                _transition.Dispose();
                lock (_disposeSync)
                {
                    _disposeSucceeded = true;
                    _disposeAttempt = null;
                    completion.TrySetResult();
                }
            }
            else
            {
                lock (_disposeSync)
                {
                    _disposeAttempt = null;
                    completion.TrySetException(
                        new InteropException(
                            InteropErrorCode.CloseUnknown));
                }
            }
        }
        catch (Exception exception)
        {
            lock (_disposeSync)
            {
                _disposeAttempt = null;
                completion.TrySetException(exception);
            }
        }
    }

    private async Task ServeRequestAsync(
        InteropQueryHandler handler,
        ReadOnlyIpcGrant grant,
        Stream stream,
        CancellationToken cancellationToken)
    {
        try
        {
            InteropRequest request = await InteropWireCodec.ReadRequestAsync(
                stream,
                cancellationToken).ConfigureAwait(false);
            InteropResponse response = await handler.HandleAsync(
                request,
                cancellationToken).ConfigureAwait(false);
            await InteropWireCodec.WriteResponseAsync(
                stream,
                response,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            await TryWriteFailureAsync(
                stream,
                RequestCancellationCode(grant),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await TryWriteFailureAsync(
                stream,
                InteropErrorCode.TimedOut,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            string code = exception is InteropException typed
                && InteropWireCodec.IsErrorCode(typed.Code)
                    ? typed.Code
                    : InteropErrorCode.InvalidRequest;
            await TryWriteFailureAsync(
                stream,
                code,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private string RequestCancellationCode(ReadOnlyIpcGrant grant)
    {
        lock (_stateSync)
        {
            if (_closed) return InteropErrorCode.Closing;
        }
        return grant.IsExpired(_clock.GetUtcNow())
            ? InteropErrorCode.Expired
            : InteropErrorCode.Revoked;
    }

    private static async Task TryWriteFailureAsync(
        Stream stream,
        string code,
        CancellationToken cancellationToken)
    {
        try
        {
            await InteropWireCodec.WriteResponseAsync(
                stream,
                InteropResponse.Failure(Guid.Empty, code),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The peer may have gone away. No token or exception text is logged.
        }
    }

    private void EnsureSessionActive(ReadOnlyIpcGrant grant)
    {
        lock (_stateSync)
        {
            if (_closed) throw new InteropException(InteropErrorCode.Closing);
            if (!ReferenceEquals(_grant, grant))
                throw new InteropException(InteropErrorCode.Revoked);
        }
        if (grant.IsExpired(_clock.GetUtcNow())
            || grant.Lifetime.IsCancellationRequested)
        {
            throw new InteropException(InteropErrorCode.Expired);
        }
        if (!grant.MatchesBinding(_target))
            throw new InteropException(InteropErrorCode.Unavailable);
    }

    private void EndSession(ReadOnlyIpcGrant grant) => grant.EndSession();

    private void RequireTargetBinding(IInteropReadHostUse use)
    {
        use.EnsureActive();
        InteropReadHostBinding binding = use.Binding;
        SpaceContext? space = _target.Space;
        if (space is null
            || binding.SpaceId != space.SpaceId
            || binding.DataRootIdentity != space.DataRoot.Identity
            || !StringComparer.Ordinal.Equals(
                binding.DescriptorSha256,
                space.DescriptorSha256))
        {
            throw new InteropReadHostUseException(
                InteropReadHostUseCode.IdentityChanged,
                new InvalidOperationException(
                    "interop.host_use.binding_mismatch"));
        }
    }

    private async Task<bool> CloseHostUseOrRetainAsync(
        IInteropReadHostUse use)
    {
        try
        {
            await use.DisposeAsync().ConfigureAwait(false);
            if (use.CloseConfirmed) return true;
        }
        catch
        {
        }
        RetainHostUse(use);
        return false;
    }

    private void RetainHostUse(IInteropReadHostUse use)
    {
        lock (_stateSync)
        {
            if (!_retainedHostUses.Any(candidate =>
                    ReferenceEquals(candidate, use)))
            {
                _retainedHostUses.Add(use);
            }
        }
    }

    private static string MapHostUseErrorCode(Exception exception) =>
        exception switch
        {
            InteropException typed => typed.Code,
            InteropReadHostUseException host
                when host.Code == InteropReadHostUseCode.CloseUnknown
                    => InteropErrorCode.CloseUnknown,
            InteropReadHostUseException host
                when host.Code == InteropReadHostUseCode.Closed
                    => InteropErrorCode.Closing,
            InteropReadHostUseException
                => InteropErrorCode.Unavailable,
            OperationCanceledException => InteropErrorCode.Cancelled,
            _ => InteropErrorCode.Unavailable
        };

    private static Exception MapHostUseFailure(Exception exception) =>
        exception is InteropException or OperationCanceledException
            ? exception
            : new InteropException(MapHostUseErrorCode(exception));

    private async Task WatchExpiryObservedAsync(ReadOnlyIpcGrant grant)
    {
        try
        {
            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                grant.Lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        try
        {
            await _transition.WaitAsync(CancellationToken.None)
                .ConfigureAwait(false);
            try
            {
                lock (_stateSync)
                {
                    if (!ReferenceEquals(_grant, grant)) return;
                }
                await StopUnderGateAsync(
                    grant,
                    CancellationToken.None).ConfigureAwait(false);
                await DrainRetainedUnderGateAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                _transition.Release();
            }
        }
        catch
        {
            // Expiry remains enforced by grant lifetime and every provider
            // validation. No expired grant can be revived.
        }
    }

    private async Task<bool> StopUnderGateAsync(
        ReadOnlyIpcGrant? expected,
        CancellationToken cancellationToken)
    {
        IReadOnlyIpcListener? listener;
        InteropQueryHandler? queryHandler;
        ReadOnlyIpcGrant? grant;
        lock (_stateSync)
        {
            if (expected is not null
                && _grant is not null
                && !ReferenceEquals(_grant, expected))
            {
                return true;
            }
            grant = _grant;
            queryHandler = _queryHandler;
            listener = _listener;
            _grant = null;
            _queryHandler = null;
            _listener = null;
            if (grant is not null) _retainedGrants.Add(grant);
            if (queryHandler is not null)
                _retainedHandlers.Add(new PendingHandlerClose(queryHandler));
            if (listener is not null) _retainedListeners.Add(listener);
        }

        grant?.Lifetime.Cancel();
        bool handlerClosed = await TryDisposeHandlersUnderGateAsync(
            cancellationToken).ConfigureAwait(false);
        bool listenerStopped = true;
        if (listener is not null)
        {
            try
            {
                await listener.StopAsync(cancellationToken)
                    .ConfigureAwait(false);
                lock (_stateSync) _retainedListeners.Remove(listener);
            }
            catch (Exception)
            {
                listenerStopped = false;
            }
        }

        return listenerStopped && handlerClosed;
    }

    private async Task<bool> TryDisposeHandlersUnderGateAsync(
        CancellationToken cancellationToken)
    {
        PendingHandlerClose[] handlers;
        lock (_stateSync)
        {
            if (_retainedHandlers.Count == 0) return true;
            handlers = [.. _retainedHandlers];
        }

        bool allClosed = true;
        foreach (PendingHandlerClose handler in handlers)
        {
            try
            {
                await handler.CloseAsync(cancellationToken)
                    .ConfigureAwait(false);
                lock (_stateSync) _retainedHandlers.Remove(handler);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception)
            {
                handler.AllowRetry();
                allClosed = false;
            }
        }
        return allClosed;
    }

    private async Task<bool> DrainRetainedUnderGateAsync(
        CancellationToken cancellationToken)
    {
        if (!await TryDisposeHandlersUnderGateAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            return false;
        }
        if (!await TryStopRetainedListenersUnderGateAsync(
                cancellationToken).ConfigureAwait(false))
        {
            return false;
        }
        if (!await TryCloseRetainedHostUsesUnderGateAsync(
                cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        ReadOnlyIpcGrant[] grants;
        lock (_stateSync)
        {
            if (_retainedGrants.Count == 0) return true;
            grants = [.. _retainedGrants];
        }

        bool allDrained = true;
        foreach (ReadOnlyIpcGrant grant in grants)
        {
            grant.Lifetime.Cancel();
            if (!await grant.WaitForSessionsAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                allDrained = false;
                break;
            }
        }
        if (!allDrained) return false;

        lock (_stateSync)
        {
            foreach (ReadOnlyIpcGrant grant in grants)
            {
                _retainedGrants.Remove(grant);
                grant.Dispose();
            }
        }
        return true;
    }

    private async Task<bool> TryStopRetainedListenersUnderGateAsync(
        CancellationToken cancellationToken)
    {
        IReadOnlyIpcListener[] listeners;
        lock (_stateSync)
        {
            if (_retainedListeners.Count == 0) return true;
            listeners = [.. _retainedListeners];
        }

        bool allStopped = true;
        foreach (IReadOnlyIpcListener listener in listeners)
        {
            try
            {
                await listener.StopAsync(cancellationToken)
                    .ConfigureAwait(false);
                lock (_stateSync) _retainedListeners.Remove(listener);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception)
            {
                allStopped = false;
            }
        }
        return allStopped;
    }

    private async Task<bool> TryCloseRetainedHostUsesUnderGateAsync(
        CancellationToken cancellationToken)
    {
        IInteropReadHostUse[] uses;
        lock (_stateSync)
        {
            if (_retainedHostUses.Count == 0) return true;
            uses = [.. _retainedHostUses];
        }

        bool allClosed = true;
        foreach (IInteropReadHostUse use in uses)
        {
            try
            {
                await use.DisposeAsync().AsTask()
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                if (!use.CloseConfirmed)
                {
                    allClosed = false;
                    continue;
                }
                lock (_stateSync) _retainedHostUses.Remove(use);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception)
            {
                allClosed = false;
            }
        }
        return allClosed;
    }

    private sealed class ReadOnlyIpcSession(
        ReadOnlyIpcAccessService owner,
        ReadOnlyIpcGrant grant,
        IInteropReadHostUse hostUse) : IInteropReadSession
    {
        private readonly SemaphoreSlim _closeGate = new(1, 1);
        private int _disposed;

        public InteropContext Context { get; } =
            grant.Target.CreateContext(grant.ExpiresAtUtc);

        public IUnifiedSearchService SearchService { get; } = owner._search;

        public IRecentSoftwareImportService? RecentSoftwareImports { get; } =
            owner._softwareImports;

        public IPreprocessingHistoryService? ProcessingHistory { get; } =
            owner._processingHistory;

        public CancellationToken Lifetime => grant.Lifetime.Token;

        public void EnsureActive()
        {
            try
            {
                hostUse.EnsureActive();
            }
            catch (InteropReadHostUseException exception)
            {
                throw new InteropException(
                    MapHostUseErrorCode(exception));
            }
            owner.EnsureSessionActive(grant);
        }

        public async ValueTask DisposeAsync()
        {
            await _closeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed != 0) return;
                await hostUse.DisposeAsync().ConfigureAwait(false);
                if (!hostUse.CloseConfirmed)
                {
                    throw new InteropReadHostUseException(
                        InteropReadHostUseCode.CloseUnknown,
                        new InvalidOperationException(
                            "interop.host_use.close_not_confirmed"));
                }
                owner.EndSession(grant);
                Volatile.Write(ref _disposed, 1);
            }
            finally
            {
                _closeGate.Release();
            }
        }
    }

    private sealed record ReadOnlyIpcConnectionInfo(
        int Version,
        string Transport,
        string Access,
        string Endpoint,
        string Token,
        string TokenFormat,
        Guid InstanceId,
        Guid SessionId,
        Guid SpaceId,
        DateTimeOffset ExpiresAtUtc,
        IReadOnlyList<string> Capabilities)
    {
        public override string ToString() =>
            "ReadOnlyIpcConnectionInfo [redacted]";
    }

    private sealed class PendingHandlerClose(InteropQueryHandler handler)
    {
        private Task? _closeTask;

        public async Task CloseAsync(CancellationToken cancellationToken)
        {
            _closeTask ??= handler.DisposeAsync().AsTask();
            await _closeTask.WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        public void AllowRetry() => _closeTask = null;
    }
}
