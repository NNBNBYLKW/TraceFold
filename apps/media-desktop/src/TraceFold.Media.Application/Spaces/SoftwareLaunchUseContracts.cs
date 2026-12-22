namespace TraceFold.Media.Application.Spaces;

/// <summary>Catalog/config observations, never a live root or process grant. Paths preserve their raw spelling.</summary>
public sealed record SoftwareLaunchTargetObservation(string SoftwareRelativePayloadPath,
    string PayloadRelativeExecutablePath, string PayloadRelativeWorkingDirectory,
    long ExecutableLength, string ExecutableSha256);

/// <summary>Observations valid only while the actual launch use remains held; not a persistable capability.</summary>
public sealed record SoftwareLaunchVerifiedTarget(RootIdentity PayloadIdentity, RootIdentity ExecutableIdentity,
    RootIdentity WorkingDirectoryIdentity, string ExecutablePath, string WorkingDirectoryPath,
    long ExecutableLength, string ExecutableSha256);

/// <summary>
/// Resources-only child of the actual native owner. It must not close the use,
/// session, borrowed parent or an outer chain that closes them. LifetimeResolved
/// means actual whole-tree exit or definite no-process creation, not PID/handle
/// availability, cancellation, a completed task or a historical ledger row.
/// ResourcesClosed means actual owned IO/handles/cleanup have joined and closed;
/// a repeated no-op Dispose after failure is never that acknowledgement.
/// </summary>
public interface ISoftwareLaunchOwnedResources : IAsyncDisposable
{
    bool SoftwareLaunchLifetimeResolved { get; }
    bool SoftwareLaunchResourcesClosed { get; }
}
