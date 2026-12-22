namespace TraceFold.Media.Application.Intake;

public sealed class DirectMediaGroupingRule : IInboxGroupingRule
{
    public static readonly IReadOnlySet<string> ImageExtensions =
        new HashSet<string>(
            [".jpg", ".jpeg", ".png", ".webp", ".gif"],
            StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> VideoExtensions =
        new HashSet<string>(
            [".mp4", ".mov", ".mkv", ".webm"],
            StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> ComicExtensions =
        new HashSet<string>(
            [".cbz"],
            StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> AudioExtensions =
        new HashSet<string>(
            [".mp3", ".flac", ".wav", ".m4a"],
            StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> EBookExtensions =
        new HashSet<string>(
            [".pdf", ".epub"],
            StringComparer.OrdinalIgnoreCase);

    public string Name => "direct_media";

    public int Priority => 0;

    public IReadOnlySet<string> ObservedExtensions { get; } =
        new HashSet<string>(
            ImageExtensions
                .Concat(VideoExtensions)
                .Concat(ComicExtensions)
                .Concat(AudioExtensions)
                .Concat(EBookExtensions),
            StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CandidateGroup> Group(
        IReadOnlyList<ObservedFile> files,
        DateTimeOffset observedAtUtc) => files
        .Where(file => ObservedExtensions.Contains(file.Extension))
        .OrderBy(file => file.Filename, StringComparer.OrdinalIgnoreCase)
        .Select(file => new CandidateGroup(
            Name,
            file.FullPath.ToUpperInvariant(),
            TryClassifyExtension(file.Extension)
                ?? throw new InvalidOperationException(
                    "An observed direct-media extension has no media kind."),
            CandidateDisposition.Direct,
            [file],
            null))
        .ToArray();

    internal static MediaKind? TryClassifyExtension(string extension)
    {
        if (ImageExtensions.Contains(extension))
            return MediaKind.Image;
        if (VideoExtensions.Contains(extension))
            return MediaKind.Video;
        if (ComicExtensions.Contains(extension))
            return MediaKind.Comic;
        if (AudioExtensions.Contains(extension))
            return MediaKind.Audio;
        if (EBookExtensions.Contains(extension))
            return MediaKind.EBook;
        return null;
    }
}
