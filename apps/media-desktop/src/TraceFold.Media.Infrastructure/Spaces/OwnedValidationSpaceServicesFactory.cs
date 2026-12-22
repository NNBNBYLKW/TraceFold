using System.Runtime.ExceptionServices;
using System.Security.Principal;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Explicit owned-validation entry only. The production factory is unchanged.
/// No environment override, filesystem/native initialization or SID query occurs
/// until an explicit creation method is invoked. A signed marker is input, not authority.
/// </summary>
public static class OwnedValidationSpaceServicesFactory
{
    public static ValueTask<OwnedValidationLaunchEnvironment> CreateExplicitAsync(
        string encodedMarker, string token, CancellationToken cancellationToken)
        => CreateExplicitCoreAsync(encodedMarker, token, recoveryBootstrap: false, cancellationToken);

    /// <summary>
    /// Explicit recovery routing inside the same physically verified sandbox.
    /// It observes no ready SpaceContext and grants no writer. Recovery must
    /// still select/admit the real registered journal through its own factory.
    /// </summary>
    public static ValueTask<OwnedValidationLaunchEnvironment> CreateExplicitForRecoveryAsync(
        string encodedMarker, string token, CancellationToken cancellationToken)
        => CreateExplicitCoreAsync(encodedMarker, token, recoveryBootstrap: true, cancellationToken);

    /// <summary>
    /// Observes only an existing signed owned namespace. No coordinator, ready
    /// lookup, registry session, initialization or writer is constructed.
    /// </summary>
    internal static OwnedValidationReadOnlyScope VerifyKnownReadOnlyScope(
        string encodedMarker, string token, CancellationToken cancellationToken)
    {
        OwnedValidationMarker marker = OwnedValidationMarkerCodec.DecodeAndVerify(encodedMarker, token);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new SpaceClaimException("space.owned_validation_windows_required");
        var temporary = new List<IRootIdentityHandle>();
        OwnedValidationRootGuard? guard = null;
        IRootIdentityHandle? namespaceProof = null;
        OwnedValidationReadOnlyScope? result = null;
        Exception? primary = null;
        try
        {
            var verified = VerifyOwnedSandbox(marker, temporary);
            guard = new OwnedValidationRootGuard(verified.Resolver, verified.Sandbox);
            temporary.Remove(verified.Sandbox);
            string path = Path.Combine(guard.VerifiedSandboxSnapshot.CanonicalPath, marker.NamespaceName);
            namespaceProof = guard.Resolve(path); // Exact existing directory; missing never initializes.
            VerifyNamespaceIdentity(guard, namespaceProof.Snapshot, marker.NamespaceName, marker.SandboxRootIdentity);
            cancellationToken.ThrowIfCancellationRequested();
            result = new OwnedValidationReadOnlyScope(marker, guard, namespaceProof);
        }
        catch (Exception exception)
        {
            primary = exception is SpaceClaimException or OperationCanceledException or SpacesFailureAggregateException
                ? exception : new SpaceClaimException("space.owned_validation_readonly_scope_unavailable", exception);
        }
        var cleanup = new List<Exception>();
        for (int i = temporary.Count - 1; i >= 0; i--)
            DisposeOwned(temporary[i], cleanup);
        if (primary is not null || cleanup.Count != 0)
        {
            if (namespaceProof is not null) DisposeOwned(namespaceProof, cleanup);
            if (guard is not null) DisposeOwned(guard, cleanup);
            var facts = new SpacesFailureFacts(primary, cleanup, SpacesFailurePhase.Unknown,
                "space.owned_validation_readonly_scope_unavailable", primary is SpaceClaimException known ? known.Code : null);
            if (primary is not null && cleanup.Count == 0)
            {
                SpacesFailureFacts.AttachToOwnedException(primary, facts);
                ExceptionDispatchInfo.Capture(primary).Throw();
            }
            throw new SpacesFailureAggregateException(facts);
        }
        return result ?? throw new SpaceClaimException("space.owned_validation_readonly_scope_unavailable");
    }

