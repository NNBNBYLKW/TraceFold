using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Comics;

namespace TraceFold.Media.Infrastructure.Ingest;

internal sealed class OwnedComicDirectoryStagingCapability(
    ComicDirectoryStagingLease lease)
    : IComicSourceStagingCapability
{
    private readonly ComicDirectoryStagingLease _lease = lease
        ?? throw new ArgumentNullException(nameof(lease));
    private readonly IComicSourceStagingCapability _capability = lease;

    public ComicSourceStagingKind StagingKind =>
        _capability.StagingKind;

    public StagedComicSource Staged => _capability.Staged;

    internal ComicDirectoryStagingLease Lease => _lease;

    public Task<TResult> RunVerifiedPublishAsync<TResult>(
        Guid ingestOperationId,
        Func<ComicSourcePublishProof, CancellationToken, Task<TResult>>
            publish,
        CancellationToken cancellationToken) =>
        _capability.RunVerifiedPublishAsync(
            ingestOperationId,
            publish,
            cancellationToken);
}
