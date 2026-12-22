using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed record LibraryFilterChipViewModel(
    string Key,
    string Label,
    Action Remove);

public sealed partial class LibraryFilterViewModel : ObservableObject
{
    private readonly IUiStringProvider _strings;

    public LibraryFilterViewModel(
        ITaxonomySearchService taxonomy,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
        Authors = new ExistingTaxonomyFilterViewModel(taxonomy, TaxonomyKind.Author);
        Series = new ExistingTaxonomyFilterViewModel(taxonomy, TaxonomyKind.Series);
        Tags = new ExistingTaxonomyFilterViewModel(taxonomy, TaxonomyKind.Tag);
        Authors.SelectionChanged += OnAuthorsChanged;
        Series.SelectionChanged += OnSeriesChanged;
        Tags.SelectionChanged += OnTagsChanged;
        SynchronizeDraftFromApplied();
    }

    public ExistingTaxonomyFilterViewModel Authors { get; }

    public ExistingTaxonomyFilterViewModel Series { get; }

    public ExistingTaxonomyFilterViewModel Tags { get; }

    public LibraryQuery AppliedQuery { get; private set; } = LibraryQuery.Default;

    public ObservableCollection<LibraryFilterChipViewModel> ActiveChips { get; } = [];

    public int ActiveFilterCount => ActiveChips.Count;

    [ObservableProperty]
    public partial LibraryMediaFilter Media { get; set; }

    [ObservableProperty]
    public partial bool MissingAuthors { get; set; }

    [ObservableProperty]
    public partial bool MissingSeries { get; set; }

    [ObservableProperty]
    public partial bool MissingTags { get; set; }

    [ObservableProperty]
    public partial LibraryDisplayNameFilter DisplayName { get; set; }

    [ObservableProperty]
    public partial LibraryLifecycleState LifecycleState { get; set; }

    [ObservableProperty]
    public partial LibraryReadingProgressFilter ReadingProgress { get; set; }

    [ObservableProperty]
    public partial LibraryFavoriteFilter FavoriteFilter { get; set; }

    [ObservableProperty]
    public partial LibrarySearchScope SearchScope { get; set; }

    public bool OnlyFavorites
    {
        get => FavoriteFilter == LibraryFavoriteFilter.OnlyFavorites;
        set => FavoriteFilter = value
            ? LibraryFavoriteFilter.OnlyFavorites
            : LibraryFavoriteFilter.All;
    }

    public event EventHandler? AppliedQueryChanged;

    public void BeginEdit() => SynchronizeDraftFromApplied();

    public void CancelDraft() => SynchronizeDraftFromApplied();

    public LibraryQuery BuildDraftQuery()
    {
        return LibraryQuery.Create(
            AppliedQuery.SearchText,
            Media,
            Authors.SelectedTerms.Select(term => term.Id).ToArray(),
            Series.SelectedTerms.FirstOrDefault()?.Id,
            Tags.SelectedTerms.Select(term => term.Id).ToArray(),
            MissingAuthors,
            MissingSeries,
            MissingTags,
            DisplayName,
            AppliedQuery.SortField,
            AppliedQuery.SortDirection,
            LifecycleState,
            ReadingProgress,
            FavoriteFilter,
            SearchScope);
    }

    public LibraryQuery ApplyDraft()
    {
        LibraryQuery query = BuildDraftQuery();
        SetAppliedQuery(query, synchronizeDraft: false);
        return query;
    }

    public void SetAppliedQuery(LibraryQuery query) =>
        SetAppliedQuery(query, synchronizeDraft: true);

    public void SetAppliedQuery(
        LibraryQuery query,
        TaxonomyTermDto? verifiedTerm) =>
        SetAppliedQuery(
            query,
            synchronizeDraft: true,
            verifiedTerm);

    public LibraryQuery BuildSearchQuery(
        string? searchText,
        LibrarySearchScope? searchScope = null)
    {
        LibraryQuery current = AppliedQuery;
        return LibraryQuery.Create(
            searchText,
            current.Media,
            current.AuthorIds,
            current.SeriesId,
            current.TagIds,
            current.MissingAuthors,
            current.MissingSeries,
            current.MissingTags,
            current.DisplayName,
            current.SortField,
            current.SortDirection,
            current.LifecycleState,
            current.ReadingProgress,
            current.FavoriteFilter,
            searchScope ?? current.SearchScope);
    }

