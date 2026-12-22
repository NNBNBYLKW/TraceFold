namespace TraceFold.Media.Application.Backup;

public sealed record UserDataBackupOriginalSelection(
    string RootKey,
    string RelativePath,
    string? Version,
    long ExpectedByteLength,
    string ExpectedSha256);

public sealed record UserDataBackupOriginalIssue(
    string RootKey,
    string RelativePath,
    string Code,
    string Details);

public sealed record UserDataBackupOriginalCollection(
    UserDataBackupOriginalMember[] Members,
    UserDataBackupOriginalIssue[] Issues)
{
    public bool Complete => Issues.Length == 0;

    public string Completeness => Complete
        ? UserDataBackupCompleteness.CompleteWithOriginals
        : UserDataBackupCompleteness.PartialWithOriginals;
}

public static class UserDataBackupOriginalSelectionPolicy
{
    public static void Validate(
        IReadOnlyList<UserDataBackupOriginalSelection> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);
        if (selections.Count == 0)
        {
            throw new UserDataBackupException(
                "backup.originals_selection_empty",
                "An originals request must select at least one member.");
        }

        var identities = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (UserDataBackupOriginalSelection selection in selections)
        {
            if (selection is null
                || !UserDataBackupOwnedPathPolicy.IsSafeRootKey(
                    selection.RootKey)
                || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(
                    selection.RelativePath)
                || selection.ExpectedByteLength < 0
                || !IsSha256(selection.ExpectedSha256))
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_invalid");
            }

            string identity =
                $"{selection.RootKey}\u001f{NormalizeRelativePath(selection.RelativePath)}";
            if (!identities.Add(identity))
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_duplicate");
            }
        }
    }

    public static string BuildStoredRelativePath(
        string rootKey,
        string relativePath)
    {
        if (!UserDataBackupOwnedPathPolicy.IsSafeRootKey(rootKey)
            || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(relativePath))
        {
            throw new UserDataBackupException(
                "backup.originals_selection_invalid");
        }

        string result = $"originals/{rootKey}/{NormalizeRelativePath(relativePath)}";
        if (!UserDataBackupOwnedPathPolicy.IsSafeRelativePath(result))
        {
            throw new UserDataBackupException(
                "backup.originals_destination_invalid");
        }

        return result;
    }

    public static string NormalizeRelativePath(string relativePath) =>
        relativePath.Replace('\\', '/');

    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