    private static async ValueTask<OwnedValidationLaunchEnvironment> CreateExplicitCoreAsync(
        string encodedMarker, string token, bool recoveryBootstrap, CancellationToken cancellationToken)
    {
        OwnedValidationMarker marker = OwnedValidationMarkerCodec.DecodeAndVerify(encodedMarker, token);
        if (recoveryBootstrap && (marker.Mode != OwnedValidationLaunchMode.Managed
            || marker.ManagedSpaceId is not SpaceId id || !id.IsAssigned))
            throw new SpaceClaimException("space.owned_validation_recovery_subject_required");
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new SpaceClaimException("space.owned_validation_windows_required");
        var temporary = new List<IRootIdentityHandle>();
        OwnedValidationRootGuard? guard = null;
        OwnedValidationLaunchEnvironment? result = null;
        Exception? primary = null;
        try
        {
            var verified = VerifyOwnedSandbox(marker, temporary);
            string root = verified.Sandbox.Snapshot.CanonicalPath;
            guard = new OwnedValidationRootGuard(verified.Resolver, verified.Sandbox);
            temporary.Remove(verified.Sandbox); // Guard now owns the real pinned sandbox/ancestor handles.
            string namespacePath = Path.Combine(root, marker.NamespaceName);
            VerifyNamespace(guard, namespacePath, marker.NamespaceName, marker.SandboxRootIdentity);
            var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(namespacePath, marker.Sid),
                guard, Guid.NewGuid());
            SpaceContext? managedContext = null;
            if (marker.Mode == OwnedValidationLaunchMode.Managed && !recoveryBootstrap)
            {
                // Read-only strict registry/descriptor/physical-identity verification.
                // Missing/incomplete catalog never bootstraps or adopts a supplied root.
                managedContext = await coordinator.ResolveRegisteredReadyAsync(marker.ManagedSpaceId!.Value,
                    cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            result = new OwnedValidationLaunchEnvironment(marker, encodedMarker, coordinator, guard,
                marker.Mode == OwnedValidationLaunchMode.Legacy ? Path.Combine(root, "legacy") : null,
                managedContext) { IsRecoveryBootstrap = recoveryBootstrap };
        }
        catch (Exception exception)
        {
            primary = exception is SpaceClaimException or OperationCanceledException or SpacesFailureAggregateException
                ? exception : new SpaceClaimException("space.owned_validation_scope_unavailable", exception);
        }
        var cleanup = new List<Exception>();
        for (int i = temporary.Count - 1; i >= 0; i--)
            DisposeOwned(temporary[i], cleanup);
        if (primary is not null || cleanup.Count != 0)
        {
            if (guard is not null) DisposeOwned(guard, cleanup);
            var facts = new SpacesFailureFacts(primary, cleanup, SpacesFailurePhase.Unknown,
                "space.owned_validation_scope_unavailable", primary is SpaceClaimException known ? known.Code : null);
            if (primary is not null && cleanup.Count == 0)
            {
                SpacesFailureFacts.AttachToOwnedException(primary, facts);
                ExceptionDispatchInfo.Capture(primary).Throw();
            }
            throw new SpacesFailureAggregateException(facts);
        }
        return result ?? throw new SpaceClaimException("space.owned_validation_scope_unavailable");
    }

    private static void VerifyNamespace(OwnedValidationRootGuard guard, string path, string leaf, RootIdentity sandbox)
    {
        using RootIdentityProbeResult probe = guard.Probe(path);
        if (probe.State == RootIdentityProbeState.NotFound) return; // The existing creation protocol owns initialization.
        if (probe.State != RootIdentityProbeState.VerifiedExistingDirectory || probe.Handle is null)
            throw new SpaceClaimException("space.owned_validation_namespace_unknown");
        VerifyNamespaceIdentity(guard, probe.Handle.Snapshot, leaf, sandbox);
    }

    private static void VerifyNamespaceIdentity(OwnedValidationRootGuard guard,
        RootIdentitySnapshot observed, string leaf, RootIdentity sandbox)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(observed.CanonicalPath), leaf))
            throw new SpaceClaimException("space.owned_validation_namespace_alias");
        string parent = Path.GetDirectoryName(observed.CanonicalPath)
            ?? throw new SpaceClaimException("space.owned_validation_namespace_unknown");
        using IRootIdentityHandle parentProof = guard.Resolve(parent);
        if (parentProof.Snapshot.Identity != sandbox)
            throw new SpaceClaimException("space.owned_validation_namespace_alias");
    }

    private static (Win32RootIdentityResolver Resolver, IRootIdentityHandle Sandbox) VerifyOwnedSandbox(
        OwnedValidationMarker marker, List<IRootIdentityHandle> temporary)
    {
        if (!OperatingSystem.IsWindows()) throw new SpaceClaimException("space.owned_validation_windows_required");
        using (WindowsIdentity user = WindowsIdentity.GetCurrent())
            if (user.User?.Value != marker.Sid) throw new SpaceClaimException("space.owned_validation_sid_mismatch");
        var resolver = new Win32RootIdentityResolver();
        string workspace = FindWorkspace();
        IRootIdentityHandle workspaceProof = resolver.Resolve(workspace);
        temporary.Add(workspaceProof);
        IRootIdentityHandle cacheProof = resolver.Resolve(Path.Combine(workspace, ".cache", "tmp"));
        temporary.Add(cacheProof);
        IRootIdentityHandle sandboxProof = resolver.Resolve(marker.SandboxRootLocator);
        temporary.Add(sandboxProof);
        if (!workspaceProof.Snapshot.AncestryVerified || !cacheProof.Snapshot.AncestryVerified
            || !sandboxProof.Snapshot.AncestryVerified
            || !cacheProof.Snapshot.AncestorIdentities.Contains(workspaceProof.Snapshot.Identity)
            || !sandboxProof.Snapshot.AncestorIdentities.Contains(cacheProof.Snapshot.Identity))
            throw new SpaceClaimException("space.owned_validation_sandbox_outside_workspace_cache");
        if (sandboxProof.Snapshot.Identity != marker.SandboxRootIdentity)
            throw new SpaceClaimException("space.owned_validation_sandbox_identity_mismatch");
        return (resolver, sandboxProof);
    }

    private static string FindWorkspace()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            try
            {
                _ = File.GetAttributes(Path.Combine(directory.FullName, ".git"));
                return directory.FullName;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        throw new SpaceClaimException("space.owned_validation_workspace_required");
    }

    private static void DisposeOwned(IDisposable owned, ICollection<Exception> failures)
    {
        try { owned.Dispose(); }
        catch (Exception exception) { failures.Add(exception); }
    }
}

