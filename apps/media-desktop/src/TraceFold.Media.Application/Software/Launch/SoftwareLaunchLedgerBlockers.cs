namespace TraceFold.Media.Application.Software.Launch;

public enum SoftwareLaunchLedgerActivityState
{
    Clear,
    Blocked,
    Unknown
}

public sealed record SoftwareLaunchLedgerActivityBlocker(
    Guid LaunchId,
    Guid PackageId,
    Guid MediaAssetId,
    int LaunchOrdinal,
    SoftwareLaunchLedgerState State);

/// <summary>
/// A consumer projection, never a process/root/lease grant. Unknown must be
/// treated as a completion block. Starting, Running and Unknown are all
/// nonterminal, including rows loaded after a Host restart.
/// </summary>
public sealed record SoftwareLaunchLedgerBlockerProjection(
    SoftwareLaunchLedgerActivityState State,
    IReadOnlyList<SoftwareLaunchLedgerActivityBlocker> Blockers)
{
    public bool PreventsNormalCompletion =>
        State != SoftwareLaunchLedgerActivityState.Clear;
}

public static class SoftwareLaunchLedgerBlockerProjector
{
    public static SoftwareLaunchLedgerBlockerProjection Project(
        SoftwareLaunchLedgerActivityObservation? observation,
        SoftwareLaunchLedgerActivityQuery? query = null)
    {
        if (observation is null || !observation.ObservationComplete
            || observation.Records is null)
            return Unknown();

        SoftwareLaunchLedgerActivityQuery effective =
            query ?? new SoftwareLaunchLedgerActivityQuery();
        bool filterByAsset = effective.PackageId is not null
            || effective.MediaAssetId is not null;
        if (filterByAsset
            && (effective.PackageId is not { } packageId
                || effective.MediaAssetId is not { } mediaAssetId
                || packageId == Guid.Empty || mediaAssetId == Guid.Empty
                || packageId != mediaAssetId))
            return Unknown();

        var blockers = new List<SoftwareLaunchLedgerActivityBlocker>();
        try
        {
            foreach (SoftwareLaunchLedgerRecord? record in observation.Records)
            {
                if (record is null)
                    return Unknown();
                SoftwareLaunchLedgerStateMachine.ValidateRecord(record);
                if (!SoftwareLaunchLedgerStateMachine.IsNonterminal(
                        record.State))
                    return Unknown();
                if (filterByAsset
                    && (record.Intent.PackageId != effective.PackageId
                        || record.Intent.MediaAssetId
                            != effective.MediaAssetId))
                    continue;
                blockers.Add(new(record.Intent.LaunchId,
                    record.Intent.PackageId, record.Intent.MediaAssetId,
                    record.Intent.LaunchOrdinal, record.State));
            }
        }
        catch (SoftwareLaunchLedgerException)
        {
            return Unknown();
        }

        return blockers.Count == 0
            ? Clear()
            : new(SoftwareLaunchLedgerActivityState.Blocked,
                Array.AsReadOnly(blockers.ToArray()));
    }

    private static SoftwareLaunchLedgerBlockerProjection Clear() =>
        new(SoftwareLaunchLedgerActivityState.Clear, []);

    private static SoftwareLaunchLedgerBlockerProjection Unknown() =>
        new(SoftwareLaunchLedgerActivityState.Unknown, []);
}
