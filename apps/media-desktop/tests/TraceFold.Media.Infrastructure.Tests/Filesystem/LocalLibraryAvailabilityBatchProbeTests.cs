using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Filesystem;

public sealed class LocalLibraryAvailabilityBatchProbeTests
{
    [Fact]
    public async Task Batched_probe_keeps_order_and_confirms_missing_only_through_scalar_fallback()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var calls = 0;
        var probe = new LocalLibraryAvailabilityProbe(directory =>
        { calls++; return LibraryAvailabilityMetadataBatch.Enumerate(directory); });
        var requested = paths.Append("missing.bin").ToArray();
        var result = await probe.ProbeAsync(root.Path, requested, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        Assert.Equal(Enumerable.Repeat(LibraryAssetAvailability.Available, paths.Length)
            .Append(LibraryAssetAvailability.ConfirmedMissing), result);
    }

    [Fact]
    public async Task Single_probe_does_not_add_a_directory_metadata_scan_and_is_fresh_after_a_batch()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var calls = 0;
        var probe = new LocalLibraryAvailabilityProbe(directory =>
        { calls++; return LibraryAvailabilityMetadataBatch.Enumerate(directory); });
        Assert.All(await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken), s => Assert.Equal(LibraryAssetAvailability.Available, s));
        Assert.Equal(1, calls);
        File.Delete(Path.Combine(root.Path, paths[0]));
        Assert.Equal(LibraryAssetAvailability.ConfirmedMissing,
            Assert.Single(await probe.ProbeAsync(root.Path, new[] { paths[0] }, TestContext.Current.CancellationToken)));
        await File.WriteAllTextAsync(Path.Combine(root.Path, paths[0]), "reappeared", TestContext.Current.CancellationToken);
        Assert.Equal(LibraryAssetAvailability.Available,
            Assert.Single(await probe.ProbeAsync(root.Path, new[] { paths[0] }, TestContext.Current.CancellationToken)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_later_batch_does_not_reuse_the_previous_calls_positive_hints()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var calls = 0;
        var probe = new LocalLibraryAvailabilityProbe(directory =>
        { calls++; return LibraryAvailabilityMetadataBatch.Enumerate(directory); });
        await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(root.Path, paths[0]));
        var missing = await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryAssetAvailability.ConfirmedMissing, missing[0]);
        await File.WriteAllTextAsync(Path.Combine(root.Path, paths[0]), "restored", TestContext.Current.CancellationToken);
        Assert.All(await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken), s => Assert.Equal(LibraryAssetAvailability.Available, s));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Listing_access_denial_falls_back_to_individually_readable_metadata()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var probe = new LocalLibraryAvailabilityProbe(_ => throw new UnauthorizedAccessException("Synthetic listing-only denial; no ACL mutation."));
        var result = await probe.ProbeAsync(root.Path, paths.Append("missing.bin").ToArray(), TestContext.Current.CancellationToken);
        Assert.All(result.Take(paths.Length), s => Assert.Equal(LibraryAssetAvailability.Available, s));
        Assert.Equal(LibraryAssetAvailability.ConfirmedMissing, result[^1]);
    }

    [Fact]
    public async Task A_partial_listing_failure_discards_its_earlier_positive_hint()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var first = Path.Combine(root.Path, paths[0]);
        IEnumerable<LibraryAvailabilityMetadataEntry> Partial(string _)
        {
            yield return new(first, FileAttributes.Normal);
            File.Delete(first);
            throw new IOException("Synthetic MoveNext failure after one positive.");
        }
        var probe = new LocalLibraryAvailabilityProbe(Partial);
        var result = await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryAssetAvailability.ConfirmedMissing, result[0]);
        Assert.All(result.Skip(1), s => Assert.Equal(LibraryAssetAvailability.Available, s));
    }

    [Fact]
    public async Task Sparse_directory_entry_budget_discards_partial_hints_and_stops_enumerating()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var first = Path.Combine(root.Path, paths[0]);
        var yielded = 0;
        var disposed = false;
        IEnumerable<LibraryAvailabilityMetadataEntry> Sparse(string directory)
        {
            try
            {
                yielded++; yield return new(first, FileAttributes.Normal);
                File.Delete(first);
                for (var i = 0; i < LibraryAvailabilityMetadataBatch.MaximumEntriesPerDirectory + 100; i++)
                { yielded++; yield return new(Path.Combine(directory, $"unrequested-{i}.bin"), FileAttributes.Normal); }
            }
            finally { disposed = true; }
        }
        var probe = new LocalLibraryAvailabilityProbe(Sparse);
        var result = await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryAvailabilityMetadataBatch.MaximumEntriesPerDirectory, yielded);
        Assert.True(disposed);
        Assert.Equal(LibraryAssetAvailability.ConfirmedMissing, result[0]);
        Assert.All(result.Skip(1), s => Assert.Equal(LibraryAssetAvailability.Available, s));
    }

    [Fact]
    public async Task A_file_reappearing_after_the_listing_is_seen_by_fresh_scalar_fallback()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        var first = Path.Combine(root.Path, paths[0]); File.Delete(first);
        IEnumerable<LibraryAvailabilityMetadataEntry> BeforeReappearance(string directory)
        {
            foreach (var path in paths.Skip(1)) yield return new(Path.Combine(directory, path), FileAttributes.Normal);
            File.WriteAllText(first, "reappeared after the metadata snapshot");
        }
        var probe = new LocalLibraryAvailabilityProbe(BeforeReappearance);
        Assert.All(await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken), s => Assert.Equal(LibraryAssetAvailability.Available, s));
    }

    [Fact]
    public async Task Cancellation_during_metadata_enumeration_propagates_and_disposes_the_iterator()
    {
        using var root = TestDirectory.Create();
        var paths = await CreateFilesAsync(root.Path);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var disposed = false;
        IEnumerable<LibraryAvailabilityMetadataEntry> Cancel(string directory)
        {
            try
            {
                yield return new(Path.Combine(directory, paths[0]), FileAttributes.Normal);
                stop.Cancel();
                yield return new(Path.Combine(directory, paths[1]), FileAttributes.Normal);
            }
            finally { disposed = true; }
        }
        var probe = new LocalLibraryAvailabilityProbe(Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await probe.ProbeAsync(root.Path, paths, stop.Token); });
        Assert.True(disposed);
    }

    [Fact]
    public async Task Already_cancelled_probe_never_starts_batch_enumeration()
    {
        using var root = TestDirectory.Create();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken); stop.Cancel();
        var calls = 0;
        var probe = new LocalLibraryAvailabilityProbe(_ => { calls++; throw new InvalidOperationException("Must not enumerate."); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        { await probe.ProbeAsync(root.Path, Enumerable.Repeat("file.bin", 8).ToArray(), stop.Token); });
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Hints_require_exact_case_and_do_not_merge_legally_distinct_Unicode_spellings()
    {
        using var root = TestDirectory.Create();
        var composed = "caf\u00e9.bin"; var decomposed = "cafe\u0301.bin";
        var paths = new[] { "Case.bin", composed, decomposed, "p3.bin", "p4.bin", "p5.bin", "p6.bin", "p7.bin" };
        var observed = paths.Where(p => p != decomposed).Select(p => new LibraryAvailabilityMetadataEntry(Path.Combine(root.Path, p), FileAttributes.Normal));
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, _ => observed, TestContext.Current.CancellationToken);
        Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, "Case.bin")));
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, "case.bin")));
        Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, composed)));
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, decomposed)));
    }

    [Fact]
    public void Reparse_directory_and_unknown_cached_attributes_are_never_positive_hints()
    {
        using var root = TestDirectory.Create();
        var paths = Enumerable.Range(0, 10).Select(i => $"p{i}.bin").ToArray();
        var attributes = new[] { FileAttributes.ReparsePoint, FileAttributes.Directory, (FileAttributes)(-1), FileAttributes.Device,
            (FileAttributes)(1 << 30), FileAttributes.Offline,
            FileAttributes.Normal, FileAttributes.Hidden, FileAttributes.ReadOnly, FileAttributes.Archive };
        var entries = paths.Select((p, i) => new LibraryAvailabilityMetadataEntry(Path.Combine(root.Path, p), attributes[i]));
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, _ => entries, TestContext.Current.CancellationToken);
        foreach (var p in paths.Take(6)) Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, p)));
        foreach (var p in paths.Skip(6)) Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, p)));
    }

    [Fact]
    public void Contradictory_metadata_for_one_name_remains_uncertain_instead_of_reusing_its_earlier_positive()
    {
        using var root = TestDirectory.Create();
        var paths = Enumerable.Range(0, 8).Select(i => $"p{i}.bin").ToArray();
        IEnumerable<LibraryAvailabilityMetadataEntry> Entries(string directory)
        {
            yield return new(Path.Combine(directory, paths[0]), FileAttributes.Normal);
            yield return new(Path.Combine(directory, paths[0]), FileAttributes.ReparsePoint);
            foreach (var p in paths.Skip(1)) yield return new(Path.Combine(directory, p), FileAttributes.Normal);
        }
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, Entries, TestContext.Current.CancellationToken);
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, paths[0])));
        foreach (var p in paths.Skip(1)) Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, p)));
    }

    [Fact]
    public void Directory_planning_is_bounded_and_unplanned_directories_have_no_hints()
    {
        using var root = TestDirectory.Create();
        var paths = Enumerable.Range(0, LibraryAvailabilityMetadataBatch.MaximumDirectories + 1)
            .SelectMany(d => Enumerable.Range(0, 8).Select(i => Path.Combine($"d{d:D3}", $"p{i}.bin"))).ToArray();
        var calls = 0;
        IEnumerable<LibraryAvailabilityMetadataEntry> Entries(string directory)
        { calls++; return Enumerable.Range(0, 8).Select(i => new LibraryAvailabilityMetadataEntry(Path.Combine(directory, $"p{i}.bin"), FileAttributes.Normal)); }
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, Entries, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryAvailabilityMetadataBatch.MaximumDirectories, calls);
        Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, paths[0])));
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, paths[^1])));
    }

    [Fact]
    public void Global_entry_budget_prevents_scanning_more_sparse_directories()
    {
        using var root = TestDirectory.Create();
        var directoryCount = LibraryAvailabilityMetadataBatch.MaximumEntries / LibraryAvailabilityMetadataBatch.MaximumEntriesPerDirectory;
        var paths = Enumerable.Range(0, directoryCount + 1).SelectMany(d => Enumerable.Range(0, 8)
            .Select(i => Path.Combine($"d{d:D3}", $"p{i}.bin"))).ToArray();
        var calls = 0; var yielded = 0;
        IEnumerable<LibraryAvailabilityMetadataEntry> Entries(string directory)
        {
            calls++;
            for (var i = 0; i < LibraryAvailabilityMetadataBatch.MaximumEntriesPerDirectory - 8; i++)
            { yielded++; yield return new(Path.Combine(directory, $"unrequested-{i}.bin"), FileAttributes.Normal); }
            for (var i = 0; i < 8; i++)
            { yielded++; yield return new(Path.Combine(directory, $"p{i}.bin"), FileAttributes.Normal); }
        }
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, Entries, TestContext.Current.CancellationToken);
        Assert.Equal(directoryCount, calls);
        Assert.Equal(LibraryAvailabilityMetadataBatch.MaximumEntries, yielded);
        Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, paths[0])));
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, paths[^1])));
    }

    [Fact]
    public void Retained_path_character_budget_limits_long_named_candidates()
    {
        using var root = TestDirectory.Create();
        var suffix = new string('x', 180) + ".bin";
        var paths = Enumerable.Range(0, LibraryAvailabilityMetadataBatch.MaximumDirectories).SelectMany(d => Enumerable.Range(0, 256)
            .Select(i => Path.Combine($"d{d:D3}", $"p{i:D3}-{suffix}"))).ToArray();
        var calls = 0;
        IEnumerable<LibraryAvailabilityMetadataEntry> Entries(string directory)
        {
            calls++;
            return Enumerable.Range(0, 256).Select(i => new LibraryAvailabilityMetadataEntry(Path.Combine(directory, $"p{i:D3}-{suffix}"), FileAttributes.Normal));
        }
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, Entries, TestContext.Current.CancellationToken);
        Assert.InRange(calls, 1, LibraryAvailabilityMetadataBatch.MaximumDirectories - 1);
        Assert.True(metadata.HasAvailableHint(Path.Combine(root.Path, paths[0])));
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, paths[^1])));
    }

    [Fact]
    public void Enumerated_path_characters_are_bounded_even_for_unrequested_long_names()
    {
        using var root = TestDirectory.Create();
        var directoryCount = LibraryAvailabilityMetadataBatch.MaximumEntries / LibraryAvailabilityMetadataBatch.MaximumEntriesPerDirectory + 1;
        var paths = Enumerable.Range(0, directoryCount).SelectMany(d => Enumerable.Range(0, 8)
            .Select(i => Path.Combine($"d{d:D3}", $"p{i}.bin"))).ToArray();
        var suffix = new string('x', 210);
        var yielded = 0;
        IEnumerable<LibraryAvailabilityMetadataEntry> Entries(string directory)
        {
            for (var i = 0; i < LibraryAvailabilityMetadataBatch.MaximumEntriesPerDirectory - 8; i++)
            { yielded++; yield return new(Path.Combine(directory, $"u{i:D4}-{suffix}.bin"), FileAttributes.Normal); }
            for (var i = 0; i < 8; i++)
            { yielded++; yield return new(Path.Combine(directory, $"p{i}.bin"), FileAttributes.Normal); }
        }
        var metadata = LibraryAvailabilityMetadataBatch.Create(root.Path, paths, _ => true, Entries, TestContext.Current.CancellationToken);
        Assert.InRange(yielded, 1, LibraryAvailabilityMetadataBatch.MaximumEntries - 1);
        Assert.False(metadata.HasAvailableHint(Path.Combine(root.Path, paths[^1])));
    }

    [Fact]
    public async Task Duplicated_or_invalid_candidates_do_not_trigger_a_full_listing()
    {
        using var root = TestDirectory.Create();
        await File.WriteAllTextAsync(Path.Combine(root.Path, "one.bin"), "present", TestContext.Current.CancellationToken);
        var calls = 0;
        var probe = new LocalLibraryAvailabilityProbe(_ => { calls++; throw new InvalidOperationException("No qualifying directory."); });
        var paths = Enumerable.Repeat("one.bin", 8).Concat(new[] { "../escape.bin", @"C:\escape.bin", "" }).ToArray();
        var result = await probe.ProbeAsync(root.Path, paths, TestContext.Current.CancellationToken);
        Assert.All(result.Take(8), s => Assert.Equal(LibraryAssetAvailability.Available, s));
        Assert.All(result.Skip(8), s => Assert.Equal(LibraryAssetAvailability.InvalidPath, s));
        Assert.Equal(0, calls);
    }

    private static async Task<string[]> CreateFilesAsync(string root)
    {
        var paths = Enumerable.Range(0, LibraryAvailabilityMetadataBatch.MinimumCandidatesPerDirectory).Select(i => $"p{i}.bin").ToArray();
        foreach (var path in paths) await File.WriteAllTextAsync(Path.Combine(root, path), "owned fixture", TestContext.Current.CancellationToken);
        return paths;
    }
}
