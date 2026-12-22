using System.Globalization;
using System.Text.Json;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;

namespace TraceFold.Media.Infrastructure.MediaTools;

public static class FfprobeJsonParser
{
    public static MediaProbeResult Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            JsonElement durationElement = root
                .GetProperty("format")
                .GetProperty("duration");
            double durationSeconds = ParseSeconds(durationElement);
            if (!double.IsFinite(durationSeconds)
                || durationSeconds <= 0
                || durationSeconds > TimeSpan.MaxValue.TotalSeconds)
            {
                throw InvalidProbe();
            }

            var streams = new List<MediaStreamInfo>();
            JsonElement? firstAudioStream = null;
            if (root.TryGetProperty("streams", out JsonElement streamElements)
                && streamElements.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement stream in streamElements.EnumerateArray())
                {
                    if (!stream.TryGetProperty("codec_type", out JsonElement codec)
                        || codec.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string? codecType = codec.GetString();
                    if (string.IsNullOrWhiteSpace(codecType))
                    {
                        continue;
                    }

                    if (codecType.Equals("audio", StringComparison.OrdinalIgnoreCase)
                        && firstAudioStream is null)
                    {
                        firstAudioStream = stream;
                    }

                    TimeSpan? streamDuration = null;
                    if (stream.TryGetProperty("duration", out JsonElement value))
                    {
                        double seconds = ParseSeconds(value);
                        if (double.IsFinite(seconds)
                            && seconds > 0
                            && seconds <= TimeSpan.MaxValue.TotalSeconds)
                        {
                            streamDuration = TimeSpan.FromSeconds(seconds);
                        }
                    }

                    streams.Add(new MediaStreamInfo(
                        codecType.ToLowerInvariant(),
                        streamDuration));
                }
            }

            return new MediaProbeResult(
                TimeSpan.FromSeconds(durationSeconds),
                streams,
                ParseAudioMetadata(root, firstAudioStream));
        }
        catch (MediaToolException)
        {
            throw;
        }
        catch (Exception error) when (error is JsonException
            or KeyNotFoundException
            or InvalidOperationException
            or FormatException
            or OverflowException)
        {
            throw InvalidProbe();
        }
    }

    private static double ParseSeconds(JsonElement element)
    {
        string text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            _ => string.Empty
        };
        return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static AudioTechnicalMetadata? ParseAudioMetadata(
        JsonElement root,
        JsonElement? stream)
    {
        if (stream is not JsonElement audio)
        {
            return null;
        }

        JsonElement? streamTags =
            audio.TryGetProperty("tags", out JsonElement streamTagElement)
            && streamTagElement.ValueKind == JsonValueKind.Object
                ? streamTagElement
                : null;
        JsonElement? formatTags = null;
        JsonElement? format = null;
        if (root.TryGetProperty("format", out JsonElement formatElement)
            && formatElement.ValueKind == JsonValueKind.Object)
        {
            format = formatElement;
            if (formatElement.TryGetProperty("tags", out JsonElement formatTagElement)
                && formatTagElement.ValueKind == JsonValueKind.Object)
            {
                formatTags = formatTagElement;
            }
        }

        return new AudioTechnicalMetadata(
            ReadTag(["album"], streamTags, formatTags),
            ReadTag(["album_artist", "albumartist"], streamTags, formatTags),
            ReadTag(["artist"], streamTags, formatTags),
            ReadTag(["track"], streamTags, formatTags),
            ReadTag(["disc", "disk"], streamTags, formatTags),
            ReadTag(["date", "year"], streamTags, formatTags),
            ReadDuration(audio, "duration"),
            ReadInt64(audio, "bit_rate"),
            ReadText(audio, "codec_name"),
            ReadInt32(audio, "sample_rate"),
            ReadInt32(audio, "channels"),
            ReadTitle(streamTags, formatTags));
    }

    private static AudioTagMetadata? ReadTitle(
        JsonElement? streamTags,
        JsonElement? formatTags) =>
        ReadTitleTag(
            streamTags,
            AudioMetadataOrigin.FfprobeStreamTags)
        ?? ReadTitleTag(
            formatTags,
            AudioMetadataOrigin.FfprobeFormatTags);

    private static AudioTagMetadata? ReadTitleTag(
        JsonElement? tags,
        AudioMetadataOrigin origin)
    {
        if (tags is not JsonElement element)
        {
            return null;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!property.Name.Equals(
                    "title",
                    StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            return AudioTagMetadata.CreateTitle(
                property.Value.GetString(),
                origin);
        }

        return null;
    }

    private static AudioTagMetadata? ReadTag(
        IReadOnlyList<string> names,
        JsonElement? streamTags,
        JsonElement? formatTags)
    {
        foreach (string name in names)
        {
            if (TryReadTag(streamTags, name, AudioMetadataOrigin.FfprobeStreamTags)
                is AudioTagMetadata streamValue)
            {
                return streamValue;
            }
        }

        foreach (string name in names)
        {
            if (TryReadTag(formatTags, name, AudioMetadataOrigin.FfprobeFormatTags)
                is AudioTagMetadata formatValue)
            {
                return formatValue;
            }
        }

        return null;
    }

    private static AudioTagMetadata? TryReadTag(
        JsonElement? tags,
        string name,
        AudioMetadataOrigin origin)
    {
        if (tags is not JsonElement element)
        {
            return null;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string? value = property.Value.GetString();
            return string.IsNullOrWhiteSpace(value)
                ? null
                : new AudioTagMetadata(value, origin);
        }

        return null;
    }

    private static string? ReadText(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static int? ReadInt32(JsonElement? element, string name)
    {
        long? value = ReadInt64(element, name);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    private static long? ReadInt64(JsonElement? element, string name)
    {
        if (element is not JsonElement value
            || !value.TryGetProperty(name, out JsonElement raw))
        {
            return null;
        }

        string text = raw.ValueKind switch
        {
            JsonValueKind.String => raw.GetString() ?? string.Empty,
            JsonValueKind.Number => raw.GetRawText(),
            _ => string.Empty
        };
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long result)
            && result >= 0
                ? result
                : null;
    }

    private static TimeSpan? ReadDuration(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement raw))
        {
            return null;
        }

        string text = raw.ValueKind switch
        {
            JsonValueKind.String => raw.GetString() ?? string.Empty,
            JsonValueKind.Number => raw.GetRawText(),
            _ => string.Empty
        };
        if (!double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double seconds)
            || !double.IsFinite(seconds)
            || seconds <= 0
            || seconds > TimeSpan.MaxValue.TotalSeconds)
        {
            return null;
        }

        return TimeSpan.FromSeconds(seconds);
    }

    private static MediaToolException InvalidProbe() =>
        new("processing.probe_invalid", string.Empty, isRetryable: false);
}
