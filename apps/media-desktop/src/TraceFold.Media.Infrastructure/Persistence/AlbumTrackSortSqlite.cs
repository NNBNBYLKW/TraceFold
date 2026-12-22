using System.Globalization;

namespace TraceFold.Media.Infrastructure.Persistence;

public static class AlbumTrackSortSqlite
{
    public const string FunctionName =
        "tracefold_album_track_ordinal";

    public static long? ParseOrdinal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
        int slash = trimmed.IndexOf('/');
        long ordinal;
        if (slash < 0)
        {
            return TryParsePositive(
                trimmed,
                out ordinal)
                    ? ordinal
                    : null;
        }

        if (trimmed[(slash + 1)..].IndexOf('/') >= 0
            || !TryParsePositive(
                trimmed[..slash],
                out ordinal)
            || !TryParsePositive(
                trimmed[(slash + 1)..],
                out _))
        {
            return null;
        }

        return ordinal;
    }

    private static bool TryParsePositive(
        ReadOnlySpan<char> value,
        out long ordinal)
    {
        ordinal = 0;
        if (value.IsEmpty)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return long.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out ordinal)
            && ordinal > 0;
    }
}