    public LibraryQuery UpdateSearch(string? searchText)
    {
        LibraryQuery query = BuildSearchQuery(searchText);
        SetAppliedQuery(query);
        return query;
    }

    public LibraryQuery UpdateSort(
        LibrarySortField field,
        LibrarySortDirection direction)
    {
        LibraryQuery current = AppliedQuery;
        LibraryQuery query = LibraryQuery.Create(
            current.SearchText,
            current.Media,
            current.AuthorIds,
            current.SeriesId,
            current.TagIds,
            current.MissingAuthors,
            current.MissingSeries,
            current.MissingTags,
            current.DisplayName,
            field,
            direction,
            current.LifecycleState,
            current.ReadingProgress,
            current.FavoriteFilter,
            current.SearchScope);
        SetAppliedQuery(query);
        return query;
    }

    public LibraryQuery BuildQueryWithoutChip(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        LibraryQuery current = AppliedQuery;
        return key switch
        {
            "media" => current with
            {
                Media = LibraryMediaFilter.All
            },
            "lifecycle" => current with
            {
                LifecycleState = LibraryLifecycleState.Active
            },
            "reading-progress" => current with
            {
                ReadingProgress = LibraryReadingProgressFilter.All
            },
            "favorites" => current with
            {
                FavoriteFilter = LibraryFavoriteFilter.All
            },
            "search-scope" => current with
            {
                SearchScope = LibrarySearchScope.Names
            },
            "missing-authors" => current with
            {
                MissingAuthors = false
            },
            "missing-series" => current with
            {
                MissingSeries = false
            },
            "missing-tags" => current with
            {
                MissingTags = false
            },
            "display-name" => current with
            {
                DisplayName = LibraryDisplayNameFilter.All
            },
            _ when TryReadId(key, "author:", out Guid authorId) =>
                current with
                {
                    AuthorIds = current.AuthorIds
                        .Where(id => id != authorId)
                        .ToArray()
                },
            _ when TryReadId(key, "series:", out Guid seriesId) =>
                seriesId == current.SeriesId
                    ? current with { SeriesId = null }
                    : current,
            _ when TryReadId(key, "tag:", out Guid tagId) =>
                current with
                {
                    TagIds = current.TagIds
                        .Where(id => id != tagId)
                        .ToArray()
                },
            _ => throw new ArgumentOutOfRangeException(
                nameof(key),
                key,
                null)
        };
    }

    public LibraryQuery BuildClearedQuery()
    {
        LibraryQuery current = AppliedQuery;
        return LibraryQuery.Create(
            current.SearchText,
            LibraryMediaFilter.All,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            current.SortField,
            current.SortDirection,
            LibraryLifecycleState.Active,
            LibraryReadingProgressFilter.All,
            LibraryFavoriteFilter.All,
            LibrarySearchScope.Names);
    }

    public LibraryQuery BuildEmptyResultsResetQuery()
        => BuildClearedQuery() with { SearchText = null };

    public void RemoveChip(string key)
    {
        SetAppliedQuery(BuildQueryWithoutChip(key));
    }

    public void ClearAll()
    {
        SetAppliedQuery(BuildClearedQuery());
    }

    partial void OnMissingAuthorsChanged(bool value)
    {
        if (value)
        {
            Authors.Clear();
        }
    }

    partial void OnMissingSeriesChanged(bool value)
    {
        if (value)
        {
            Series.Clear();
        }
    }

    partial void OnMissingTagsChanged(bool value)
    {
        if (value)
        {
            Tags.Clear();
        }
    }

    partial void OnFavoriteFilterChanged(
        LibraryFavoriteFilter value)
    {
        _ = value;
        OnPropertyChanged(nameof(OnlyFavorites));
    }

