using System.Globalization;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Tests.Support;
using TraceFold.Media.Domain.Inbox;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.MediaTools;

/// <summary>
/// Real-process, owned-temporary integration definitions. This class is source
/// only until the runtime owner grants the exact process scope.
/// </summary>
public sealed class FfmpegAudioProbeIntegrationTests
{
    private const string InstalledRoot = "C:\\Program Files\\ffmpeg\\bin";
    private const long FfmpegBytes = 153995264;
    private const long FfprobeBytes = 153799680;
    private const int SampleRate = 44100;
    private const int MaximumOutputBytes = 512 * 1024;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SyntheticDuration = TimeSpan.FromSeconds(0.25);
    private readonly ITestOutputHelper _output;

    public FfmpegAudioProbeIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData("mp3", "libmp3lame", ".mp3", "mp3", true)]
    [InlineData("flac", "flac", ".flac", "flac", true)]
    [InlineData("wav-pcm", "pcm_s16le", ".wav", "pcm_s16le", false)]
    [InlineData("m4a-aac", "aac", ".m4a", "aac", true)]
    [InlineData("m4a-alac", "alac", ".m4a", "alac", true)]
    public async Task Synthetic_audio_uses_real_ffmpeg_probe_and_parser(
        string format,
        string encoder,
        string extension,
        string expectedCodec,
        bool expectsAlbumArtist)
    {
        using TestDirectory ownedRoot = TestDirectory.Create();
        string runTempRoot = Path.GetFullPath(Path.GetTempPath())
            .TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        Assert.StartsWith(
            runTempRoot,
            ownedRoot.Path,
            StringComparison.OrdinalIgnoreCase);
        string output = Path.Combine(
            ownedRoot.Path,
            "synthetic-" + format + extension);
        Assert.True(Path.IsPathFullyQualified(output));
        // The existing production runner inherits the test-process cwd; every
        // generated/tool path below is absolute and confined to this GUID root.
        Assert.True(Path.IsPathFullyQualified(Directory.GetCurrentDirectory()));

        var locator = new BundledMediaToolLocator(
            new MediaToolOptions(InstalledRoot));
        MediaToolLocation location = Assert.IsType<MediaToolLocation>(
            locator.TryResolve());
        Assert.Equal(
            Path.Combine(InstalledRoot, "ffmpeg.exe"),
            location.FfmpegPath);
        Assert.Equal(
            Path.Combine(InstalledRoot, "ffprobe.exe"),
            location.FfprobePath);
        Assert.Equal(FfmpegBytes, new FileInfo(location.FfmpegPath).Length);
        Assert.Equal(FfprobeBytes, new FileInfo(location.FfprobePath).Length);
        var tool = new FfmpegMediaTool(locator);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        timeout.CancelAfter(CommandTimeout);
        IReadOnlyList<string> generationArguments =
            CreateGenerationArguments(encoder, extension);
        _output.WriteLine(
            "audio-tool-scope executable={0} bytes={1} ffprobe={2} bytes={3} cwd={4} timeout={5} budget={6} ownedRoot={7} argv={8}",
            location.FfmpegPath,
            FfmpegBytes,
            location.FfprobePath,
            FfprobeBytes,
            Directory.GetCurrentDirectory(),
            CommandTimeout,
            MaximumOutputBytes,
            ownedRoot.Path,
            string.Join(' ', generationArguments));

        FfmpegResult generated = await tool.RunFfmpegAsync(
            new FfmpegRequest(
                generationArguments,
                output,
                SyntheticDuration),
            new InlineProgress(),
            timeout.Token);

        _output.WriteLine(
            "ffmpeg-result exit={0} output={1} bytes={2}",
            generated.ExitCode,
            output,
            new FileInfo(output).Length);
        Assert.Equal(0, generated.ExitCode);
        Assert.True(File.Exists(output));
        var outputFile = new FileInfo(output);
        Assert.InRange(outputFile.Length, 1, MaximumOutputBytes);
        Assert.StartsWith(
            ownedRoot.Path.TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar,
            outputFile.FullName,
            StringComparison.OrdinalIgnoreCase);

        MediaProbeResult probe = await tool.ProbeAsync(output, timeout.Token);
        _output.WriteLine(
            "ffprobe-result returned=true output={0} duration={1} audio={2} video={3}",
            output,
            probe.Duration,
            probe.HasAudio,
            probe.HasVideo);
        Assert.True(probe.HasAudio);
        Assert.False(probe.HasVideo);
        Assert.Equal(
            1,
            probe.Streams.Count(stream =>
                stream.CodecType.Equals("audio", StringComparison.OrdinalIgnoreCase)));
        Assert.InRange(
            probe.Duration.TotalSeconds,
            SyntheticDuration.TotalSeconds * 0.5,
            SyntheticDuration.TotalSeconds + 1);

        AudioTechnicalMetadata audio = Assert.IsType<AudioTechnicalMetadata>(
            probe.AudioMetadata);
        Assert.Equal(expectedCodec, audio.CodecName, ignoreCase: true);
        Assert.Equal(SampleRate, audio.SampleRate);
        Assert.Equal(1, audio.Channels);
        Assert.NotNull(audio.Duration);
        Assert.InRange(
            audio.Duration.Value.TotalSeconds,
            SyntheticDuration.TotalSeconds * 0.5,
            SyntheticDuration.TotalSeconds + 1);
        if (audio.Bitrate.HasValue)
        {
            Assert.True(audio.Bitrate > 0);
        }

        AssertTag(audio.Album, "Probe Album");
        AssertTag(audio.Artist, "Probe Artist");
        AssertTag(audio.Track, "3/12");
        AssertTag(audio.Year, "2024-05-01");
        if (extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            Assert.Null(audio.AlbumArtist);
            Assert.Null(audio.Disc);
        }
        else
        {
            AssertTag(audio.Disc, "1/2");
        }
        if (expectsAlbumArtist)
        {
            AssertTag(audio.AlbumArtist, "Probe Album Artist");
        }

        // TestDirectory.Dispose owns this exact GUID root. The production tool
        // removes its owned process tree before each call returns.
    }

    [Fact]
    public void Mp4_m4a_pair_is_claimed_before_lone_m4a_audio_grouping()
    {
        DateTimeOffset observedAt =
            DateTimeOffset.Parse("2026-10-28T10:00:00Z");
        var service = new CandidateGroupingService(
            [new DirectMediaGroupingRule(), new Mp4M4aGroupingRule()]);

        CandidateGroup[] groups = service.Group(
            [
                AudioFile("C:/owned/album/pair.mp4", observedAt),
                AudioFile("C:/owned/album/pair.m4a", observedAt),
                AudioFile("C:/owned/album/interlude.m4a", observedAt)
            ],
            observedAt)
            .OrderBy(group => group.GroupKey, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(2, groups.Length);
        CandidateGroup pair = Assert.Single(
            groups,
            group => group.RuleName == "mp4_m4a");
        Assert.Equal(MediaKind.Video, pair.MediaKind);
        Assert.Equal(CandidateDisposition.RequiresProcessing, pair.Disposition);
        Assert.Equal(2, pair.Sources.Count);

        CandidateGroup audio = Assert.Single(
            groups,
            group => group.RuleName == "direct_media");
        Assert.Equal(MediaKind.Audio, audio.MediaKind);
        Assert.Equal(CandidateDisposition.Direct, audio.Disposition);
        Assert.Single(audio.Sources);
        Assert.Equal(".m4a", audio.Sources[0].Extension);
    }

    private static IReadOnlyList<string> CreateGenerationArguments(
        string encoder,
        string extension)
    {
        var arguments = new List<string>
        {
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-threads", "1",
            "-filter_threads", "1",
            "-n",
            "-f", "lavfi",
            "-i",
            "sine=frequency=1000:sample_rate=44100:duration=0.25",
            "-ac", "1",
            "-ar", "44100",
            "-c:a", encoder,
            "-metadata", "album=Probe Album",
            "-metadata", "album_artist=Probe Album Artist",
            "-metadata", "artist=Probe Artist",
            "-metadata", "track=3/12",
            "-metadata", "disc=1/2",
            "-metadata", "date=2024-05-01"
        };
        return arguments;
    }

    private static void AssertTag(
        AudioTagMetadata? tag,
        string expectedValue)
    {
        AudioTagMetadata required = Assert.IsType<AudioTagMetadata>(tag);
        Assert.Equal(expectedValue, required.Value);
        Assert.NotEqual(AudioMetadataOrigin.Unknown, required.Origin);
    }

    private static ObservedFile AudioFile(
        string path,
        DateTimeOffset observedAt) =>
        new(
            path,
            Path.GetFileName(path),
            Path.GetExtension(path),
            new FileFingerprint(1024, observedAt),
            observedAt);

    private sealed class InlineProgress : IProgress<int>
    {
        public void Report(int value)
        {
            _ = value;
        }
    }
}
