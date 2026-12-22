namespace TraceFold.Media.Application.StorageUsage;

public enum StorageUsageRole { Inbox, Library, Work, Logs, Software, Cache, Database, DatabaseWal, DatabaseShm }
public enum StorageUsageTargetKind { Directory, File }
public enum StorageUsageTargetState { Configured, NotConfigured, Unknown }
public enum StorageUsageStatus { Complete, Partial, Missing, Unreadable, NotConfigured, Unknown }
public enum StorageUsageSnapshotStatus { Complete, Partial, Failed }
public enum StorageUsageOverlapKind { SameTarget, FirstContainsSecond, SecondContainsFirst, Unknown }

[Flags]
public enum StorageUsageLimitsReached { None = 0, FileCount = 1, DirectoryCount = 2, Depth = 4, Elapsed = 8 }

/// <summary>
/// Configuration supplied only by the current Host's trusted path adapter;
/// neither this DTO nor its path is an OS permission or a writer capability.
/// Unconfigured/unknown roles must not be replaced with guessed defaults.
/// </summary>
public sealed record StorageUsageTarget(StorageUsageRole Role, StorageUsageTargetKind Kind,
    string? FullPath, StorageUsageTargetState State);

public interface IStorageUsageTargetProvider
{
    /// <summary>
    /// Reads actual current Host paths, guarded settings store and managed
    /// descriptor/context. Must not call DirectorySettingsService.LoadAsync,
    /// bind roles, initialize settings or infer legacy Software/Cache defaults.
    /// </summary>
    Task<IReadOnlyList<StorageUsageTarget>> LoadCurrentAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Observed logical lengths/counts, not physical allocation or reclaimable
/// bytes. Partial values are observed lower bounds, never completed totals.
/// TargetKey is an observation/deduplication key, not physical authority.
/// </summary>
public sealed record StorageUsageObservation(StorageUsageRole Role, string? TargetKey, string? DisplayPath,
    StorageUsageStatus Status, long? LogicalBytes, long? FileCount, long? DirectoryCount,
    long SkippedReparsePoints = 0, StorageUsageLimitsReached LimitsReached = StorageUsageLimitsReached.None,
    string? VolumeKey = null, string? ErrorCode = null);

/// <summary>Volume capacity/free space is separate from role logical usage; never summed into it.</summary>
public sealed record StorageUsageVolume(string Key, string DisplayName, StorageUsageStatus Status,
    long? TotalBytes, long? AvailableBytes, string? ErrorCode = null);

public sealed record StorageUsageOverlap(StorageUsageRole FirstRole, StorageUsageRole SecondRole,
    StorageUsageOverlapKind Kind);
public sealed record StorageUsageIssue(string Code, StorageUsageRole? Role = null);

public static class StorageUsageIssueCode
{
    public const string ProbeFailed = "storage_usage.probe_failed";
    public const string MissingRole = "storage_usage.missing_role";
    public const string InvalidObservation = "storage_usage.invalid_observation";
    public const string ConflictingTarget = "storage_usage.conflicting_target";
    public const string InvalidVolume = "storage_usage.invalid_volume";
    public const string InvalidOverlap = "storage_usage.invalid_overlap";
}

public sealed record StorageUsageProbeResult(IReadOnlyList<StorageUsageObservation> Observations,
    IReadOnlyList<StorageUsageVolume> Volumes, IReadOnlyList<StorageUsageOverlap> Overlaps,
    IReadOnlyList<StorageUsageIssue> Issues);

/// <summary>
/// A non-atomic current-space observation, with one row per role. Shared or
/// nested targets must not be summed; this contract deliberately has no total.
/// Volume capacity is separate. Missing/unreadable/unknown is not successful zero.
/// </summary>
public sealed record StorageUsageSnapshot(StorageUsageSnapshotStatus Status,
    IReadOnlyList<StorageUsageObservation> Observations, IReadOnlyList<StorageUsageVolume> Volumes,
    IReadOnlyList<StorageUsageOverlap> Overlaps, IReadOnlyList<StorageUsageIssue> Issues);

public sealed class StorageUsageBudget
{
    public StorageUsageBudget(int maximumFiles = 10_000, int maximumDirectories = 2_000,
        int maximumDepth = 32, TimeSpan? maximumElapsed = null)
    {
        if (maximumFiles is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(maximumFiles));
        if (maximumDirectories is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(maximumDirectories));
        if (maximumDepth is < 0 or > 256) throw new ArgumentOutOfRangeException(nameof(maximumDepth));
        TimeSpan elapsed = maximumElapsed ?? TimeSpan.FromSeconds(2);
        if (elapsed <= TimeSpan.Zero || elapsed > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(maximumElapsed));
        MaximumFiles = maximumFiles;
        MaximumDirectories = maximumDirectories;
        MaximumDepth = maximumDepth;
        MaximumElapsed = elapsed;
    }
    public int MaximumFiles { get; }
    public int MaximumDirectories { get; }
    public int MaximumDepth { get; }
    /// <summary>Soft checkpoints between operations, not a hard IO timeout or abandonment deadline.</summary>
    public TimeSpan MaximumElapsed { get; }
}

public interface IStorageUsageProbe
{
    /// <summary>
    /// Uses only its trusted current Host target provider. The filesystem walk
    /// reads metadata only: no source content reads, creation, writes, link
    /// traversal or cross-space discovery. Capturing configured targets can
    /// first read settings SQL, with normal SQLite sidecar/lock bookkeeping;
    /// this is not a guarantee of zero filesystem IO/writes for the whole call.
    /// It does not authorize business database writes or journal/ACL changes.
    /// Never return or throw before in-flight IO owned by this call has ended.
    /// </summary>
    Task<StorageUsageProbeResult> ObserveAsync(StorageUsageBudget budget, CancellationToken cancellationToken);
}

public interface IStorageUsageService
{
    /// <summary>Explicit refresh, serialized until the previous probe truly finishes; no poller or cleanup.</summary>
    Task<StorageUsageSnapshot> RefreshAsync(CancellationToken cancellationToken);
}
