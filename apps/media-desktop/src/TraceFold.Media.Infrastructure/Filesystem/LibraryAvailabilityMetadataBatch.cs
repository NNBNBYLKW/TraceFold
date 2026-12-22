using System.Runtime.CompilerServices;
using System.IO.Enumeration;

[assembly: InternalsVisibleTo("TraceFold.Media.Infrastructure.Tests")]

namespace TraceFold.Media.Infrastructure.Filesystem;

internal readonly record struct LibraryAvailabilityMetadataEntry(string FullPath, FileAttributes Attributes);

// Positive observations live only for one ProbeAsync call. No negative result is inferred from enumeration.
internal sealed class LibraryAvailabilityMetadataBatch
{
    internal const int MinimumCandidatesPerDirectory = 8;
    internal const int MaximumDirectories = 64;
    internal const int MaximumCandidates = 16_384;
    internal const int MaximumEntriesPerDirectory = 2_048;
    internal const int MaximumEntries = 16_384;
    internal const int MaximumRetainedPathCharacters = 2 * 1024 * 1024;
    internal const int MaximumEnumeratedPathCharacters = 4 * 1024 * 1024;
    private const FileAttributes RegularFileHintAttributes = FileAttributes.Archive | FileAttributes.Compressed |
        FileAttributes.Encrypted | FileAttributes.Hidden | FileAttributes.Normal | FileAttributes.NotContentIndexed |
        FileAttributes.ReadOnly | FileAttributes.SparseFile | FileAttributes.System | FileAttributes.Temporary;

    private readonly HashSet<string> available = new(StringComparer.Ordinal);

    internal bool HasAvailableHint(string trustedPath) => available.Contains(trustedPath);

    internal static LibraryAvailabilityMetadataBatch Create(
        string root,
        IReadOnlyList<string> relativePaths,
        Func<string, bool> canEnumerateDirectory,
        Func<string, IEnumerable<LibraryAvailabilityMetadataEntry>> enumerate,
        CancellationToken cancellationToken)
    {
        var batch = new LibraryAvailabilityMetadataBatch();
        if (relativePaths.Count < MinimumCandidatesPerDirectory) return batch;

        var groups = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var candidates = 0;
        var retainedCharacters = 0;
        // Bound planning as well as metadata/retention. All unplanned paths use the ordinary scalar chain.
        for (var i = 0; i < Math.Min(relativePaths.Count, MaximumCandidates); i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string trusted;
            string? directory;
            try
            {
                var relative = relativePaths[i];
                if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) continue;
                trusted = ControlledPathGuard.RequireDescendant(root, Path.Combine(root, relative));
                directory = Path.GetDirectoryName(trusted);
            }
            catch (Exception error) when (error is ControlledPathException or ArgumentException or NotSupportedException or PathTooLongException)
            { continue; }
            if (directory is null) continue;
            var isNewDirectory = !groups.TryGetValue(directory, out var wanted);
            if (isNewDirectory && groups.Count == MaximumDirectories) break;
            if (!isNewDirectory && wanted!.Contains(trusted)) continue;
            var cost = trusted.Length + (isNewDirectory ? directory.Length : 0);
            if (retainedCharacters + cost > MaximumRetainedPathCharacters || candidates == MaximumCandidates) break;
            if (isNewDirectory) { wanted = new HashSet<string>(StringComparer.Ordinal); groups.Add(directory, wanted); }
            wanted!.Add(trusted); candidates++; retainedCharacters += cost;
        }

        var entriesRead = 0;
        var enumeratedCharacters = 0;
        var pathBudgetExhausted = false;
        foreach (var (directory, wanted) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entriesRead == MaximumEntries || pathBudgetExhausted) break;
            if (wanted.Count < MinimumCandidatesPerDirectory) continue;
            var observed = new HashSet<string>(StringComparer.Ordinal);
            var uncertain = new HashSet<string>(StringComparer.Ordinal);
            var complete = false;
            try
            {
                if (!canEnumerateDirectory(directory)) continue;
                using var iterator = enumerate(directory).GetEnumerator();
                var directoryEntries = 0;
                while (directoryEntries < MaximumEntriesPerDirectory && entriesRead < MaximumEntries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!iterator.MoveNext()) { complete = true; break; }
                    directoryEntries++; entriesRead++;
                    var entry = iterator.Current;
                    if (enumeratedCharacters + entry.FullPath.Length > MaximumEnumeratedPathCharacters)
                    { pathBudgetExhausted = true; break; }
                    enumeratedCharacters += entry.FullPath.Length;
                    // Exact spelling only: never fold case or normalize Unicode on a possibly case-sensitive volume.
                    // Unknown (-1), directory, reparse and non-file metadata cannot authorize a positive shortcut.
                    if (wanted.TryGetValue(entry.FullPath, out var canonical))
                    {
                        if ((entry.Attributes & ~RegularFileHintAttributes) == 0 &&
                            !uncertain.Contains(canonical)) observed.Add(canonical);
                        else { observed.Remove(canonical); uncertain.Add(canonical); }
                    }
                    if (observed.Count + uncertain.Count == wanted.Count) { complete = true; break; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                // Listing needs stronger permissions than scalar attribute reads. Even partial positives from a
                // failed listing are discarded; callers retain the existing per-path access/error classification.
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (complete) batch.available.UnionWith(observed);
            // An exhausted directory/global budget leaves this group's candidates on the scalar path.
        }
        return batch;
    }

    internal static IEnumerable<LibraryAvailabilityMetadataEntry> Enumerate(string directory)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
            MatchCasing = MatchCasing.CaseSensitive,
            MatchType = MatchType.Simple
        };
        // No Refresh and no negative inference are added here.
        var entries = new FileSystemEnumerable<LibraryAvailabilityMetadataEntry>(
            directory,
            (ref FileSystemEntry entry) =>
                new(entry.ToFullPath(), entry.Attributes),
            options);
        foreach (var entry in entries)
            yield return entry;
    }
}
