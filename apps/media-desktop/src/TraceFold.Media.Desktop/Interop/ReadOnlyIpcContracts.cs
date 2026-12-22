using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Interop;

public enum ReadOnlyIpcAvailability
{
    HostNotReady,
    Available,
    LegacyUnavailable,
    Closed
}

public enum ReadOnlyIpcEnableState
{
    Enabled,
    AlreadyEnabled,
    Unavailable,
    Busy,
    Failed
}

public sealed record ReadOnlyIpcEnableResult(
    ReadOnlyIpcEnableState State,
    string? ErrorCode)
{
    public bool Succeeded => State == ReadOnlyIpcEnableState.Enabled;
}

public sealed record ReadOnlyIpcActionState(bool Succeeded, string? ErrorCode);

public sealed record ReadOnlyIpcStatus(
    ReadOnlyIpcAvailability Availability,
    bool Enabled,
    string? Endpoint,
    string? InstanceId,
    DateTimeOffset? ExpiresAtUtc,
    string? ErrorCode)
{
    public bool Available => Availability == ReadOnlyIpcAvailability.Available;
}

internal sealed record ReadOnlyIpcHostIdentity(
    Guid InstanceId,
    Guid SessionId,
    DateTimeOffset StartedAtUtc)
{
    public static ReadOnlyIpcHostIdentity Create() =>
        new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
}

/// <summary>
/// Exact current-Host observation retained by Desktop. The lease and paths are
/// private capability checks and are never copied into an App/wire DTO.
/// </summary>
internal sealed class ReadOnlyIpcHostTarget
{
    private readonly IRootClaimLease? _managedLease;
    private readonly IManagedSpaceOperations? _managedOperations;

    public ReadOnlyIpcHostTarget(
        IRootClaimLease? managedLease,
        string applicationVersion,
        ReadOnlyIpcHostIdentity identity)
    {
        _managedLease = managedLease;
        _managedOperations = managedLease as IManagedSpaceOperations;
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationVersion);
        ApplicationVersion = applicationVersion;
        Identity = identity ?? throw new ArgumentNullException(nameof(identity));
        Space = managedLease?.Context;
        IsAvailable = managedLease is not null
            && _managedOperations is not null
            && Space is not null;
    }

    public bool IsAvailable { get; }
    public SpaceContext? Space { get; }
    public IRootClaimLease? ManagedLease => _managedLease;
    public ReadOnlyIpcHostIdentity Identity { get; }
    public string ApplicationVersion { get; }
    public string Endpoint => InteropProtocol.Endpoint(Identity.InstanceId);

    public bool MatchesLease(IRootClaimLease lease) =>
        ReferenceEquals(_managedLease, lease)
        && ReferenceEquals(_managedOperations, lease)
        && Space is not null
        && ReferenceEquals(Space, lease.Context)
        && lease.Reference.SpaceId == Space.SpaceId
        && lease.Reference.RootIdentity == Space.DataRoot.Identity;

    public InteropContext CreateContext(DateTimeOffset expiresAtUtc)
    {
        SpaceContext space = Space
            ?? throw new InteropException(InteropErrorCode.Unavailable);
        if (!IsAvailable)
            throw new InteropException(InteropErrorCode.Unavailable);
        return new(
            InteropProtocol.Version,
            ApplicationVersion,
            Identity.InstanceId,
            Identity.SessionId,
            space.SpaceId.Value,
            expiresAtUtc,
            [InteropProtocol.ContextGet, InteropProtocol.SearchQuery]);
    }

}

internal sealed class ReadOnlyIpcGrant : IDisposable
{
    private readonly object _sessionSync = new();
    private TaskCompletionSource _sessionsDrained =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _activeSessions;

