using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.StorageUsage;
using TraceFold.Media.Infrastructure.Tests.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.StorageUsage;

public sealed class StorageUsageOwnedTests
{
    [Fact]
    public async Task Fresh_tree_sidecars_hidden_system_shared_and_nested_roles_are_read_only_logical_observations()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        // All setup is inside this selected test body. No static/constructor/discovery IO.
        string parent = Path.Combine(ComicFixtures.WorkspaceRoot(), ".cache", "tmp");
        var filesystem = new StorageUsageFileSystem();
        StorageUsageEntry parentEntry = filesystem.ReadEntry(parent, token.ThrowIfCancellationRequested);
        Assert.True(parentEntry.IsDirectory);
        Assert.False(parentEntry.IsReparsePoint);
        string root = Path.Combine(parent, "storage-usage-owned-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(root));
        Directory.CreateDirectory(root);
        string library = Path.Combine(root, "library");
        string nested = Path.Combine(library, "nested");
        string inbox = Path.Combine(root, "inbox");
        string work = Path.Combine(root, "work");
        string software = Path.Combine(root, "software");
        string databaseDirectory = Path.Combine(root, "database");
        foreach (string directory in new[] { library, nested, inbox, work, software, databaseDirectory })
            Directory.CreateDirectory(directory);

        string visible = Path.Combine(library, "visible.bin");
        string hidden = Path.Combine(library, "hidden.bin");
        string system = Path.Combine(library, "system.bin");
        string inside = Path.Combine(nested, "inside.bin");
        string package = Path.Combine(software, "package.bin");
        string database = Path.Combine(databaseDirectory, "space.db");
        // Sidecars are plain fixture files, not an opened or initialized user/SQLite database.
        (string Path, int Length)[] payloads =
        [
            (visible, 2), (hidden, 3), (system, 4), (inside, 5), (package, 6),
            (database, 11), (database + "-wal", 7), (database + "-shm", 3)
        ];
        foreach ((string path, int length) in payloads)
            await File.WriteAllBytesAsync(path, new byte[length], token);
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        File.SetAttributes(system, File.GetAttributes(system) | FileAttributes.System);
        var before = payloads.ToDictionary(item => item.Path,
            item => (Length: new FileInfo(item.Path).Length, Modified: File.GetLastWriteTimeUtc(item.Path),
                Attributes: File.GetAttributes(item.Path)));

        var targets = new FixedTargets(
        [
            DirectoryTarget(StorageUsageRole.Inbox, inbox),
            DirectoryTarget(StorageUsageRole.Library, library),
            DirectoryTarget(StorageUsageRole.Work, work),
            DirectoryTarget(StorageUsageRole.Logs, library),
            DirectoryTarget(StorageUsageRole.Software, software),
            DirectoryTarget(StorageUsageRole.Cache, nested),
            FileTarget(StorageUsageRole.Database, database),
            FileTarget(StorageUsageRole.DatabaseWal, database + "-wal"),
            FileTarget(StorageUsageRole.DatabaseShm, database + "-shm")
        ]);
        var service = new StorageUsageService(new FileSystemStorageUsageProbe(targets, new WindowsVolumeSpaceReader()),
            new(maximumFiles: 100, maximumDirectories: 100, maximumElapsed: TimeSpan.FromSeconds(20)));
        StorageUsageSnapshot snapshot = await service.RefreshAsync(token);

        Assert.Equal(StorageUsageSnapshotStatus.Complete, snapshot.Status);
        Assert.Equal(Enum.GetValues<StorageUsageRole>().Length, snapshot.Observations.Count);
        Assert.Empty(snapshot.Issues);
        Assert.All(snapshot.Observations, row => Assert.Equal(StorageUsageStatus.Complete, row.Status));
        StorageUsageObservation libraryRow = Row(snapshot, StorageUsageRole.Library);
        Assert.Equal(14, libraryRow.LogicalBytes);
        Assert.Equal(4, libraryRow.FileCount);
        Assert.Equal(2, libraryRow.DirectoryCount);
        Assert.Equal(libraryRow.TargetKey, Row(snapshot, StorageUsageRole.Logs).TargetKey);
        Assert.Equal(14, Row(snapshot, StorageUsageRole.Logs).LogicalBytes);
        Assert.Equal(5, Row(snapshot, StorageUsageRole.Cache).LogicalBytes);
        Assert.Equal(6, Row(snapshot, StorageUsageRole.Software).LogicalBytes);
        Assert.Equal(0, Row(snapshot, StorageUsageRole.Inbox).LogicalBytes);
        Assert.Equal(11, Row(snapshot, StorageUsageRole.Database).LogicalBytes);
        Assert.Equal(7, Row(snapshot, StorageUsageRole.DatabaseWal).LogicalBytes);
        Assert.Equal(3, Row(snapshot, StorageUsageRole.DatabaseShm).LogicalBytes);
        Assert.Contains(snapshot.Overlaps, pair => pair.FirstRole == StorageUsageRole.Library
            && pair.SecondRole == StorageUsageRole.Logs && pair.Kind == StorageUsageOverlapKind.SameTarget);
        Assert.Contains(snapshot.Overlaps, pair => pair.FirstRole == StorageUsageRole.Library
            && pair.SecondRole == StorageUsageRole.Cache && pair.Kind == StorageUsageOverlapKind.FirstContainsSecond);
        StorageUsageVolume volume = Assert.Single(snapshot.Volumes);
        Assert.Equal(StorageUsageStatus.Complete, volume.Status);
        Assert.True(volume.TotalBytes > 0);
        Assert.True(volume.AvailableBytes >= 0 && volume.AvailableBytes <= volume.TotalBytes);
        foreach ((string path, int _) in payloads)
        {
            Assert.Equal(before[path].Length, new FileInfo(path).Length);
            Assert.Equal(before[path].Modified, File.GetLastWriteTimeUtc(path));
            Assert.Equal(before[path].Attributes, File.GetAttributes(path));
        }
        Assert.Equal(1, targets.Calls);
        // Preserve the entire fresh tree on both success and failure. No link creation,
        // ACL mutation, W1 namespace/SID, content reads, SQLite connection or cleanup.
    }

    private static StorageUsageObservation Row(StorageUsageSnapshot snapshot, StorageUsageRole role)
        => Assert.Single(snapshot.Observations, row => row.Role == role);
    private static StorageUsageTarget DirectoryTarget(StorageUsageRole role, string path)
        => new(role, StorageUsageTargetKind.Directory, path, StorageUsageTargetState.Configured);
    private static StorageUsageTarget FileTarget(StorageUsageRole role, string path)
        => new(role, StorageUsageTargetKind.File, path, StorageUsageTargetState.Configured);

    private sealed class FixedTargets(IReadOnlyList<StorageUsageTarget> targets) : IStorageUsageTargetProvider
    {
        public int Calls;
        public Task<IReadOnlyList<StorageUsageTarget>> LoadCurrentAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++;
            return Task.FromResult(targets);
        }
    }
}
