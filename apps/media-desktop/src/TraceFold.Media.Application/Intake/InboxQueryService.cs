namespace TraceFold.Media.Application.Intake;

public sealed class InboxQueryService(IInboxQueryStore store) : IInboxQueryService
{
    public Task<IReadOnlyList<InboxCardDto>> SearchAsync(
        InboxQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return store.SearchAsync(query, cancellationToken);
    }

    public Task<InboxDetailsDto?> GetDetailsAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken) =>
        store.GetDetailsAsync(inboxItemId, cancellationToken);

    public Task<InboxMissingClearOutcome> ClearReviewedMissingAsync(
        InboxMissingReview review,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        cancellationToken.ThrowIfCancellationRequested();
        if (review.QueryScopeId == Guid.Empty || review.InboxItemId == Guid.Empty
            || string.IsNullOrWhiteSpace(review.ActualFilename)
            || review.MetadataVersion < 0 || review.ObservedVersion == default)
        {
            return Task.FromResult(InboxMissingClearOutcome.Changed);
        }
        return store.ClearReviewedMissingAsync(review, cancellationToken);
    }

    public Task ClearMissingAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken) =>
        store.ClearMissingAsync(inboxItemId, cancellationToken);
}
