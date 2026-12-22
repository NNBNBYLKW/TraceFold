namespace TraceFold.Media.Application.Backup;

public static class UserDataBackupOwnedPathPolicy
{
    public static string RequireNormalizedRoot(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException(
                "The backup root must be a non-empty fully qualified path.",
                parameterName);
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public static string RequireDirectChild(
        string parentDirectory,
        string childName,
        string parameterName)
    {
        string parent = RequireNormalizedRoot(parentDirectory, nameof(parentDirectory));
        if (!IsSafeLeaf(childName))
        {
            throw new ArgumentException(
                "The owned backup directory name must be one safe path segment.",
                parameterName);
        }

        string candidate = Path.GetFullPath(Path.Combine(parent, childName));
        string? candidateParent = Path.GetDirectoryName(candidate);
        if (candidateParent is null
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(candidateParent),
                parent))
        {
            throw new ArgumentException(
                "The owned backup directory must be a direct child of its parent.",
                parameterName);
        }

        return candidate;
    }

    public static string RequireContainedFile(
        string rootDirectory,
        string candidateFile,
        string parameterName)
    {
        string root = RequireNormalizedRoot(rootDirectory, nameof(rootDirectory));
        if (string.IsNullOrWhiteSpace(candidateFile)
            || !Path.IsPathFullyQualified(candidateFile))
        {
            throw new ArgumentException(
                "The backup source file must be fully qualified.",
                parameterName);
        }

        string candidate = Path.GetFullPath(candidateFile);
        string relative = Path.GetRelativePath(root, candidate);
        if (IsUnsafeRelativePath(relative))
        {
            throw new ArgumentException(
                "The backup source file must be contained by its data root.",
                parameterName);
        }

        return candidate;
    }

    public static void RequireNonOverlappingRoots(
        IEnumerable<string> roots,
        string parameterName)
    {
        string[] canonical = roots
            .Select(root => RequireNormalizedRoot(root, parameterName))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        for (int left = 0; left < canonical.Length; left++)
        {
            for (int right = left + 1; right < canonical.Length; right++)
            {
                if (Overlaps(canonical[left], canonical[right]))
                {
                    throw new ArgumentException(
                        "Backup roots must not be equal or nested.",
                        parameterName);
                }
            }
        }
    }

    public static bool IsWithin(string rootDirectory, string candidatePath)
    {
        string root = RequireNormalizedRoot(rootDirectory, nameof(rootDirectory));
        string candidate = Path.GetFullPath(candidatePath);
        return !IsUnsafeRelativePath(Path.GetRelativePath(root, candidate));
    }

    public static bool IsSafeRootKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');
    }

    public static bool IsSafeRelativePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || Path.IsPathRooted(value)
            || value.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return false;
        }

        return !IsUnsafeRelativePath(value);
    }

    private static bool IsSafeLeaf(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 180
            || value is "." or ".."
            || value.EndsWith(' ')
            || value.EndsWith('.')
            || !StringComparer.Ordinal.Equals(Path.GetFileName(value), value))
        {
            return false;
        }

        return value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && value.IndexOfAny(['/', '\\']) < 0;
    }

    private static bool Overlaps(string left, string right)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(left, right))
        {
            return true;
        }

        return IsDescendant(left, right) || IsDescendant(right, left);
    }

    private static bool IsDescendant(string parent, string candidate) =>
        !IsUnsafeRelativePath(Path.GetRelativePath(parent, candidate));

    private static bool IsUnsafeRelativePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
        {
            return true;
        }

        string normalized = relative.Replace(
            Path.AltDirectorySeparatorChar,
            Path.DirectorySeparatorChar);
        return normalized
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.None)
            .Any(segment => segment is "" or "." or "..");
    }
}
