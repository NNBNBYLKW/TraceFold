using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Signed, physically verified observations of one existing owned namespace.
/// Retain through all reads. No coordinator, ready context or writer is exposed.
/// </summary>
internal sealed class OwnedValidationReadOnlyScope : IDisposable
{
    private readonly object _sync = new();
    private OwnedValidationRootGuard? _guard;
    private IRootIdentityHandle? _namespace;
    private bool _closing;

    internal OwnedValidationReadOnlyScope(OwnedValidationMarker marker,
        OwnedValidationRootGuard guard, IRootIdentityHandle namespaceProof)
    {
        Marker = marker;
        SandboxRoot = guard.VerifiedSandboxSnapshot;
        NamespaceRoot = namespaceProof.Snapshot;
        if (!NamespaceRoot.AncestryVerified
            || !NamespaceRoot.AncestorIdentities.Contains(SandboxRoot.Identity))
            throw new SpaceClaimException("space.owned_validation_namespace_alias");
        RegistryPath = Path.Combine(NamespaceRoot.CanonicalPath, SpaceRegistryFile.RegistryFileName);
        _guard = guard;
        _namespace = namespaceProof;
    }

    internal OwnedValidationMarker Marker { get; }
    internal Guid ScopeId => Marker.ScopeId;
    internal RootIdentitySnapshot SandboxRoot { get; }
    internal RootIdentitySnapshot NamespaceRoot { get; }
    internal string NamespaceDirectory => NamespaceRoot.CanonicalPath;
    internal string RegistryPath { get; }
    internal ISpaceRootIdentityResolver IdentityResolver { get { lock (_sync) return RequireActive(); } }
    internal IRootIdentityProbe IdentityProbe { get { lock (_sync) return RequireActive(); } }

    private OwnedValidationRootGuard RequireActive() => !_closing && _guard is not null
        ? _guard : throw new SpaceClaimException("space.owned_validation_scope_disposed");

    public void Dispose()
    {
        var failures = new List<Exception>();
        lock (_sync)
        {
            _closing = true;
            _guard?.StopAccepting();
            if (_namespace is not null)
            {
                try { _namespace.Dispose(); _namespace = null; }
                catch (Exception error) { failures.Add(error); }
            }
            // A failed namespace close keeps that same handle and its parent
            // guard reachable. Only an explicit retry attempts the same chain.
            if (_namespace is null && _guard is not null)
            {
                try { _guard.Dispose(); _guard = null; }
                catch (Exception error) { failures.Add(error); }
            }
        }
        if (failures.Count != 0)
            throw new SpacesFailureAggregateException(new SpacesFailureFacts(null, failures,
                SpacesFailurePhase.Unknown, "space.owned_validation_readonly_close_unknown"));
    }
}
