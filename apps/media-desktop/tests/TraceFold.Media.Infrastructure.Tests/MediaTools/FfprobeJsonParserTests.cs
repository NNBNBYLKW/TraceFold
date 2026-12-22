using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Infrastructure.MediaTools;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.MediaTools;

public sealed class FfprobeJsonParserTests
{
    [Fact]
    public void Probe_parser_requires_positive_duration_and_exposes_stream_types()
    {
        const string json = """
            {"streams":[{"codec_type":"VIDEO"},{"codec_type":"audio"}],
             "format":{"duration":"2.500000"}}
            """;

        MediaProbeResult result = FfprobeJsonParser.Parse(json);

        Assert.Equal(TimeSpan.FromSeconds(2.5), result.Duration);
        Assert.True(result.HasVideo);
        Assert.True(result.HasAudio);
        Assert.Equal(["video", "audio"],
            result.Streams.Select(stream => stream.CodecType));
        AudioTechnicalMetadata audio = Assert.IsType<AudioTechnicalMetadata>(
            result.AudioMetadata);
        Assert.Null(audio.Album);
        Assert.Null(audio.Artist);
        Assert.Null(audio.CodecName);
        Assert.Null(audio.Duration);
    }

    [Fact]
    public void Probe_parser_preserves_audio_tags_measurements_and_origin()
    {
        const string json = """
            {
              "streams":[
                {"codec_type":"video"},
                {"codec_type":"audio","codec_name":"alac","sample_rate":"44100",
                 "channels":2,"bit_rate":"900000","duration":"2.400000","tags":{
                   "artist":"Stream Artist","track":"3/12","disc":"1/2"}}
              ],
              "format":{"duration":"2.500000","bit_rate":"1000000","tags":{
                "album":"Album","album_artist":"Album Artist","date":"2024-05-01"}}
            }
            """;

        MediaProbeResult result = FfprobeJsonParser.Parse(json);
        AudioTechnicalMetadata audio = Assert.IsType<AudioTechnicalMetadata>(
            result.AudioMetadata);

        Assert.Equal("Album", audio.Album?.Value);
        Assert.Equal(AudioMetadataOrigin.FfprobeFormatTags, audio.Album?.Origin);
        Assert.Equal("Album Artist", audio.AlbumArtist?.Value);
        Assert.Equal("Stream Artist", audio.Artist?.Value);
        Assert.Equal(AudioMetadataOrigin.FfprobeStreamTags, audio.Artist?.Origin);
        Assert.Equal("3/12", audio.Track?.Value);
        Assert.Equal("1/2", audio.Disc?.Value);
        Assert.Equal("2024-05-01", audio.Year?.Value);
        Assert.Equal(TimeSpan.FromSeconds(2.4), audio.Duration);
        Assert.Equal(900000, audio.Bitrate);
        Assert.Equal("alac", audio.CodecName);
        Assert.Equal(44100, audio.SampleRate);
        Assert.Equal(2, audio.Channels);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    public void Probe_parser_rejects_non_positive_or_non_finite_duration(
        string duration)
    {
        string json =
            "{\"streams\":[],\"format\":{\"duration\":\""
            + duration
            + "\"}}";

        Assert.Throws<MediaToolException>(() => FfprobeJsonParser.Parse(json));
    }

    [Fact]
    public void Probe_parser_rejects_malformed_json_with_a_stable_error()
    {
        MediaToolException error = Assert.Throws<MediaToolException>(() =>
            FfprobeJsonParser.Parse("not-json"));

        Assert.Equal("processing.probe_invalid", error.ErrorCode);
    }
}
