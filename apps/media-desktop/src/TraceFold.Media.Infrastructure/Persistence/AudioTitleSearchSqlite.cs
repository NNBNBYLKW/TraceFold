using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Infrastructure.Persistence;

public static class AudioTitleSearchSqlite
{
    public const string FunctionName =
        "tracefold_audio_title_is_searchable";

    public static long? IsSearchable(string? value) =>
        AudioTagMetadata.IsValidTitleValue(value)
            ? 1
            : 0;
}
