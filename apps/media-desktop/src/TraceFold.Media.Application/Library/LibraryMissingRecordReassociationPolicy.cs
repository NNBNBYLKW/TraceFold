using TraceFold.Media.Application.Intake;

namespace TraceFold.Media.Application.Library;

/// <summary>
/// Shared supported-record scope for one-file missing-record reassociation.
/// Content comparison remains independent; comparison and commit use this same
/// policy to decide whether a matching file may be proposed or committed.
/// </summary>
public static class LibraryMissingRecordReassociationPolicy
{
    public static bool SupportsRecord(
        MediaKind mediaKind,
        string? actualFilename)
    {
        if (string.IsNullOrWhiteSpace(actualFilename))
        {
            return false;
        }

        string extension;
        try
        {
            extension = Path.GetExtension(actualFilename);
        }
        catch (Exception error) when (error is
            ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }

        return mediaKind switch
        {
            MediaKind.Image => IsStaticImageExtension(extension),
            MediaKind.Comic =>
                DirectMediaGroupingRule.ComicExtensions.Contains(extension),
            MediaKind.Audio =>
                DirectMediaGroupingRule.AudioExtensions.Contains(extension),
            MediaKind.Video =>
                DirectMediaGroupingRule.VideoExtensions.Contains(extension),
            MediaKind.EBook => IsEBookExtension(extension),
            _ => false
        };
    }

    private static bool IsStaticImageExtension(string extension) =>
        extension.ToLowerInvariant() is
            ".png"
            or ".jpg"
            or ".jpeg"
            or ".gif"
            or ".webp"
            or ".bmp"
            or ".tif"
            or ".tiff"
            or ".avif"
            or ".heic"
            or ".heif";

    private static bool IsEBookExtension(string extension) =>
        extension.ToLowerInvariant() is ".pdf" or ".epub";
}
