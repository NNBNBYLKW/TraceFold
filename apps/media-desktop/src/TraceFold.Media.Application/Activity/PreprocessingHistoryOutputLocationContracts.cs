namespace TraceFold.Media.Application.Activity;

/// <summary>
/// One exact history-row click. Output is the immutable persisted projection
/// displayed for that row and acts only as a stale-row token.
/// </summary>
public sealed record PreprocessingHistoryOutputLocationRequest(
    Guid JobId,
    Guid InboxItemId,
    PreprocessingHistoryOutput Output);

/// <summary>
/// A retained read-only file and its controlled ancestor-chain locks.
/// Acquisition performs the full content verification. RevalidateAsync is the
/// lightweight same-authority/handle check called immediately before any
/// external handoff; it does not reread the complete media payload. The caller
/// owns this lease and must dispose it when the handoff ends.
/// </summary>
public interface IPreprocessingHistoryOutputLocationLease : IAsyncDisposable
{
    string FilePath { get; }

    string DirectoryPath { get; }

    Task<bool> RevalidateAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Resolves the current Host's active output for one exact persisted history
/// row. It accepts no caller path, database, SpaceId or command authority.
/// Null means the row/output is unavailable or stale at acquisition.
/// </summary>
public interface IPreprocessingHistoryOutputLocator
{
    Task<IPreprocessingHistoryOutputLocationLease?> TryAcquireAsync(
        PreprocessingHistoryOutputLocationRequest request,
        CancellationToken cancellationToken);
}
