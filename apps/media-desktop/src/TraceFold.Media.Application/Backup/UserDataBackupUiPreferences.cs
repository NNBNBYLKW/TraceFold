namespace TraceFold.Media.Application.Backup;

public static class UserDataBackupUiPreferencesStoredPath
{
    public const string RelativePath = "preferences/ui-preferences.json";
}

public static class UserDataBackupUiPreferencesState
{
    public const string Missing = "missing";
    public const string Included = "included";
    public const string Unreadable = "unreadable";
    public const string Oversized = "oversized";
}

public static class UserDataBackupUiPreferencesValidity
{
    public const string Defaults = "defaults";
    public const string Valid = "valid";
    public const string Invalid = "invalid";
    public const string Unsupported = "unsupported";
    public const string Unknown = "unknown";
}

public sealed record UserDataBackupUiPreferencesManifest(
    string RelativePath,
    string State,
    string Validity,
    long? ByteLength,
    string? Sha256,
    string? ErrorCode);
