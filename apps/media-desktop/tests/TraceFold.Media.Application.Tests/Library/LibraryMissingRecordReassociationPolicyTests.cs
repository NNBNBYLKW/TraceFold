using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryMissingRecordReassociationPolicyTests
{
    [Fact]
    public void Audio_scope_matches_the_shared_grouping_extension_set()
    {
        Assert.Equal(
            [".flac", ".m4a", ".mp3", ".wav"],
            DirectMediaGroupingRule.AudioExtensions
                .OrderBy(extension => extension, StringComparer.Ordinal)
                .ToArray());
    }

    [Theory]
    [InlineData("song.wav")]
    [InlineData("song.WAV")]
    [InlineData("song.mp3")]
    [InlineData("song.MP3")]
    [InlineData("song.flac")]
    [InlineData("song.FLAC")]
    [InlineData("song.m4a")]
    [InlineData("song.M4A")]
    public void Audio_accepts_only_the_shared_extensions_case_insensitively(
        string filename)
    {
        Assert.True(
            LibraryMissingRecordReassociationPolicy.SupportsRecord(
                MediaKind.Audio,
                filename));
    }

    [Fact]
    public void Video_scope_matches_the_shared_grouping_extension_set()
    {
        Assert.Equal(
            [".mkv", ".mov", ".mp4", ".webm"],
            DirectMediaGroupingRule.VideoExtensions
                .OrderBy(extension => extension, StringComparer.Ordinal)
                .ToArray());
    }

    [Theory]
    [InlineData("clip.mp4")]
    [InlineData("clip.MP4")]
    [InlineData("clip.mov")]
    [InlineData("clip.MOV")]
    [InlineData("clip.mkv")]
    [InlineData("clip.MKV")]
    [InlineData("clip.webm")]
    [InlineData("clip.WEBM")]
    public void Video_accepts_only_the_shared_extensions_case_insensitively(
        string filename)
    {
        Assert.True(
            LibraryMissingRecordReassociationPolicy.SupportsRecord(
                MediaKind.Video,
                filename));
    }

    [Fact]
    public void Comic_scope_matches_the_shared_grouping_extension_set()
    {
        Assert.Equal(
            [".cbz"],
            DirectMediaGroupingRule.ComicExtensions
                .OrderBy(extension => extension, StringComparer.Ordinal)
                .ToArray());
    }

    [Theory]
    [InlineData("book.cbz")]
    [InlineData("book.CBZ")]
    public void Comic_accepts_only_the_shared_cbz_extension_case_insensitively(
        string filename)
    {
        Assert.True(
            LibraryMissingRecordReassociationPolicy.SupportsRecord(
                MediaKind.Comic,
                filename));
    }

    [Theory]
    [InlineData(MediaKind.Audio, "song.ogg")]
    [InlineData(MediaKind.Audio, "song.aac")]
    [InlineData(MediaKind.Audio, "song.pdf")]
    [InlineData(MediaKind.Audio, "song.png")]
    [InlineData(MediaKind.Audio, "song.wav.bak")]
    [InlineData(MediaKind.Audio, "song")]
    [InlineData(MediaKind.Image, "song.wav")]
    [InlineData(MediaKind.Video, "clip.avi")]
    [InlineData(MediaKind.Video, "clip.wmv")]
    [InlineData(MediaKind.Video, "clip.mp4.bak")]
    [InlineData(MediaKind.Video, "clip")]
    [InlineData(MediaKind.Video, "clip.wav")]
    [InlineData(MediaKind.Video, "clip.pdf")]
    [InlineData(MediaKind.Audio, "clip.mp4")]
    [InlineData(MediaKind.Comic, "book.cbr")]
    [InlineData(MediaKind.Comic, "book.zip")]
    [InlineData(MediaKind.Comic, "book.cbz.bak")]
    [InlineData(MediaKind.Image, "book.cbz")]
    [InlineData(MediaKind.EBook, "book.wav")]
    [InlineData(MediaKind.Software, "setup.exe")]
    public void Unsupported_audio_and_existing_media_kind_boundaries_remain_closed(
        MediaKind mediaKind,
        string filename)
    {
        Assert.False(
            LibraryMissingRecordReassociationPolicy.SupportsRecord(
                mediaKind,
                filename));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_actual_filename_is_unsupported(string? filename)
    {
        Assert.False(
            LibraryMissingRecordReassociationPolicy.SupportsRecord(
                MediaKind.Audio,
                filename));
    }

    [Theory]
    [InlineData(MediaKind.Image, "photo.png")]
    [InlineData(MediaKind.Image, "photo.HEIC")]
    [InlineData(MediaKind.EBook, "book.PDF")]
    [InlineData(MediaKind.EBook, "book.epub")]
    public void Existing_static_image_and_ebook_scope_remains_supported(
        MediaKind mediaKind,
        string filename)
    {
        Assert.True(
            LibraryMissingRecordReassociationPolicy.SupportsRecord(
                mediaKind,
                filename));
    }
}
