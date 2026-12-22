using System.Security;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Infrastructure.Diagnostics;

namespace TraceFold.Media.Infrastructure.StorageUsage;

/// <summary>
/// Explicit current-Host observation; constructors are inert. The filesystem scan reads only
/// metadata. Its injected target provider may read SQLite settings with normal journal/lock
/// bookkeeping: the transitive refresh is business-read-only, not a guarantee of zero file writes.
/// No business-record writes, missing-main-database creation, role binding or cleanup are requested.
/// Logical lengths are not physical allocation or reclaimable bytes.
/// </summary>
public sealed class FileSystemStorageUsageProbe : IStorageUsageProbe
{
    private readonly IStorageUsageTargetProvider _targets;
    private readonly IVolumeSpaceReader _volumes;
    private readonly IStorageUsageFileSystem _files;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileSystemStorageUsageProbe(IStorageUsageTargetProvider targets, IVolumeSpaceReader volumes)
        : this(targets, volumes, new StorageUsageFileSystem(), TimeProvider.System) { }

    internal FileSystemStorageUsageProbe(IStorageUsageTargetProvider targets, IVolumeSpaceReader volumes,
        IStorageUsageFileSystem files, TimeProvider clock)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public async Task<StorageUsageProbeResult> ObserveAsync(StorageUsageBudget budget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(budget);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Synchronous filesystem/DriveInfo calls can block in the OS. Await the real worker
            // even after cancellation; never free this gate via WhenAny/WaitAsync timeout.
            return await Task.Run(() => ObserveCoreAsync(budget, cancellationToken),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<StorageUsageProbeResult> ObserveCoreAsync(StorageUsageBudget limits, CancellationToken token)
    {
        var budget = new WorkBudget(limits, _clock, token);
        IReadOnlyList<StorageUsageTarget> supplied = await _targets.LoadCurrentAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (supplied.Count > Enum.GetValues<StorageUsageRole>().Length)
            throw new InvalidOperationException("storage_usage.too_many_targets");
        StorageUsageTarget[] targets = supplied.ToArray();
        var results = new Dictionary<StorageUsageRole, StorageUsageObservation>();
        var paths = new Dictionary<string, List<StorageUsageTarget>>(StringComparer.OrdinalIgnoreCase);
        var volumes = new Dictionary<string, StorageUsageVolume>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<StorageUsageIssue>();

        foreach (IGrouping<StorageUsageRole, StorageUsageTarget> role in targets.GroupBy(target => target.Role))
        {
            StorageUsageTarget target = role.First();
            if (!Enum.IsDefined(target.Role) || role.Count() != 1 || !Enum.IsDefined(target.Kind)
                || !Enum.IsDefined(target.State))
            {
                results[target.Role] = Empty(target.Role, StorageUsageStatus.Unknown, "storage_usage.invalid_target");
                issues.Add(new(StorageUsageIssueCode.ConflictingTarget, target.Role));
                continue;
            }
            if (target.State != StorageUsageTargetState.Configured)
            {
                results[target.Role] = Empty(target.Role,
                    target.State == StorageUsageTargetState.NotConfigured
                        ? StorageUsageStatus.NotConfigured : StorageUsageStatus.Unknown,
                    target.State == StorageUsageTargetState.NotConfigured
                        ? "storage_usage.not_configured" : "storage_usage.target_unknown");
                continue;
            }
            string path;
            try { path = NormalizeLocalPath(target.FullPath); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                results[target.Role] = Empty(target.Role, StorageUsageStatus.Unknown, "storage_usage.invalid_path");
                continue;
            }
            if (!paths.TryGetValue(path, out List<StorageUsageTarget>? shared)) paths[path] = shared = [];
            shared.Add(target);
        }

        // Small database/sidecar metadata precedes potentially large directory walks. One global budget.
        foreach ((string path, List<StorageUsageTarget> shared) in paths.OrderBy(pair =>
                     pair.Value[0].Kind == StorageUsageTargetKind.File ? 0 : 1))
        {
            token.ThrowIfCancellationRequested();
            var measured = new Measurement();
            string? volumeKey = null;
            if (shared.Any(target => target.Kind != shared[0].Kind))
                measured.Fail("storage_usage.conflicting_kind", StorageUsageStatus.Unknown);
            else
            {
                try
                {
                    budget.BeforeEntry();
                    StorageUsageEntry root = _files.ReadEntry(path, budget.Checkpoint);
                    if (root.IsReparsePoint)
                        measured.SkipReparse();
                    else if (root.IsDirectory != (shared[0].Kind == StorageUsageTargetKind.Directory))
                        measured.Fail("storage_usage.kind_mismatch", StorageUsageStatus.Unknown);
                    else
                    {
                        string requestedRoot = Path.GetPathRoot(path)!;
                        if (!volumes.TryGetValue(requestedRoot, out StorageUsageVolume? volume))
                        {
                            volume = await ReadVolumeAsync(requestedRoot, budget, token).ConfigureAwait(false);
                            volumes.Add(requestedRoot, volume);
                        }
                        // Cache lookup follows Windows path casing. DTO keys are opaque/ordinal:
                        // every role must reference the actual cached record's exact key spelling.
                        volumeKey = volume.Key;
                        Walk(path, root, 0, measured, budget);
                    }
                }
                catch (BudgetStopped stop) { measured.Limits |= stop.Limits; }
                catch (StorageUsageReparseException) { measured.SkipReparse(); }
                catch (Exception error) when (IsReadFailure(error))
                { measured.Fail(FailureCode(error), FailureStatus(error)); }
            }
            foreach (StorageUsageTarget target in shared)
                results[target.Role] = measured.Observation(target.Role, path, volumeKey);
        }

        token.ThrowIfCancellationRequested();
        foreach (StorageUsageVolume volume in volumes.Values)
            if (volume.Status != StorageUsageStatus.Complete)
                issues.Add(new(volume.ErrorCode ?? "storage_usage.volume_unknown"));
        return new(targets.Select(target => results[target.Role]).DistinctBy(row => row.Role).ToArray(),
            volumes.Values.ToArray(), Overlaps(paths), issues.ToArray());
    }

    private void Walk(string path, StorageUsageEntry before, int depth, Measurement measured, WorkBudget budget)
    {
        budget.Checkpoint();
        if (before.IsReparsePoint) { measured.SkipReparse(); return; }
        if (!before.IsDirectory)
        {
            if (before.Length is not (>= 0)) { measured.Fail("storage_usage.length_unknown"); return; }
            StorageUsageEntry after = _files.ReadEntry(path, budget.Checkpoint);
            budget.Checkpoint();
            if (after.IsReparsePoint) { measured.SkipReparse(); return; }
            if (before != after) { measured.Fail("storage_usage.metadata_changed"); return; }
            try { measured.Bytes = checked(measured.Bytes + before.Length.Value); }
            catch (OverflowException) { measured.Fail("storage_usage.length_overflow"); return; }
            measured.Started = true;
            measured.Files++;
            budget.Files++;
            return;
        }

        if (depth > budget.Limits.MaximumDepth)
        { measured.Limits |= StorageUsageLimitsReached.Depth; return; }
        measured.Started = true;
        measured.Directories++;
        budget.Directories++;
        try
        {
            using IEnumerator<string> entries = _files.EnumerateChildren(path, budget.Checkpoint).GetEnumerator();
            while (true)
            {
                budget.BeforeNextEntry();
                if (!entries.MoveNext()) break;
                budget.Checkpoint();
                string child;
                try { child = NormalizeLocalPath(entries.Current); }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
                { measured.Fail("storage_usage.invalid_child_path"); continue; }
                if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(child), path))
                { measured.Fail("storage_usage.enumeration_outside_parent"); continue; }
                try
                {
                    budget.BeforeEntry();
                    StorageUsageEntry entry = _files.ReadEntry(child, budget.Checkpoint);
                    Walk(child, entry, depth + 1, measured, budget);
                }
                catch (StorageUsageReparseException) { measured.SkipReparse(); }
                catch (Exception error) when (IsReadFailure(error)) { measured.Fail(FailureCode(error)); }
            }
            StorageUsageEntry after = _files.ReadEntry(path, budget.Checkpoint);
            budget.Checkpoint();
            if (after.IsReparsePoint) measured.SkipReparse();
            else if (before != after) measured.Fail("storage_usage.metadata_changed");
        }
        catch (StorageUsageReparseException) { measured.SkipReparse(); }
        catch (Exception error) when (IsReadFailure(error)) { measured.Fail(FailureCode(error)); }
    }