    private void SetAppliedQuery(
        LibraryQuery query,
        bool synchronizeDraft,
        TaxonomyTermDto? verifiedTerm = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        AppliedQuery = query;
        if (synchronizeDraft)
        {
            SynchronizeDraftFromApplied(verifiedTerm);
        }

        RebuildChips();
        OnPropertyChanged(nameof(AppliedQuery));
        AppliedQueryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SynchronizeDraftFromApplied(
        TaxonomyTermDto? verifiedTerm = null)
    {
        LibraryQuery query = AppliedQuery;
        Media = query.Media;
        MissingAuthors = false;
        MissingSeries = false;
        MissingTags = false;
        DisplayName = query.DisplayName;
        LifecycleState = query.LifecycleState;
        ReadingProgress = query.ReadingProgress;
        FavoriteFilter = query.FavoriteFilter;
        SearchScope = query.SearchScope;
        Authors.SetSelectedTerms(ResolveTerms(
            Authors,
            query.AuthorIds,
            verifiedTerm));
        Series.SetSelectedTerms(ResolveTerms(
            Series,
            query.SeriesId.HasValue ? [query.SeriesId.Value] : [],
            verifiedTerm));
        Tags.SetSelectedTerms(ResolveTerms(
            Tags,
            query.TagIds,
            verifiedTerm));
        MissingAuthors = query.MissingAuthors;
        MissingSeries = query.MissingSeries;
        MissingTags = query.MissingTags;
    }

    private void RebuildChips()
    {
        ActiveChips.Clear();
        if (AppliedQuery.LifecycleState != LibraryLifecycleState.Active)
        {
            AddChip(
                "lifecycle",
                string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibraryFilterLifecycleFormat),
                    _strings.Get(AppliedQuery.LifecycleState switch
                    {
                        LibraryLifecycleState.Archived =>
                            UiTextKey.LibraryLifecycleArchived,
                        LibraryLifecycleState.Removed =>
                            UiTextKey.LibraryLifecycleRemoved,
                        _ => UiTextKey.LibraryLifecycleUnknown
                    })));
        }

