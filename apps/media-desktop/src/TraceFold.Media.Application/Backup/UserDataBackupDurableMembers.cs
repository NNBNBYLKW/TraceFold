using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public static class UserDataBackupDurableRole
{
    public const string UiPreferences = "ui-preferences";
    public const string SpaceDescriptor = "space-descriptor";
}

public static class UserDataBackupDurableStoredPath
{
    public const string UiPreferences =
        UserDataBackupUiPreferencesStoredPath.RelativePath;
    public const string SpaceDescriptor =
        "durable/space-descriptor/space.json";
}

public static class UserDataBackupDurableRestorePath
{
    public const string UiPreferences =
        UiPreferencesContract.RelativeFileName;
    public const string SpaceDescriptor =
        SpaceDescriptorContract.RelativeFileName;
}

public sealed record UserDataBackupDurableMember(
    string Role,
    string StoredRelativePath,
    string RestoreRelativePath,
    long ByteLength,
    string Sha256);
