using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public interface IOwnedValidationChildMarkerSource
{
    ValueTask<string> CreateManagedChildMarkerAsync(
        SpaceId targetSpaceId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Process-local owned-validation lifetime. The signed marker and factory
/// environment are non-secret; the token remains private and is used only to
/// derive another signed child marker through the factory-owned guard.
/// </summary>
public sealed class DesktopOwnedValidationLaunch :
    IOwnedValidationChildMarkerSource,
    IDisposable
{
    private readonly OwnedValidationLaunchEnvironment _environment;
    private readonly object _managedContextSync = new();
    private SpaceContext? _verifiedManagedContext;
    private string? _token;

    internal DesktopOwnedValidationLaunch(
        OwnedValidationLaunchEnvironment environment,
        string token,
        IRecoveredTargetReadyObserver? recoveredTargetReadyObserver = null)
    {
        _environment = environment
            ?? throw new ArgumentNullException(nameof(environment));
        _token = string.IsNullOrWhiteSpace(token)
            ? throw new ArgumentException(
                "owned_validation.token_empty",
                nameof(token))
            : token;
        RecoveredTargetReadyObserver =
            recoveredTargetReadyObserver;
    }

    public Guid ScopeId => _environment.ScopeId;
    public string NamespaceName => _environment.NamespaceName;
    public OwnedValidationLaunchMode Mode => _environment.Mode;
    public SpaceId? ManagedSpaceId => _environment.ManagedSpaceId;
    public string? LegacyDataRoot => _environment.LegacyDataRoot;
    public SpaceContext? VerifiedManagedContext =>
        ManagedContext;
    public JsonRootClaimCoordinator Coordinator => _environment.Coordinator;
    public IRootIdentityProbe IdentityProbe => _environment.IdentityProbe;
    internal bool IsRecoveryBootstrap => _environment.IsRecoveryBootstrap;
    internal string VerifiedSandboxRoot => _environment.VerifiedSandboxRoot;
    internal AppDataPaths RecoveryBootstrapPaths
    {
        get
        {
            if (!IsRecoveryBootstrap)
            {
                throw new InvalidOperationException(
                    "desktop.owned_validation_recovery_bootstrap_required");
            }

            string root = Path.Combine(
                VerifiedSandboxRoot,
                NamespaceName);
            return new AppDataPaths(
                root,
                Path.Combine(root, "media-desktop.db"),
                Path.Combine(root, "logs"),
                Path.Combine(root, "work"));
        }
    }

    internal IRecoveredTargetReadyObserver? RecoveredTargetReadyObserver
    {
        get;
    }

    public ValueTask<string> CreateManagedChildMarkerAsync(
        SpaceId targetSpaceId,
        CancellationToken cancellationToken)
    {
        string token = Volatile.Read(ref _token)
            ?? throw new ObjectDisposedException(
                nameof(DesktopOwnedValidationLaunch));
        return _environment.CreateManagedChildMarkerAsync(
            targetSpaceId,
            token,
            cancellationToken);
    }

    internal void BindVerifiedManagedContext(SpaceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Mode != OwnedValidationLaunchMode.Managed
            || ManagedSpaceId != context.SpaceId)
        {
            throw new SpaceClaimException(
                "space.owned_validation_managed_context_mismatch");
        }
        if (_environment.VerifiedManagedContext is not null)
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_managed_context_already_bound");
        }

        lock (_managedContextSync)
        {
            if (_verifiedManagedContext is not null)
            {
                throw new InvalidOperationException(
                    "desktop.owned_validation_managed_context_already_bound");
            }
            _verifiedManagedContext = context;
        }
    }

    public void Dispose()
    {
        Volatile.Write(ref _token, null);
        _environment.Dispose();
    }

    private SpaceContext? ManagedContext
    {
        get
        {
            lock (_managedContextSync)
            {
                return _verifiedManagedContext
                    ?? _environment.VerifiedManagedContext;
            }
        }
    }
}