        if (AppliedQuery.Media != LibraryMediaFilter.All)
        {
            AddChip(
                "media",
                string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibraryFilterMediaFormat),
                    _strings.Get(AppliedQuery.Media switch
                    {
                        LibraryMediaFilter.Image =>
                            UiTextKey.LibraryMediaKindImage,
                        LibraryMediaFilter.Video =>
                            UiTextKey.LibraryMediaKindVideo,
                        LibraryMediaFilter.Comic =>
                            UiTextKey.LibraryMediaKindComic,
                        LibraryMediaFilter.Audio =>
                            UiTextKey.LibraryMediaKindAudio,
                        LibraryMediaFilter.Software =>
                            UiTextKey.LibraryMediaKindSoftware,
                        LibraryMediaFilter.EBook =>
                            UiTextKey.LibraryMediaKindEBook,
                        _ => UiTextKey.LibraryMediaKindUnknown
                    })));
        }

        if (AppliedQuery.ReadingProgress.IsResumeFilter())
        {
            AddChip(
                "reading-progress",
                _strings.Get(
                    AppliedQuery.ReadingProgress
                        == LibraryReadingProgressFilter.InProgress
                        ? UiTextKey.LibraryFilterReadingProgressInProgress
                        : UiTextKey.LibraryFilterReadingProgressHasSavedPosition));
        }

        if (AppliedQuery.FavoriteFilter
            == LibraryFavoriteFilter.OnlyFavorites)
        {
            AddChip(
                "favorites",
                _strings.Get(UiTextKey.LibraryFilterFavoritesOnly));
        }

        if (AppliedQuery.SearchScope
            == LibrarySearchScope.NamesAndMusicTags)
        {
            AddChip(
                "search-scope",
                _strings.Get(UiTextKey.LibraryFilterSearchScopeMusicTags));
        }

        AddTermChips(
            "author:",
            _strings.Get(UiTextKey.LibraryFilterAuthorFormat),
            Authors,
            AppliedQuery.AuthorIds);
        AddTermChips(
            "series:",
            _strings.Get(UiTextKey.LibraryFilterSeriesFormat),
            Series,
            AppliedQuery.SeriesId.HasValue ? [AppliedQuery.SeriesId.Value] : []);
        AddTermChips(
            "tag:",
            _strings.Get(UiTextKey.LibraryFilterTagFormat),
            Tags,
            AppliedQuery.TagIds);
        if (AppliedQuery.MissingAuthors)
        {
            AddChip(
                "missing-authors",
                _strings.Get(UiTextKey.LibraryFilterMissingAuthors));
        }

        if (AppliedQuery.MissingSeries)
        {
            AddChip(
                "missing-series",
                _strings.Get(UiTextKey.LibraryFilterMissingSeries));
        }

        if (AppliedQuery.MissingTags)
        {
            AddChip(
                "missing-tags",
                _strings.Get(UiTextKey.LibraryFilterMissingTags));
        }

        if (AppliedQuery.DisplayName != LibraryDisplayNameFilter.All)
        {
            AddChip(
                "display-name",
                AppliedQuery.DisplayName == LibraryDisplayNameFilter.Customized
                    ? _strings.Get(
                        UiTextKey.LibraryFilterDisplayNameCustomized)
                    : _strings.Get(
                        UiTextKey.LibraryFilterDisplayNameActual));
        }

        OnPropertyChanged(nameof(ActiveFilterCount));
    }

    private void AddTermChips(
        string keyPrefix,
        string labelPrefix,
        ExistingTaxonomyFilterViewModel filter,
        IReadOnlyList<Guid> ids)
    {
        Dictionary<Guid, TaxonomyTermDto> terms = filter.SelectedTerms
            .Concat(filter.Suggestions)
            .DistinctBy(term => term.Id)
            .ToDictionary(term => term.Id);
        foreach (Guid id in ids)
        {
            string label = terms.TryGetValue(id, out TaxonomyTermDto? term)
                ? term.DisplayName
                : id.ToString("D");
            AddChip(
                $"{keyPrefix}{id:N}",
                string.Format(CultureInfo.CurrentCulture, labelPrefix, label));
        }
    }

    private void AddChip(string key, string label)
    {
        string captured = key;
        ActiveChips.Add(new LibraryFilterChipViewModel(
            key,
            label,
            () => RemoveChip(captured)));
    }

    private static IReadOnlyList<TaxonomyTermDto> ResolveTerms(
        ExistingTaxonomyFilterViewModel filter,
        IReadOnlyList<Guid> ids,
        TaxonomyTermDto? verifiedTerm = null)
    {
        Dictionary<Guid, TaxonomyTermDto> known = filter.SelectedTerms
            .Concat(filter.Suggestions)
            .DistinctBy(term => term.Id)
            .ToDictionary(term => term.Id);
        if (verifiedTerm is not null
            && verifiedTerm.Kind == filter.Kind
            && verifiedTerm.Id != Guid.Empty)
        {
            known[verifiedTerm.Id] = verifiedTerm;
        }
        return ids.Select(id => known.TryGetValue(id, out TaxonomyTermDto? term)
            ? term
            : new TaxonomyTermDto(
                id,
                filter.Kind,
                id.ToString("D"),
                id.ToString("N").ToUpperInvariant(),
                0))
            .ToArray();
    }

    private static void RemoveById(
        ExistingTaxonomyFilterViewModel filter,
        Guid id)
    {
        TaxonomyTermDto? term = filter.SelectedTerms.FirstOrDefault(
            candidate => candidate.Id == id);
        if (term is not null)
        {
            filter.Remove(term);
        }
    }

    private static bool TryReadId(
        string key,
        string prefix,
        out Guid id)
    {
        id = Guid.Empty;
        return key.StartsWith(prefix, StringComparison.Ordinal)
            && Guid.TryParseExact(key[prefix.Length..], "N", out id);
    }

    private void OnAuthorsChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        if (Authors.SelectedTerms.Count > 0)
        {
            MissingAuthors = false;
        }
    }

    private void OnSeriesChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        if (Series.SelectedTerms.Count > 0)
        {
            MissingSeries = false;
        }
    }

    private void OnTagsChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        if (Tags.SelectedTerms.Count > 0)
        {
            MissingTags = false;
        }
    }
}