    public ReadOnlyIpcGrant(
        ReadOnlyIpcHostTarget target,
        string token,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        TimeProvider clock,
        InteropReadHostBinding hostBinding,
        IInteropReadHostUseFactory hostUseFactory)
    {
        if (!InteropToken.IsValid(token))
            throw new ArgumentException("interop.invalid_token", nameof(token));
        SpaceContext space = target.Space
            ?? throw new InteropException(InteropErrorCode.Unavailable);
        IRootClaimLease lease = target.ManagedLease
            ?? throw new InteropException(InteropErrorCode.Unavailable);
        if (!target.IsAvailable)
        {
            throw new InteropException(InteropErrorCode.Unavailable);
        }

        Target = target;
        ManagedLease = lease;
        SpaceId = space.SpaceId;
        RootIdentity = space.DataRoot.Identity;
        DescriptorSha256 = space.DescriptorSha256;
        if (hostBinding.SpaceId != SpaceId
            || hostBinding.DataRootIdentity != RootIdentity
            || !StringComparer.Ordinal.Equals(
                hostBinding.DescriptorSha256,
                DescriptorSha256))
        {
            throw new InteropReadHostUseException(
                InteropReadHostUseCode.IdentityChanged,
                new InvalidOperationException("interop.host_use.binding_mismatch"));
        }
        HostBinding = hostBinding;
        HostUseFactory = hostUseFactory
            ?? throw new ArgumentNullException(nameof(hostUseFactory));
        InstanceId = target.Identity.InstanceId;
        SessionId = target.Identity.SessionId;
        Endpoint = target.Endpoint;
        Secret = token;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        Lifetime = new CancellationTokenSource(
            expiresAtUtc - createdAtUtc,
            clock);
    }

    public ReadOnlyIpcHostTarget Target { get; }
    public IRootClaimLease ManagedLease { get; }
    public SpaceId SpaceId { get; }
    public RootIdentity RootIdentity { get; }
    public string DescriptorSha256 { get; }
    public InteropReadHostBinding HostBinding { get; }
    public IInteropReadHostUseFactory HostUseFactory { get; }
    public Guid InstanceId { get; }
    public Guid SessionId { get; }
    public string Endpoint { get; }
    public string Secret { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public CancellationTokenSource Lifetime { get; }

    public bool IsExpired(DateTimeOffset nowUtc) =>
        nowUtc >= ExpiresAtUtc || Lifetime.IsCancellationRequested;

    public bool MatchesSecret(string token)
        => InteropToken.Matches(Secret, token);

    public bool MatchesBinding(ReadOnlyIpcHostTarget target)
    {
        try
        {
            return target.IsAvailable
                && ReferenceEquals(target, Target)
                && target.MatchesLease(ManagedLease)
                && target.Identity.InstanceId == InstanceId
                && target.Identity.SessionId == SessionId
                && target.Space is SpaceContext space
                && space.SpaceId == SpaceId
                && space.DataRoot.Identity == RootIdentity
                && StringComparer.Ordinal.Equals(
                    space.DescriptorSha256,
                    DescriptorSha256);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool MatchesHostUse(InteropReadHostBinding binding) =>
        binding == HostBinding;

    public bool TryBeginSession()
    {
        lock (_sessionSync)
        {
            if (_activeSessions < 0 || Lifetime.IsCancellationRequested)
                return false;
            if (_activeSessions == 0)
            {
                _sessionsDrained = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
            _activeSessions++;
            return true;
        }
    }

    public void EndSession()
    {
        lock (_sessionSync)
        {
            if (_activeSessions <= 0)
                throw new InvalidOperationException("interop.session_balance");
            _activeSessions--;
            if (_activeSessions == 0)
                _sessionsDrained.TrySetResult();
        }
    }

    public async Task<bool> WaitForSessionsAsync(
        CancellationToken cancellationToken)
    {
        Task drained;
        lock (_sessionSync)
        {
            if (_activeSessions == 0) return true;
            drained = _sessionsDrained.Task;
        }
        try
        {
            await drained.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Dispose() => Lifetime.Dispose();
}