    private async Task<StorageUsageVolume> ReadVolumeAsync(string root, WorkBudget budget, CancellationToken token)
    {
        try
        {
            budget.Checkpoint();
            VolumeSpace space = await _volumes.ReadAsync(root, token).ConfigureAwait(false);
            budget.Checkpoint();
            return new(root, space.VolumeRoot, StorageUsageStatus.Complete, space.TotalBytes, space.AvailableBytes);
        }
        catch (BudgetStopped)
        { return new(root, root, StorageUsageStatus.Unknown, null, null, "storage_usage.elapsed_budget"); }
        catch (Exception error) when (IsReadFailure(error) || error is ArgumentException or NotSupportedException)
        { return new(root, root, StorageUsageStatus.Unknown, null, null, "storage_usage.volume_unavailable"); }
    }

    private static StorageUsageObservation Empty(StorageUsageRole role, StorageUsageStatus status, string code)
        => new(role, null, null, status, null, null, null, ErrorCode: code);

    private static bool IsReadFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or SecurityException;
    private static StorageUsageStatus FailureStatus(Exception error) => error is FileNotFoundException
        or DirectoryNotFoundException ? StorageUsageStatus.Missing
        : error is UnauthorizedAccessException or SecurityException ? StorageUsageStatus.Unreadable
        : StorageUsageStatus.Unknown;
    private static string FailureCode(Exception error) => FailureStatus(error) switch
    {
        StorageUsageStatus.Missing => "storage_usage.path_missing",
        StorageUsageStatus.Unreadable => "storage_usage.path_unreadable",
        _ => "storage_usage.metadata_unavailable"
    };

