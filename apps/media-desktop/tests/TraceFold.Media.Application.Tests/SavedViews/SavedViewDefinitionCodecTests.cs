using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.LibraryLifecycle;
using Xunit;

namespace TraceFold.Media.Application.Tests.SavedViews;

/// <summary>Memory-only definition/schema tests; no store, files, DB, Host or taxonomy writes.</summary>
public sealed class SavedViewDefinitionCodecTests
{
    [Theory]
    [InlineData(LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Removed)]
    public void Schema1_encoding_rejects_nonactive_queries_instead_of_normalizing_them_to_active(LibraryLifecycleState state)
    {
        LibraryQuery query = LibraryQuery.Default with { LifecycleState = state };
        SavedViewDefinitionException failure = Assert.Throws<SavedViewDefinitionException>(() => SavedViewDefinitionCodec.Encode(query));
        Assert.Equal(SavedViewIssueCode.ActiveOnly, failure.Code);
    }

    [Fact]
    public void Legacy_schema1_payload_decodes_with_new_filters_defaulted()
    {
        string json = LegacyJson(1);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(11, document.RootElement.EnumerateObject().Count());
        Assert.False(document.RootElement.TryGetProperty("lifecycleState", out _));
        Assert.False(document.RootElement.TryGetProperty("readingProgress", out _));
        Assert.False(document.RootElement.TryGetProperty("favoriteFilter", out _));
        SavedViewDefinitionResult decoded = SavedViewDefinitionCodec.Decode(1, json);
        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        LibraryQuery query = Assert.IsType<LibraryQuery>(decoded.Query);
        Assert.Equal(LibraryLifecycleState.Active, query.LifecycleState);
        Assert.Equal(LibraryReadingProgressFilter.All, query.ReadingProgress);
        Assert.Equal(LibraryFavoriteFilter.All, query.FavoriteFilter);
        Assert.Equal(LibrarySearchScope.Names, query.SearchScope);
    }

    [Fact]
    public void Legacy_schema2_preserves_reading_progress_and_defaults_favorites()
    {
        JsonObject root = JsonNode.Parse(LegacyJson(2))!.AsObject();
        root["readingProgress"] =
            LibraryReadingProgressFilter.InProgress.ToString();

        SavedViewDefinitionResult decoded = SavedViewDefinitionCodec.Decode(
            SavedViewLimits.PreviousDefinitionVersion,
            root.ToJsonString());

        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        LibraryQuery query = Assert.IsType<LibraryQuery>(decoded.Query);
        Assert.Equal(
            LibraryReadingProgressFilter.InProgress,
            query.ReadingProgress);
        Assert.Equal(LibraryFavoriteFilter.All, query.FavoriteFilter);
        Assert.Equal(LibraryLifecycleState.Active, query.LifecycleState);
    }

    [Fact]
    public void Current_schema5_payload_has_fourteen_fields()
    {
        string json = SavedViewDefinitionCodec.Encode(LibraryQuery.Default);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(14, document.RootElement.EnumerateObject().Count());
        Assert.True(document.RootElement.TryGetProperty(
            "readingProgress",
            out _));
        Assert.True(document.RootElement.TryGetProperty(
            "favoriteFilter",
            out _));
        Assert.True(document.RootElement.TryGetProperty(
            "searchScope",
            out _));
        Assert.Equal(
            SavedViewDefinitionState.Supported,
            SavedViewDefinitionCodec.Decode(
                SavedViewLimits.DefinitionVersion,
                json).State);
    }

