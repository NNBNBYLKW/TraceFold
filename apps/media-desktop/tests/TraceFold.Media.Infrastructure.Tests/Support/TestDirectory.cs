namespace TraceFold.Media.Infrastructure.Tests.Support;

internal sealed class TestDirectory : IDisposable
{
    private readonly string _tempParent;
    private readonly string _leafName;

    private TestDirectory(string tempParent, string leafName)
    {
        _tempParent = tempParent;
        _leafName = leafName;
        Path = System.IO.Path.Combine(tempParent, leafName);
    }

    public string Path { get; }

    public static TestDirectory Create()
    {
        string tempParent = System.IO.Path.TrimEndingDirectorySeparator(
            System.IO.Path.GetFullPath(
                System.IO.Path.GetTempPath()));
        if (!Directory.Exists(tempParent))
        {
            throw new DirectoryNotFoundException(
                "The owned test TEMP parent does not exist.");
        }

        string leafName =
            $"tracefold-media-desktop-test-{Guid.NewGuid():N}";
        string path = System.IO.Path.Combine(tempParent, leafName);
        Directory.CreateDirectory(path);
        return new TestDirectory(tempParent, leafName);
    }

    public void Dispose()
    {
        string expected = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(_tempParent, _leafName));
        string actual = System.IO.Path.GetFullPath(Path);
        if (!StringComparer.OrdinalIgnoreCase.Equals(actual, expected)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                System.IO.Path.GetDirectoryName(actual),
                _tempParent)
            || !StringComparer.Ordinal.Equals(
                System.IO.Path.GetFileName(actual),
                _leafName)
            || !IsOwnedLeafName(_leafName))
        {
            throw new InvalidOperationException(
                "The test cleanup target no longer matches its owned TEMP leaf.");
        }

        if (!Directory.Exists(actual))
        {
            return;
        }

        var root = new DirectoryInfo(actual);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(
                "The owned test cleanup root became a reparse point.");
        }

        RequireNoReparseDescendants(root);
        Directory.Delete(actual, recursive: true);
    }

    private static bool IsOwnedLeafName(string leafName)
    {
        const string prefix = "tracefold-media-desktop-test-";
        if (!leafName.StartsWith(prefix, StringComparison.Ordinal)
            || leafName.Length != prefix.Length + 32)
        {
            return false;
        }

        return leafName.AsSpan(prefix.Length)
            .ToString()
            .All(character =>
                character is >= '0' and <= '9'
                    or >= 'a' and <= 'f');
    }

    private static void RequireNoReparseDescendants(
        DirectoryInfo root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false
        };
        while (pending.Count > 0)
        {
            DirectoryInfo current = pending.Pop();
            foreach (FileSystemInfo entry in
                     current.EnumerateFileSystemInfos("*", options))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException(
                        "The owned test tree contains a reparse point.");
                }

                if (entry is DirectoryInfo directory)
                {
                    pending.Push(directory);
                }
            }
        }
    }
}
