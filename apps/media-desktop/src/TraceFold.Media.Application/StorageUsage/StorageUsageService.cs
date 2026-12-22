namespace TraceFold.Media.Application.StorageUsage;

/// <summary>Read-only composition. One refresh retains the gate until its probe has actually ended.</summary>
public sealed class StorageUsageService : IStorageUsageService
{
    private readonly IStorageUsageProbe _probe;
    private readonly StorageUsageBudget _budget;
    private readonly SemaphoreSlim _refresh = new(1, 1);

    public StorageUsageService(IStorageUsageProbe probe, StorageUsageBudget? budget = null)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _budget = budget ?? new StorageUsageBudget();
    }

    public async Task<StorageUsageSnapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            // No deadline race or detached IO: even an unresponsive probe must
            // finish before cancellation is reported and another refresh runs.
            StorageUsageProbeResult result = await _probe.ObserveAsync(_budget, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            StorageUsageSnapshot snapshot = Project(result, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return snapshot;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(StorageUsageSnapshotStatus.Failed,
                Array.AsReadOnly(Enum.GetValues<StorageUsageRole>().Select(role => Unknown(role, StorageUsageIssueCode.ProbeFailed)).ToArray()),
                Array.Empty<StorageUsageVolume>(), Array.Empty<StorageUsageOverlap>(),
                Array.AsReadOnly(new[] { new StorageUsageIssue(StorageUsageIssueCode.ProbeFailed) }));
        }
        finally { _refresh.Release(); }
    }

    private static StorageUsageSnapshot Project(StorageUsageProbeResult result, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(result.Observations);
        ArgumentNullException.ThrowIfNull(result.Volumes);
        ArgumentNullException.ThrowIfNull(result.Overlaps);
        ArgumentNullException.ThrowIfNull(result.Issues);
        var issues = new List<StorageUsageIssue>(result.Issues);
        var observations = new Dictionary<StorageUsageRole, StorageUsageObservation>();
        foreach (StorageUsageObservation item in result.Observations)
        {
            token.ThrowIfCancellationRequested();
            if (item is null || !Enum.IsDefined(item.Role))
            {
                issues.Add(new(StorageUsageIssueCode.InvalidObservation));
                continue;
            }
            if (observations.ContainsKey(item.Role) || !Valid(item))
            {
                observations[item.Role] = Unknown(item.Role, StorageUsageIssueCode.InvalidObservation, item.DisplayPath);
                issues.Add(new(StorageUsageIssueCode.InvalidObservation, item.Role));
                continue;
            }
            observations.Add(item.Role, item.Status == StorageUsageStatus.Complete
                && (item.LimitsReached != StorageUsageLimitsReached.None || item.SkippedReparsePoints > 0)
                    ? item with { Status = StorageUsageStatus.Partial } : item);
        }
        foreach (StorageUsageRole role in Enum.GetValues<StorageUsageRole>())
        {
            if (observations.ContainsKey(role)) continue;
            observations.Add(role, Unknown(role, StorageUsageIssueCode.MissingRole));
            issues.Add(new(StorageUsageIssueCode.MissingRole, role));
        }

        foreach (IGrouping<string, StorageUsageObservation> shared in observations.Values
            .Where(item => item.TargetKey is not null).GroupBy(item => item.TargetKey!, StringComparer.Ordinal).ToArray())
        {
            StorageUsageObservation first = shared.First();
            if (shared.All(item => SameMeasurement(first, item))) continue;
            foreach (StorageUsageObservation item in shared)
            {
                observations[item.Role] = Unknown(item.Role, StorageUsageIssueCode.ConflictingTarget, item.DisplayPath);
                issues.Add(new(StorageUsageIssueCode.ConflictingTarget, item.Role));
            }
        }

        var volumes = new Dictionary<string, StorageUsageVolume>(StringComparer.Ordinal);
        foreach (StorageUsageVolume volume in result.Volumes)
        {
            token.ThrowIfCancellationRequested();
            if (volume is null || string.IsNullOrWhiteSpace(volume.Key))
            {
                issues.Add(new(StorageUsageIssueCode.InvalidVolume));
                continue;
            }
            bool duplicateConflict = volumes.TryGetValue(volume.Key, out StorageUsageVolume? previous) && previous != volume;
            if (duplicateConflict || !Valid(volume))
            {
                volumes[volume.Key] = new(volume.Key, volume.DisplayName, StorageUsageStatus.Unknown,
                    null, null, StorageUsageIssueCode.InvalidVolume);
                issues.Add(new(StorageUsageIssueCode.InvalidVolume));
            }
            else if (previous is null) volumes.Add(volume.Key, volume);
        }
        foreach (StorageUsageObservation item in observations.Values)
        {
            if (item.VolumeKey is null || volumes.ContainsKey(item.VolumeKey)) continue;
            volumes.Add(item.VolumeKey, new(item.VolumeKey, item.VolumeKey, StorageUsageStatus.Unknown,
                null, null, StorageUsageIssueCode.InvalidVolume));
            issues.Add(new(StorageUsageIssueCode.InvalidVolume, item.Role));
        }

        var overlaps = new Dictionary<(StorageUsageRole, StorageUsageRole), StorageUsageOverlap>();
        foreach (StorageUsageOverlap overlap in result.Overlaps)
        {
            token.ThrowIfCancellationRequested();
            if (overlap is null || !Enum.IsDefined(overlap.FirstRole) || !Enum.IsDefined(overlap.SecondRole)
                || overlap.FirstRole == overlap.SecondRole || !Enum.IsDefined(overlap.Kind))
            {
                issues.Add(new(StorageUsageIssueCode.InvalidOverlap));
                continue;
            }
            AddOverlap(overlaps, Normalize(overlap), issues);
        }
        StorageUsageObservation[] ordered = observations.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
        for (int first = 0; first < ordered.Length; first++)
        for (int second = first + 1; second < ordered.Length; second++)
            if (ordered[first].TargetKey is { } key && key == ordered[second].TargetKey)
                AddOverlap(overlaps, new(ordered[first].Role, ordered[second].Role, StorageUsageOverlapKind.SameTarget), issues);
        bool partial = issues.Count > 0 || ordered.Any(item => item.Status is not (StorageUsageStatus.Complete or StorageUsageStatus.NotConfigured))
            || volumes.Values.Any(volume => volume.Status != StorageUsageStatus.Complete)
            || overlaps.Values.Any(overlap => overlap.Kind == StorageUsageOverlapKind.Unknown);
        return new(partial ? StorageUsageSnapshotStatus.Partial : StorageUsageSnapshotStatus.Complete,
            Array.AsReadOnly(ordered), Array.AsReadOnly(volumes.Values.OrderBy(volume => volume.Key, StringComparer.Ordinal).ToArray()),
            Array.AsReadOnly(overlaps.Values.OrderBy(overlap => overlap.FirstRole).ThenBy(overlap => overlap.SecondRole).ToArray()),
            issues.AsReadOnly());
    }

    private static bool Valid(StorageUsageObservation item)
    {
        if (!Enum.IsDefined(item.Status) || item.LogicalBytes < 0 || item.FileCount < 0 || item.DirectoryCount < 0
            || item.SkippedReparsePoints < 0 || (item.LimitsReached & ~(StorageUsageLimitsReached.FileCount
                | StorageUsageLimitsReached.DirectoryCount | StorageUsageLimitsReached.Depth | StorageUsageLimitsReached.Elapsed)) != 0)
            return false;
        if (item.TargetKey is not null && string.IsNullOrWhiteSpace(item.TargetKey)) return false;
        if (item.Status is not (StorageUsageStatus.Complete or StorageUsageStatus.Partial))
            return item.LogicalBytes is null && item.FileCount is null && item.DirectoryCount is null;
        if (string.IsNullOrWhiteSpace(item.TargetKey) || string.IsNullOrWhiteSpace(item.DisplayPath)) return false;
        if (item.Status == StorageUsageStatus.Partial) return true;
        return item.LogicalBytes.HasValue && item.FileCount.HasValue && item.DirectoryCount.HasValue
            && (item.Role is not (StorageUsageRole.Database or StorageUsageRole.DatabaseWal or StorageUsageRole.DatabaseShm)
                || item.FileCount == 1 && item.DirectoryCount == 0);
    }

    private static bool Valid(StorageUsageVolume volume) => Enum.IsDefined(volume.Status)
        && !(volume.TotalBytes < 0 || volume.AvailableBytes < 0 || volume.AvailableBytes > volume.TotalBytes)
        && (volume.Status == StorageUsageStatus.Complete
            ? volume.TotalBytes.HasValue && volume.AvailableBytes.HasValue
            : volume.Status == StorageUsageStatus.Partial || volume.TotalBytes is null && volume.AvailableBytes is null);

    private static bool SameMeasurement(StorageUsageObservation first, StorageUsageObservation second) =>
        first.Status == second.Status && first.LogicalBytes == second.LogicalBytes && first.FileCount == second.FileCount
        && first.DirectoryCount == second.DirectoryCount && first.SkippedReparsePoints == second.SkippedReparsePoints
        && first.LimitsReached == second.LimitsReached && first.VolumeKey == second.VolumeKey && first.ErrorCode == second.ErrorCode;

    private static StorageUsageOverlap Normalize(StorageUsageOverlap overlap) => (int)overlap.FirstRole <= (int)overlap.SecondRole
        ? overlap : new(overlap.SecondRole, overlap.FirstRole, overlap.Kind switch
        {
            StorageUsageOverlapKind.FirstContainsSecond => StorageUsageOverlapKind.SecondContainsFirst,
            StorageUsageOverlapKind.SecondContainsFirst => StorageUsageOverlapKind.FirstContainsSecond,
            _ => overlap.Kind
        });

    private static void AddOverlap(Dictionary<(StorageUsageRole, StorageUsageRole), StorageUsageOverlap> overlaps,
        StorageUsageOverlap overlap, List<StorageUsageIssue> issues)
    {
        var key = (overlap.FirstRole, overlap.SecondRole);
        if (overlaps.TryGetValue(key, out StorageUsageOverlap? previous) && previous.Kind != overlap.Kind)
        {
            overlaps[key] = overlap with { Kind = StorageUsageOverlapKind.Unknown };
            issues.Add(new(StorageUsageIssueCode.InvalidOverlap));
        }
        else overlaps.TryAdd(key, overlap);
    }

    private static StorageUsageObservation Unknown(StorageUsageRole role, string code, string? path = null) =>
        new(role, null, path, StorageUsageStatus.Unknown, null, null, null, ErrorCode: code);
}