    [Fact]
    public void Schema3_preserves_in_progress_and_rejects_new_resume_value()
    {
        JsonObject schema3 = JsonNode.Parse(LegacyJson(
            SavedViewLimits.FavoriteFilterDefinitionVersion))!.AsObject();
        schema3["readingProgress"] =
            LibraryReadingProgressFilter.InProgress.ToString();

        SavedViewDefinitionResult legacy =
            SavedViewDefinitionCodec.Decode(
                SavedViewLimits.FavoriteFilterDefinitionVersion,
                schema3.ToJsonString());
        Assert.Equal(SavedViewDefinitionState.Supported, legacy.State);
        Assert.Equal(
            LibraryReadingProgressFilter.InProgress,
            legacy.Query!.ReadingProgress);

        schema3["readingProgress"] =
            LibraryReadingProgressFilter.HasSavedPosition.ToString();
        SavedViewDefinitionResult unsupportedValue =
            SavedViewDefinitionCodec.Decode(
                SavedViewLimits.FavoriteFilterDefinitionVersion,
                schema3.ToJsonString());
        Assert.Equal(
            SavedViewDefinitionState.InvalidDefinition,
            unsupportedValue.State);
    }

    [Fact]
    public void Schema4_defaults_search_scope_to_names()
    {
        JsonObject schema4 = JsonNode.Parse(LegacyJson(
            SavedViewLimits.ReadingProgressDefinitionVersion))!.AsObject();
        schema4["readingProgress"] =
            LibraryReadingProgressFilter.HasSavedPosition.ToString();

        SavedViewDefinitionResult decoded =
            SavedViewDefinitionCodec.Decode(
                SavedViewLimits.ReadingProgressDefinitionVersion,
                schema4.ToJsonString());

        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        Assert.Equal(
            LibraryReadingProgressFilter.HasSavedPosition,
            decoded.Query!.ReadingProgress);
        Assert.Equal(LibrarySearchScope.Names, decoded.Query.SearchScope);
    }