    private static string NormalizeLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Contains('\0'))
            throw new ArgumentException("storage_usage.absolute_path_required");
        // This slice deliberately performs no UNC/network/share discovery.
        bool local = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\';
        bool volume = path.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase);
        if (!local && !volume) throw new ArgumentException("storage_usage.local_path_required");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static StorageUsageOverlap[] Overlaps(Dictionary<string, List<StorageUsageTarget>> paths)
    {
        (string Path, StorageUsageTarget Target)[] rows = paths
            .SelectMany(pair => pair.Value.Select(target => (pair.Key, target))).ToArray();
        var result = new List<StorageUsageOverlap>();
        for (int first = 0; first < rows.Length; first++)
        for (int second = first + 1; second < rows.Length; second++)
        {
            (string a, StorageUsageTarget left) = rows[first];
            (string b, StorageUsageTarget right) = rows[second];
            if (StringComparer.OrdinalIgnoreCase.Equals(a, b))
                result.Add(new(left.Role, right.Role, StorageUsageOverlapKind.SameTarget));
            else if (left.Kind == StorageUsageTargetKind.Directory && Contains(a, b))
                result.Add(new(left.Role, right.Role, StorageUsageOverlapKind.FirstContainsSecond));
            else if (right.Kind == StorageUsageTargetKind.Directory && Contains(b, a))
                result.Add(new(left.Role, right.Role, StorageUsageOverlapKind.SecondContainsFirst));
        }
        return result.ToArray();
    }

    private static bool Contains(string parent, string child) => child.StartsWith(
        Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase);

    private sealed class Measurement
    {
        public long Bytes, Files, Directories, Skipped;
        public bool Started;
        public string? Error;
        public StorageUsageStatus Failure = StorageUsageStatus.Unknown;
        public StorageUsageLimitsReached Limits;
        public void Fail(string code, StorageUsageStatus status = StorageUsageStatus.Partial)
        { Error ??= code; Failure = status; }
        public void SkipReparse() { Skipped++; Fail("storage_usage.reparse_skipped"); }
        public StorageUsageObservation Observation(StorageUsageRole role, string path, string? volume)
        {
            bool partial = Error is not null || Skipped != 0 || Limits != StorageUsageLimitsReached.None;
            StorageUsageStatus status = Started ? partial ? StorageUsageStatus.Partial : StorageUsageStatus.Complete
                : partial && Failure == StorageUsageStatus.Partial ? StorageUsageStatus.Partial : Failure;
            return new(role, path, path, status, Started ? Bytes : null, Started ? Files : null,
                Started ? Directories : null, Skipped, Limits, volume,
                Error ?? (Limits != StorageUsageLimitsReached.None ? "storage_usage.budget_reached" : null));
        }
    }

    private sealed class BudgetStopped(StorageUsageLimitsReached limits) : Exception
    { public StorageUsageLimitsReached Limits { get; } = limits; }

    private sealed class WorkBudget(StorageUsageBudget limits, TimeProvider clock, CancellationToken token)
    {
        private readonly long _start = clock.GetTimestamp();
        private int _entries;
        public StorageUsageBudget Limits { get; } = limits;
        public long Files, Directories;
        public void Checkpoint()
        {
            token.ThrowIfCancellationRequested();
            if (clock.GetElapsedTime(_start) >= Limits.MaximumElapsed)
                throw new BudgetStopped(StorageUsageLimitsReached.Elapsed);
        }
        public void BeforeNextEntry()
        {
            Checkpoint();
            StorageUsageLimitsReached hit = StorageUsageLimitsReached.None;
            if (Files >= Limits.MaximumFiles) hit |= StorageUsageLimitsReached.FileCount;
            if (Directories >= Limits.MaximumDirectories) hit |= StorageUsageLimitsReached.DirectoryCount;
            if (_entries >= Limits.MaximumFiles + Limits.MaximumDirectories)
                hit |= StorageUsageLimitsReached.FileCount | StorageUsageLimitsReached.DirectoryCount;
            if (hit != StorageUsageLimitsReached.None) throw new BudgetStopped(hit);
        }
        public void BeforeEntry() { BeforeNextEntry(); _entries++; }
    }
}
