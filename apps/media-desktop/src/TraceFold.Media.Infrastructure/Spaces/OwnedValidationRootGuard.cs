using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// One factory-retained physical sandbox, not a path-prefix authorization or a
/// writer lease. Every existing lookup must prove physical membership. Missing
/// targets require an existing in-sandbox ancestor; Unknown never becomes missing.
/// </summary>
internal sealed class OwnedValidationRootGuard : ISpaceRootIdentityResolver, IRootIdentityProbe, IDisposable
{
    private readonly ISpaceRootIdentityResolver _inner;
    private readonly object _sync = new();
    private IRootIdentityHandle? _sandbox;
    private bool _closing;

    internal OwnedValidationRootGuard(ISpaceRootIdentityResolver inner, IRootIdentityHandle sandbox)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(sandbox);
        if (!sandbox.Snapshot.AncestryVerified) throw Denied("identity_unknown");
        _inner = inner;
        _sandbox = sandbox;
    }

    public IRootIdentityHandle Resolve(string directoryPath)
    {
        lock (_sync)
        {
            RootIdentitySnapshot scope = RequireScope();
            IRootIdentityHandle handle;
            try { handle = _inner.Resolve(directoryPath); }
            catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found")
            {
                VerifyMissingAncestor(directoryPath, scope);
                throw; // Preserve the actual initial lookup's not-found fact.
            }
            try
            {
                RequireInside(scope, handle.Snapshot);
                return handle;
            }
            catch (Exception primary)
            {
                try { handle.Dispose(); }
                catch (Exception cleanup)
                {
                    throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary, [cleanup],
                        SpacesFailurePhase.Unknown, "space.owned_validation_guard_cleanup_failed",
                        primary is SpaceClaimException known ? known.Code : null));
                }
                throw;
            }
        }
    }

    public RootIdentityProbeResult Probe(string directoryPath)
    {
        try { return new RootIdentityProbeResult(Resolve(directoryPath)); }
        catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found")
        {
            return new RootIdentityProbeResult(RootIdentityProbeState.NotFound, exception);
        }
        catch (Exception exception) when (exception is SpaceClaimException or IOException or UnauthorizedAccessException
            or ArgumentException or PlatformNotSupportedException or SpacesFailureAggregateException)
        {
            return new RootIdentityProbeResult(RootIdentityProbeState.Unknown, exception);
        }
    }

    private void VerifyMissingAncestor(string directoryPath, RootIdentitySnapshot scope)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathFullyQualified(directoryPath))
            throw Denied("identity_unknown");
        string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        for (int depth = 0; depth < 128; depth++)
        {
            OwnedSpaceDirectory.RequireLeaf(Path.GetFileName(current));
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent)) throw Denied("outside_sandbox");
            current = parent;
            IRootIdentityHandle handle;
            try { handle = _inner.Resolve(current); }
            catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found") { continue; }
            Exception? primary = null;
            try { RequireInside(scope, handle.Snapshot); }
            catch (Exception exception) { primary = exception; }
            try { handle.Dispose(); }
            catch (Exception cleanup)
            {
                throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary, [cleanup],
                    SpacesFailurePhase.Unknown, "space.owned_validation_guard_cleanup_failed",
                    primary is SpaceClaimException known ? known.Code : null));
            }
            if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
            return;
        }
        throw Denied("ancestor_limit");
    }

    private RootIdentitySnapshot RequireScope() => !_closing && _sandbox is not null
        ? _sandbox.Snapshot : throw Denied("scope_disposed");

    internal void StopAccepting() { lock (_sync) _closing = true; }

    // Observation of the factory-retained handle, not a locator supplied by a
    // caller and not a writer grant. No new filesystem/native operation occurs.
    internal RootIdentitySnapshot VerifiedSandboxSnapshot
    { get { lock (_sync) return RequireScope(); } }

    private static void RequireInside(RootIdentitySnapshot scope, RootIdentitySnapshot candidate)
    {
        if (!candidate.AncestryVerified) throw Denied("identity_unknown");
        if (candidate.Identity != scope.Identity && !candidate.AncestorIdentities.Contains(scope.Identity))
            throw Denied("outside_sandbox");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _closing = true;
            IRootIdentityHandle? owned = _sandbox;
            owned?.Dispose();
            _sandbox = null; // Unknown close retains this exact handle for retry.
        }
    }

    private static SpaceClaimException Denied(string suffix) => new("space.owned_validation_" + suffix);
}