    [Fact]
    public void Current_schema_round_trips_music_tag_search_scope()
    {
        LibraryQuery query = LibraryQuery.Default with
        {
            ReadingProgress =
                LibraryReadingProgressFilter.HasSavedPosition,
            SearchScope = LibrarySearchScope.NamesAndMusicTags
        };

        SavedViewDefinitionResult decoded =
            SavedViewDefinitionCodec.Decode(
                SavedViewLimits.DefinitionVersion,
                SavedViewDefinitionCodec.Encode(query));

        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        Assert.Equal(
            LibraryReadingProgressFilter.HasSavedPosition,
            decoded.Query!.ReadingProgress);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            decoded.Query.SearchScope);
    }

    [Fact]
    public void Current_schema_round_trips_album_track_sort()
    {
        LibraryQuery query = LibraryQuery.Default with
        {
            Media = LibraryMediaFilter.Audio,
            SortField = LibrarySortField.AlbumTrack,
            SortDirection = LibrarySortDirection.Descending
        };

        SavedViewDefinitionResult decoded =
            SavedViewDefinitionCodec.Decode(
                SavedViewLimits.DefinitionVersion,
                SavedViewDefinitionCodec.Encode(query));

        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        Assert.Equal(
            LibraryMediaFilter.Audio,
            decoded.Query!.Media);
        Assert.Equal(
            LibrarySortField.AlbumTrack,
            decoded.Query.SortField);
        Assert.Equal(
            LibrarySortDirection.Descending,
            decoded.Query.SortDirection);
    }

    [Fact]
    public void All_current_query_conditions_and_sort_round_trip_without_storing_result_ids()
    {
        Guid author = Guid.NewGuid(), series = Guid.NewGuid(), tag = Guid.NewGuid();
        LibraryQuery input = LibraryQuery.Create("  e\u0301 　title  ", LibraryMediaFilter.EBook, [author], series,
            [tag], false, false, false, LibraryDisplayNameFilter.Customized, LibrarySortField.ActualFilename,
            LibrarySortDirection.Ascending, searchScope: LibrarySearchScope.NamesAndMusicTags);
        SavedViewDefinitionResult decoded = SavedViewDefinitionCodec.Decode(SavedViewLimits.DefinitionVersion, SavedViewDefinitionCodec.Encode(input));
        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        LibraryQuery query = Assert.IsType<LibraryQuery>(decoded.Query);
        Assert.Equal("e\u0301 　title", query.SearchText);
        Assert.Equal(input.Media, query.Media);
        Assert.Equal(input.AuthorIds, query.AuthorIds);
        Assert.Equal(input.SeriesId, query.SeriesId);
        Assert.Equal(input.TagIds, query.TagIds);
        Assert.Equal(input.MissingAuthors, query.MissingAuthors);
        Assert.Equal(input.MissingSeries, query.MissingSeries);
        Assert.Equal(input.MissingTags, query.MissingTags);
        Assert.Equal(input.DisplayName, query.DisplayName);
        Assert.Equal(input.SortField, query.SortField);
        Assert.Equal(input.SortDirection, query.SortDirection);
        Assert.Equal(input.SearchScope, query.SearchScope);
        JsonObject root = JsonNode.Parse(SavedViewDefinitionCodec.Encode(input))!.AsObject();
        Assert.DoesNotContain("assetIds", root.Select(pair => pair.Key));
        Assert.DoesNotContain("spaceId", root.Select(pair => pair.Key));
        Assert.DoesNotContain("databasePath", root.Select(pair => pair.Key));
    }

    [Fact]
    public void Missing_filters_remain_constraints_instead_of_becoming_all()
    {
        LibraryQuery input = LibraryQuery.Create(null, LibraryMediaFilter.Audio, [], null, [], true, true, true,
            LibraryDisplayNameFilter.ActualFilename, LibrarySortField.MediaKind, LibrarySortDirection.Descending);
        LibraryQuery query = Assert.IsType<LibraryQuery>(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            SavedViewDefinitionCodec.Encode(input)).Query);
        Assert.True(query.MissingAuthors);
        Assert.True(query.MissingSeries);
        Assert.True(query.MissingTags);
        Assert.Empty(query.AuthorIds);
        Assert.Null(query.SeriesId);
        Assert.Empty(query.TagIds);
        Assert.Equal(LibraryMediaFilter.Audio, query.Media);
    }

    [Fact]
    public void Encoding_freezes_mutable_input_lists_and_uses_existing_query_distinct_semantics()
    {
        Guid original = Guid.NewGuid();
        Guid[] authors = [original, original];
        LibraryQuery input = LibraryQuery.Default with { AuthorIds = authors };
        string encoded = SavedViewDefinitionCodec.Encode(input);
        authors[0] = Guid.NewGuid();
        LibraryQuery query = Assert.IsType<LibraryQuery>(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            encoded).Query);
        Assert.Equal(original, Assert.Single(query.AuthorIds));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(99)]
    public void Unknown_version_does_not_parse_or_downgrade_payload(int version)
    {
        const string raw = "not a schema this application understands";
        SavedViewDefinitionResult result = SavedViewDefinitionCodec.Decode(version, raw);
        Assert.Equal(SavedViewDefinitionState.UnknownDefinitionVersion, result.State);
        Assert.Null(result.Query);
        Assert.Equal(SavedViewIssueCode.UnknownDefinitionVersion, Assert.Single(result.Issues).Code);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{broken")]
    public void Malformed_or_missing_fields_do_not_invent_default_filters(string raw)
    {
        SavedViewDefinitionResult result = SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            raw);
        Assert.Equal(SavedViewDefinitionState.InvalidDefinition, result.State);
        Assert.Null(result.Query);
    }

    [Theory]
    [InlineData("media", "FutureMedia")]
    [InlineData("sortField", "FutureSort")]
    [InlineData("sortDirection", "0")]
    [InlineData("displayName", "all")]
    [InlineData("searchScope", "future")]
    public void Unknown_or_noncanonical_enum_names_cannot_silently_mean_all(string property, string value)
    {
        JsonObject root = DefaultJson();
        root[property] = value;
        SavedViewDefinitionResult result = SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            root.ToJsonString());
        Assert.Equal(SavedViewDefinitionState.InvalidDefinition, result.State);
        Assert.Null(result.Query);
    }

    [Fact]
    public void Duplicate_or_unknown_json_fields_are_rejected()
    {
        string raw = SavedViewDefinitionCodec.Encode(LibraryQuery.Default);
        string duplicate = raw[..^1] + ",\"media\":\"Audio\"}";
        JsonObject unknown = DefaultJson(); unknown["futureConstraint"] = true;
        Assert.Null(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            duplicate).Query);
        Assert.Null(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            unknown.ToJsonString()).Query);
    }

    [Fact]
    public void Missing_and_selected_taxonomy_terms_are_not_accepted_together()
    {
        JsonObject root = DefaultJson();
        root["missingAuthors"] = true;
        root["authorIds"] = new JsonArray(JsonValue.Create(Guid.NewGuid().ToString("D")));
        SavedViewDefinitionResult result = SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            root.ToJsonString());
        Assert.Null(result.Query);
        Assert.Equal(SavedViewDefinitionState.InvalidDefinition, result.State);
    }

    [Fact]
    public void Empty_or_duplicate_reference_ids_are_not_dropped_to_widen_a_definition()
    {
        JsonObject empty = DefaultJson(); empty["tagIds"] = new JsonArray(JsonValue.Create(Guid.Empty.ToString("D")));
        Guid id = Guid.NewGuid();
        JsonObject duplicate = DefaultJson(); duplicate["authorIds"] = new JsonArray(JsonValue.Create(id.ToString("D")), JsonValue.Create(id.ToString("D")));
        Assert.Null(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            empty.ToJsonString()).Query);
        Assert.Null(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            duplicate.ToJsonString()).Query);
    }

    [Fact]
    public void Invalid_booleans_and_series_types_do_not_fall_back_to_defaults()
    {
        JsonObject invalidBoolean = DefaultJson(); invalidBoolean["missingTags"] = "false";
        JsonObject invalidSeries = DefaultJson(); invalidSeries["seriesId"] = 7;
        Assert.Null(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            invalidBoolean.ToJsonString()).Query);
        Assert.Null(SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            invalidSeries.ToJsonString()).Query);
    }

    [Fact]
    public void Reference_budget_is_checked_before_copying_or_enumerating_input()
    {
        var excessive = new CountOnlyIds();
        LibraryQuery input = LibraryQuery.Default with { AuthorIds = excessive };
        SavedViewDefinitionException failure = Assert.Throws<SavedViewDefinitionException>(() => SavedViewDefinitionCodec.Encode(input));
        Assert.Equal(SavedViewIssueCode.DefinitionTooLarge, failure.Code);
        Assert.False(excessive.Read);
    }

    [Fact]
    public void Oversized_payload_is_explicitly_blocked_without_partial_json_parsing()
    {
        SavedViewDefinitionResult result = SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            new string('x', SavedViewLimits.MaximumDefinitionBytes + 1));
        Assert.Equal(SavedViewIssueCode.DefinitionTooLarge, Assert.Single(result.Issues).Code);
        Assert.Null(result.Query);
    }

    [Fact]
    public void Invalid_utf16_cannot_be_reencoded_as_a_different_saved_search()
    {
        SavedViewDefinitionException failure = Assert.Throws<SavedViewDefinitionException>(() =>
            SavedViewDefinitionCodec.Encode(LibraryQuery.Default with { SearchText = "x\ud800y" }));
        Assert.Equal(SavedViewIssueCode.InvalidDefinition, failure.Code);
    }

    private static JsonObject DefaultJson() => JsonNode.Parse(SavedViewDefinitionCodec.Encode(LibraryQuery.Default))!.AsObject();

    private static string LegacyJson(int version)
    {
        JsonObject root = DefaultJson();
        if (version < SavedViewLimits.DefinitionVersion)
            root.Remove("searchScope");
        if (version < SavedViewLimits.FavoriteFilterDefinitionVersion)
            root.Remove("favoriteFilter");
        if (version < SavedViewLimits.PreviousDefinitionVersion)
            root.Remove("readingProgress");
        return root.ToJsonString();
    }

    private sealed class CountOnlyIds : IReadOnlyList<Guid>
    {
        public bool Read;
        public int Count => SavedViewLimits.MaximumReferencesPerKind + 1;
        public Guid this[int index] { get { Read = true; throw new InvalidOperationException("No copy allowed."); } }
        public IEnumerator<Guid> GetEnumerator() { Read = true; throw new InvalidOperationException("No enumeration allowed."); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
