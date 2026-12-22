using System.Text.Json;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Infrastructure.MediaTools;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class AudioTitleFfprobeParserBoundaryTests
{
    [Fact]
    public void First_audio_stream_title_wins_case_insensitively_and_is_trimmed()
    {
        string json = Json(new
        {
            streams = new object[]
            {
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["TiTlE"] = "  Stream Lantern  "
                    }
                },
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["title"] = "Second track title"
                    }
                }
            },
            format = new
            {
                duration = "1.0",
                tags = new Dictionary<string, string>
                {
                    ["title"] = "Container title"
                }
            }
        });

        AudioTechnicalMetadata audio = ParseAudio(json);

        Assert.Equal("Stream Lantern", audio.Title?.Value);
        Assert.Equal(
            AudioMetadataOrigin.FfprobeStreamTags,
            audio.Title?.Origin);
    }

    [Theory]
    [InlineData("invalid\0title")]
    [InlineData("2049")]
    public void Invalid_stream_title_falls_back_to_valid_container_title(
        string invalidKind)
    {
        string streamTitle = invalidKind == "2049"
            ? new string('s', 2049)
            : invalidKind;
        string json = Json(new
        {
            streams = new object[]
            {
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["title"] = streamTitle
                    }
                }
            },
            format = new
            {
                duration = "1.0",
                tags = new Dictionary<string, string>
                {
                    ["title"] = " Container Lantern "
                }
            }
        });

        AudioTechnicalMetadata audio = ParseAudio(json);

        Assert.Equal("Container Lantern", audio.Title?.Value);
        Assert.Equal(
            AudioMetadataOrigin.FfprobeFormatTags,
            audio.Title?.Origin);
    }

    [Fact]
    public void Exactly_2048_utf16_units_is_accepted_and_2049_is_unknown()
    {
        string accepted = new string('A', 2048 - 2) + "\U0001F600";
        AudioTechnicalMetadata acceptedAudio = ParseAudio(Json(new
        {
            streams = new object[]
            {
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["title"] = accepted
                    }
                }
            },
            format = new { duration = "1.0" }
        }));
        AudioTechnicalMetadata rejectedAudio = ParseAudio(Json(new
        {
            streams = new object[]
            {
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["title"] = new string('B', 2049)
                    }
                }
            },
            format = new { duration = "1.0" }
        }));

        Assert.Equal(2048, acceptedAudio.Title?.Value.Length);
        Assert.Equal(accepted, acceptedAudio.Title?.Value);
        Assert.Null(rejectedAudio.Title);
    }

    [Fact]
    public void Missing_or_whitespace_title_is_unknown_without_second_track_fallback()
    {
        AudioTechnicalMetadata audio = ParseAudio(Json(new
        {
            streams = new object[]
            {
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["title"] = "   "
                    }
                },
                new
                {
                    codec_type = "audio",
                    tags = new Dictionary<string, string>
                    {
                        ["title"] = "Second track title"
                    }
                }
            },
            format = new { duration = "1.0" }
        }));

        Assert.Null(audio.Title);
    }

    [Fact]
    public void First_matching_title_property_wins_within_the_selected_tag_set()
    {
        const string json = """
            {
              "streams":[{
                "codec_type":"audio",
                "tags":{"title":"First stream title","TITLE":"Later duplicate"}
              }],
              "format":{
                "duration":"1.0",
                "tags":{"title":"Container title"}
              }
            }
            """;

        AudioTechnicalMetadata audio = ParseAudio(json);

        Assert.Equal("First stream title", audio.Title?.Value);
        Assert.Equal(
            AudioMetadataOrigin.FfprobeStreamTags,
            audio.Title?.Origin);
    }

    private static AudioTechnicalMetadata ParseAudio(string json)
    {
        MediaProbeResult result = FfprobeJsonParser.Parse(json);
        return Assert.IsType<AudioTechnicalMetadata>(
            result.AudioMetadata);
    }

    private static string Json(object value) =>
        JsonSerializer.Serialize(value);
}
