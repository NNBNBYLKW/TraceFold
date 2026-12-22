namespace TraceFold.Media.Application.Ingest;

/// <summary>
/// Creates the hidden Inbox/ledger owner required by the existing ingest
/// foreign keys. The returned identity is not source or publication authority.
/// </summary>
public interface IExplicitComicFolderImportStore
{
    Task<Guid> CreateDraftAsync(
        string displayName,
        CancellationToken cancellationToken);

    Task DiscardDraftAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken);
}
