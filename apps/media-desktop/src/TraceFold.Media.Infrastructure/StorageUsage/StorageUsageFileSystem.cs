namespace TraceFold.Media.Infrastructure.StorageUsage;

internal readonly record struct StorageUsageEntry(
    FileAttributes Attributes, long? Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc)
{
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
}

// A metadata-only seam. Tests can model denied/changing entries without ACL or native effects.
internal interface IStorageUsageFileSystem
{
    StorageUsageEntry ReadEntry(string path, Action checkpoint);
    IEnumerable<string> EnumerateChildren(string directory, Action checkpoint);
}

internal sealed class StorageUsageReparseException() : IOException("storage_usage.reparse_point");

internal sealed class StorageUsageFileSystem : IStorageUsageFileSystem
{
    internal static EnumerationOptions CreateEnumerationOptions() => new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple
    };

    public StorageUsageEntry ReadEntry(string path, Action checkpoint)
    {
        RejectReparseAncestors(path, checkpoint);
        checkpoint();
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return new(attributes, null, default, default);

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path) : new FileInfo(path);
        checkpoint();
        info.Refresh();
        FileAttributes refreshed = info.Attributes;
        if ((refreshed & FileAttributes.ReparsePoint) != 0)
            return new(refreshed, null, default, default);
        // Refresh is explicit: enumeration's cached metadata is not a new observation.
        long? length = info is FileInfo file ? file.Length : null;
        return new(refreshed, length, info.LastWriteTimeUtc, info.CreationTimeUtc);
    }

    public IEnumerable<string> EnumerateChildren(string directory, Action checkpoint)
    {
        RejectReparseAncestors(directory, checkpoint);
        checkpoint();
        FileAttributes attributes = File.GetAttributes(directory);
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new StorageUsageReparseException();
        if ((attributes & FileAttributes.Directory) == 0)
            throw new IOException("storage_usage.directory_changed");

        checkpoint();
        // Never AllDirectories: the probe controls every descent and reports failed branches.
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory, "*", CreateEnumerationOptions()))
            yield return entry;
    }

    private static void RejectReparseAncestors(string path, Action checkpoint)
    {
        var parents = new Stack<string>();
        for (string? parent = Path.GetDirectoryName(path); parent is not null;
             parent = Path.GetDirectoryName(parent))
            parents.Push(parent);
        while (parents.TryPop(out string? parent))
        {
            checkpoint();
            FileAttributes attributes = File.GetAttributes(parent);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new StorageUsageReparseException();
            if ((attributes & FileAttributes.Directory) == 0)
                throw new IOException("storage_usage.ancestor_changed");
        }
    }
}