/// <summary>
/// Factory-verified scope only; still not a writer lease. Retain until routing
/// exits or all hosted sessions/tickets have drained. Dispose closes handles,
/// never deletes metadata, roots or fixtures. Keep the secret outside this object.
/// </summary>
public sealed class OwnedValidationLaunchEnvironment : IDisposable
{
    private readonly OwnedValidationMarker _marker;
    private readonly string _encodedMarker;
    private readonly OwnedValidationRootGuard _guard;
    private int _disposed;

    internal OwnedValidationLaunchEnvironment(OwnedValidationMarker marker, string encodedMarker, JsonRootClaimCoordinator coordinator,
        OwnedValidationRootGuard guard, string? legacyDataRoot, SpaceContext? managedContext)
    {
        _marker = marker;
        _encodedMarker = encodedMarker; // Public signed transport only, never the secret.
        ScopeId = marker.ScopeId;
        NamespaceName = marker.NamespaceName;
        Mode = marker.Mode;
        ManagedSpaceId = marker.ManagedSpaceId;
        Coordinator = coordinator;
        _guard = guard;
        VerifiedSandboxRoot = guard.VerifiedSandboxSnapshot.CanonicalPath;
        LegacyDataRoot = legacyDataRoot;
        VerifiedManagedContext = managedContext;
    }

    public Guid ScopeId { get; }
    public string NamespaceName { get; }
    public OwnedValidationLaunchMode Mode { get; }
    public SpaceId? ManagedSpaceId { get; }
    public string? LegacyDataRoot { get; }
    public SpaceContext? VerifiedManagedContext { get; }
    public bool IsRecoveryBootstrap { get; internal init; }
    /// <summary>Verified canonical sandbox observation only; not space or writer authority.</summary>
    public string VerifiedSandboxRoot { get; }
    public JsonRootClaimCoordinator Coordinator { get; }
    public IRootIdentityProbe IdentityProbe => _guard;

    /// <summary>
    /// Re-signs only a real ready target in this exact coordinator/sandbox scope.
    /// The supplied secret must verify the original marker. It is never retained.
    /// This returns transport, not a child writer lease or process-launch grant.
    /// </summary>
    public async ValueTask<string> CreateManagedChildMarkerAsync(SpaceId targetSpaceId, string token,
        CancellationToken cancellationToken)
    {
        RequireAlive();
        cancellationToken.ThrowIfCancellationRequested();
        if (!targetSpaceId.IsAssigned) throw new SpaceClaimException("space.owned_validation_child_id_required");
        OwnedValidationMarker original = OwnedValidationMarkerCodec.DecodeAndVerify(_encodedMarker, token);
        if (original != _marker) throw new SpaceClaimException("space.owned_validation_child_scope_mismatch");
        SpaceContext target = await Coordinator.ResolveRegisteredReadyAsync(targetSpaceId,
            cancellationToken).ConfigureAwait(false);
        RequireAlive();
        cancellationToken.ThrowIfCancellationRequested();
        if (target.SpaceId != targetSpaceId) throw new SpaceClaimException("space.owned_validation_child_id_mismatch");
        return OwnedValidationMarkerCodec.EncodeForOwnedFixture(_marker with
            { Mode = OwnedValidationLaunchMode.Managed, ManagedSpaceId = targetSpaceId }, token);
    }

    private void RequireAlive()
    {
        if (Volatile.Read(ref _disposed) != 0) throw new SpaceClaimException("space.owned_validation_scope_disposed");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _guard.Dispose();
    }
}
