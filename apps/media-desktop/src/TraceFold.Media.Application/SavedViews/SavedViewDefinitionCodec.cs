using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Application.SavedViews;

/// <summary>Schema 5 encodes query conditions and sort only; no asset IDs, paths or results.</summary>
public static class SavedViewDefinitionCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[] Version1Fields =
        ["searchText", "media", "authorIds", "seriesId", "tagIds",
            "missingAuthors", "missingSeries", "missingTags", "displayName",
            "sortField", "sortDirection"];
    private static readonly string[] Version2Fields =
        [.. Version1Fields, "readingProgress"];
    private static readonly string[] Version3Fields =
        [.. Version2Fields, "favoriteFilter"];
    private static readonly string[] Version4Fields = Version3Fields;
    private static readonly string[] Version5Fields =
        [.. Version4Fields, "searchScope"];

    public static string Encode(LibraryQuery query)
    {
        LibraryQuery current = Normalize(query);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("searchText", current.SearchText);
            writer.WriteString("media", current.Media.ToString());
            WriteIds(writer, "authorIds", current.AuthorIds);
            if (current.SeriesId is { } series) writer.WriteString("seriesId", series);
            else writer.WriteNull("seriesId");
            WriteIds(writer, "tagIds", current.TagIds);
            writer.WriteBoolean("missingAuthors", current.MissingAuthors);
            writer.WriteBoolean("missingSeries", current.MissingSeries);
            writer.WriteBoolean("missingTags", current.MissingTags);
            writer.WriteString("displayName", current.DisplayName.ToString());
            writer.WriteString("sortField", current.SortField.ToString());
            writer.WriteString("sortDirection", current.SortDirection.ToString());
            writer.WriteString(
                "readingProgress",
                current.ReadingProgress.ToString());
            writer.WriteString(
                "favoriteFilter",
                current.FavoriteFilter.ToString());
            writer.WriteString(
                "searchScope",
                current.SearchScope.ToString());
            writer.WriteEndObject();
        }
        if (buffer.Length > SavedViewLimits.MaximumDefinitionBytes)
            throw new SavedViewDefinitionException(SavedViewIssueCode.DefinitionTooLarge);
        return StrictUtf8.GetString(buffer.ToArray());
    }

    public static SavedViewDefinitionResult Decode(int definitionVersion, string? json)
    {
        string[] fields = definitionVersion switch
        {
            SavedViewLimits.LegacyDefinitionVersion => Version1Fields,
            SavedViewLimits.PreviousDefinitionVersion => Version2Fields,
            SavedViewLimits.FavoriteFilterDefinitionVersion => Version3Fields,
            SavedViewLimits.ReadingProgressDefinitionVersion => Version4Fields,
            SavedViewLimits.DefinitionVersion => Version5Fields,
            _ => []
        };
        if (fields.Length == 0)
            return Blocked(SavedViewDefinitionState.UnknownDefinitionVersion, SavedViewIssueCode.UnknownDefinitionVersion);
        try
        {
            if (string.IsNullOrWhiteSpace(json)) throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
            if (json.Length > SavedViewLimits.MaximumDefinitionBytes || StrictUtf8.GetByteCount(json) > SavedViewLimits.MaximumDefinitionBytes)
                throw new SavedViewDefinitionException(SavedViewIssueCode.DefinitionTooLarge);
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
                { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 8 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
                if (!fields.Contains(property.Name, StringComparer.Ordinal)
                    || !names.Add(property.Name))
                    throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
            if (names.Count != fields.Length)
                throw new SavedViewDefinitionException(
                    SavedViewIssueCode.InvalidDefinition);
            JsonElement text = root.GetProperty("searchText"), series = root.GetProperty("seriesId");
            if (text.ValueKind is not (JsonValueKind.Null or JsonValueKind.String)
                || series.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
            LibraryReadingProgressFilter readingProgress =
                definitionVersion
                    < SavedViewLimits.PreviousDefinitionVersion
                    ? LibraryReadingProgressFilter.All
                    : EnumValue<LibraryReadingProgressFilter>(
                        root.GetProperty("readingProgress"));
            if (definitionVersion
                    < SavedViewLimits.ReadingProgressDefinitionVersion
                && readingProgress
                    == LibraryReadingProgressFilter.HasSavedPosition)
            {
                throw new SavedViewDefinitionException(
                    SavedViewIssueCode.InvalidDefinition);
            }
            LibraryFavoriteFilter favoriteFilter =
                definitionVersion
                    < SavedViewLimits.FavoriteFilterDefinitionVersion
                    ? LibraryFavoriteFilter.All
                    : EnumValue<LibraryFavoriteFilter>(
                        root.GetProperty("favoriteFilter"));
            LibrarySearchScope searchScope =
                definitionVersion
                    < SavedViewLimits.DefinitionVersion
                    ? LibrarySearchScope.Names
                    : EnumValue<LibrarySearchScope>(
                        root.GetProperty("searchScope"));
            LibraryQuery query = LibraryQuery.Create(text.ValueKind == JsonValueKind.Null ? null : text.GetString(),
                EnumValue<LibraryMediaFilter>(root.GetProperty("media")), Ids(root.GetProperty("authorIds")),
                series.ValueKind == JsonValueKind.Null ? null : Id(series), Ids(root.GetProperty("tagIds")),
                Boolean(root.GetProperty("missingAuthors")), Boolean(root.GetProperty("missingSeries")), Boolean(root.GetProperty("missingTags")),
                EnumValue<LibraryDisplayNameFilter>(root.GetProperty("displayName")), EnumValue<LibrarySortField>(root.GetProperty("sortField")),
                EnumValue<LibrarySortDirection>(root.GetProperty("sortDirection")),
                LibraryLifecycleState.Active,
                readingProgress,
                favoriteFilter,
                searchScope);
            return new(SavedViewDefinitionState.Supported, query, Array.Empty<SavedViewIssue>());
        }
        catch (SavedViewDefinitionException error) { return Blocked(SavedViewDefinitionState.InvalidDefinition, error.Code); }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { return Blocked(SavedViewDefinitionState.InvalidDefinition, SavedViewIssueCode.InvalidDefinition); }
    }

    private static LibraryQuery Normalize(LibraryQuery query)
    {
        if (query is null) throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
        if (query.LifecycleState != LibraryLifecycleState.Active)
            throw new SavedViewDefinitionException(SavedViewIssueCode.ActiveOnly);
        try
        {
            if (query.SearchText is { } text)
            {
                if (text.Length > SavedViewLimits.MaximumDefinitionBytes || StrictUtf8.GetByteCount(text) > SavedViewLimits.MaximumDefinitionBytes)
                    throw new SavedViewDefinitionException(SavedViewIssueCode.DefinitionTooLarge);
            }
            return LibraryQuery.Create(query.SearchText, query.Media, Copy(query.AuthorIds), query.SeriesId,
                Copy(query.TagIds), query.MissingAuthors, query.MissingSeries, query.MissingTags,
                query.DisplayName, query.SortField, query.SortDirection,
                query.LifecycleState, query.ReadingProgress,
                query.FavoriteFilter, query.SearchScope);
        }
        catch (SavedViewDefinitionException) { throw; }
        catch (ArgumentException error) { throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition, error); }
    }

    private static Guid[] Copy(IReadOnlyList<Guid> ids)
    {
        if (ids is null) throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
        int count = ids.Count;
        if (count < 0 || count > SavedViewLimits.MaximumReferencesPerKind)
            throw new SavedViewDefinitionException(SavedViewIssueCode.DefinitionTooLarge);
        var result = new Guid[count];
        for (int index = 0; index < count; index++) result[index] = ids[index];
        return result;
    }

    private static void WriteIds(Utf8JsonWriter writer, string name, IReadOnlyList<Guid> ids)
    {
        writer.WriteStartArray(name);
        foreach (Guid id in ids) writer.WriteStringValue(id);
        writer.WriteEndArray();
    }

    private static Guid[] Ids(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > SavedViewLimits.MaximumReferencesPerKind)
            throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
        var result = new Guid[value.GetArrayLength()];
        var seen = new HashSet<Guid>();
        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            Guid id = Id(item);
            if (!seen.Add(id)) throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
            result[index++] = id;
        }
        return result;
    }

    private static Guid Id(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || !Guid.TryParseExact(value.GetString(), "D", out Guid id) || id == Guid.Empty)
            throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
        return id;
    }

    private static bool Boolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false,
        _ => throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition)
    };

    private static T EnumValue<T>(JsonElement value) where T : struct, Enum
    {
        if (value.ValueKind != JsonValueKind.String || !Enum.TryParse(value.GetString(), false, out T result)
            || !Enum.IsDefined(result) || !StringComparer.Ordinal.Equals(value.GetString(), result.ToString()))
            throw new SavedViewDefinitionException(SavedViewIssueCode.InvalidDefinition);
        return result;
    }

    private static SavedViewDefinitionResult Blocked(SavedViewDefinitionState state, string code) =>
        new(state, null, Array.AsReadOnly(new[] { new SavedViewIssue(code) }));
}

public sealed class SavedViewDefinitionException(string code, Exception? primaryFailure = null) : ArgumentException(code, primaryFailure)
{
    public string Code { get; } = code;
}
