using System.Text;

namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// V1 fixes all managed paths relative to an explicitly supplied dataRoot.
/// The descriptor is the sole identity/format/layout authority. These paths do
/// not change the legacy app's paths and do not authorize creating any files.
/// </summary>
public static class SpaceDescriptorContract
{
    public const string RelativeFileName = "space.json";
    public const int SchemaVersion = 1;
    public const int WriterProtocolVersion = 1;
    public const string LayoutKind = "managed-v1";
    public const int MaximumByteLength = 16 * 1024;
    public const string DatabaseDirectory = "database";
    public const string DatabaseRelativePath = "database/space.db";
    public const string LibraryDirectory = "library";
    public const string InboxDirectory = "inbox";
    public const string WorkDirectory = "work";
    public const string SoftwareDirectory = "software";
    public const string CacheDirectory = "cache";
    public const string LogsDirectory = "logs";

    internal static string RequireSha256(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("space.descriptor_hash", nameof(value));
        }

        return value.ToUpperInvariant();
    }
}

public sealed record SpaceDescriptor
{
    public SpaceDescriptor(SpaceId spaceId, string displayName)
    {
        if (!spaceId.IsAssigned)
        {
            throw new ArgumentException("space.id_empty", nameof(spaceId));
        }

        ArgumentNullException.ThrowIfNull(displayName);
        if (string.IsNullOrWhiteSpace(displayName)
            || displayName.Length > 128
            || displayName != displayName.Trim()
            || displayName.Any(char.IsControl))
        {
            throw new ArgumentException("space.display_name", nameof(displayName));
        }

        _ = new UTF8Encoding(false, true).GetByteCount(displayName);

        SpaceId = spaceId;
        DisplayName = displayName;
    }

    public int SchemaVersion => SpaceDescriptorContract.SchemaVersion;
    public int WriterProtocolVersion => SpaceDescriptorContract.WriterProtocolVersion;
    public SpaceId SpaceId { get; }
    public string DisplayName { get; }
    public string LayoutKind => SpaceDescriptorContract.LayoutKind;
}
