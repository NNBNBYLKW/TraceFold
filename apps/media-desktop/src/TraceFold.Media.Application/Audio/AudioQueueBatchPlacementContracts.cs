namespace TraceFold.Media.Application.Audio;

/// <summary>
/// Result of moving or inserting one exact, already ordered audio selection as
/// a contiguous block immediately after the current queue entry.
/// </summary>
public enum AudioQueueBatchPlacementOutcome
{
    Placed,
    AlreadyPlaced,
    Superseded,
    Unavailable,
    Invalid,
    Ambiguous,
    Conflict,
    QueueFull
}

/// <summary>
/// Post-command facts for one atomic batch placement. <see cref="MovedCount"/>
/// counts existing selected entries in the placed block (excluding the current
/// entry when it was selected); a no-op reports zero for both change counts.
/// </summary>
public sealed record AudioQueueBatchPlacementResult(
    AudioQueueBatchPlacementOutcome Outcome,
    int AddedCount,
    int MovedCount,
    bool CurrentWasSelected,
    long QueueRevision);