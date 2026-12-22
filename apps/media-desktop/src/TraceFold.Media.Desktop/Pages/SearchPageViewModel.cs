using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Desktop.Pages;

public sealed record SearchResultRowViewModel(
    UnifiedSearchItem Item,
    string Title,
    string ActualNameText,
    string Detail,
    string ActionText,
    string AccessibleName,
    string MusicTitleText = "",
    string RelatedFilesActionText = "",
    string RelatedFilesAccessibleName = "",
    bool CanOpenRelatedFiles = false)
{
    internal long PublicationGeneration { get; init; }
    internal long HostBindingGeneration { get; init; }

    public Visibility ActualNameVisibility =>
        string.IsNullOrWhiteSpace(ActualNameText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility MusicTitleVisibility =>
        string.IsNullOrWhiteSpace(MusicTitleText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility RelatedFilesVisibility =>
        CanOpenRelatedFiles
        && !string.IsNullOrWhiteSpace(RelatedFilesActionText)
        && !string.IsNullOrWhiteSpace(RelatedFilesAccessibleName)
            ? Visibility.Visible
            : Visibility.Collapsed;
}

public sealed record SearchGroupViewModel(
    UnifiedSearchGroupKind Kind,
    string QueryText,
    LibrarySearchScope LibrarySearchScope,
    UnifiedSearchGroupStatus Status,
    string Title,
    string Description,
    IReadOnlyList<SearchResultRowViewModel> Items,
    string StatusText,
    string MoreText,
    bool? HasMore,
    string? ErrorCode)
{
    internal long PublicationGeneration { get; init; }
    internal long HostBindingGeneration { get; init; }

    public Visibility GroupVisibility =>
        Status == UnifiedSearchGroupStatus.NotRequested
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility StatusVisibility =>
        string.IsNullOrEmpty(StatusText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility ItemsVisibility =>
        Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility MoreVisibility =>
        string.IsNullOrEmpty(MoreText)
            ? Visibility.Collapsed
            : Visibility.Visible;
}

public sealed partial class SearchPageViewModel : ObservableObject
{
    private readonly IUnifiedSearchService _search;
    private readonly ISearchNavigationAdapter _navigation;
    private readonly IUiStringProvider _strings;
    private readonly ShellViewModel? _shell;
    private readonly object _operationSync = new();
    private CancellationTokenSource? _activeOperation;
    private long _operationGeneration;
    private long _publishedResultGeneration;
    private UnifiedSearchRequest? _retryRequest;
    private long? _submittedHostGeneration;
    private bool _submissionPending;

    public SearchPageViewModel(
        IUnifiedSearchService search,
        ISearchNavigationAdapter navigation,
        IUiStringProvider strings,
        ShellViewModel? shell = null)
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _navigation = navigation
            ?? throw new ArgumentNullException(nameof(navigation));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _shell = shell;
        StatusMessage = _strings.Get(UiTextKey.SearchPrompt);
    }

    public ObservableCollection<SearchGroupViewModel> Groups { get; } = [];

    [ObservableProperty]
    public partial string QueryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeMusicTags { get; set; }

    [ObservableProperty]
    public partial string SubmittedQueryText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SubmittedLibrarySearchScopeText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial bool HasSearched { get; private set; }

    public bool CanSubmit =>
        !IsBusy && !string.IsNullOrWhiteSpace(QueryText);

    public bool IsSearchInProgress => _submissionPending || IsBusy;

    public Visibility RetryVisibility => _retryRequest is null
        ? Visibility.Collapsed
        : Visibility.Visible;

    public bool CanRetry => _retryRequest is not null
        && !IsSearchInProgress
        && TryGetCurrentHostBinding(out long currentHost)
        && currentHost == _submittedHostGeneration;

    internal UnifiedSearchRequest? RetryRequest => CanRetry ? _retryRequest : null;

    internal void SetSubmissionPending(bool pending)
    {
        if (_submissionPending == pending)
            return;

        _submissionPending = pending;
        NotifySearchAvailability();
    }

    internal void InvalidateStaleHost()
    {
        if (_submittedHostGeneration is long submitted && !IsHostBindingCurrent(submitted))
            ReportHostChanged();
    }

    private void SetRetryRequest(UnifiedSearchRequest? request)
    {
        _retryRequest = request;
        OnPropertyChanged(nameof(RetryVisibility));
        OnPropertyChanged(nameof(CanRetry));
    }

    private void NotifySearchAvailability()
    {
        OnPropertyChanged(nameof(IsSearchInProgress));
        OnPropertyChanged(nameof(CanRetry));
    }

    partial void OnIsBusyChanged(bool value) => NotifySearchAvailability();

    public LibrarySearchScope RequestedLibrarySearchScope =>
        IncludeMusicTags
            ? LibrarySearchScope.NamesAndMusicTags
            : LibrarySearchScope.Names;

    public Visibility ResultsVisibility =>
        HasSearched ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SubmittedLibrarySearchScopeVisibility =>
        HasSearched ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ShellStatusVisibility =>
        string.IsNullOrEmpty(StatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Task SubmitAsync(CancellationToken cancellationToken) =>
        SubmitAsync(
            QueryText,
            RequestedLibrarySearchScope,
            cancellationToken);

    public Task SubmitAsync(
        string? queryText,
        CancellationToken cancellationToken) =>
        SubmitAsync(
            queryText,
            RequestedLibrarySearchScope,
            cancellationToken);

    public async Task SubmitAsync(
        string? queryText,
        LibrarySearchScope librarySearchScope,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(librarySearchScope))
            throw new ArgumentOutOfRangeException(nameof(librarySearchScope));
        if (!TryGetCurrentHostBinding(out long hostGeneration))
        {
            ReportStartupUnavailable();
            return;
        }

        long publicationGeneration = InvalidatePublishedResults();
        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            if (!IsCurrent(generation))
                return;

            _submittedHostGeneration = string.IsNullOrWhiteSpace(queryText)
                ? null : hostGeneration;
            SetRetryRequest(null);
            Groups.Clear();
            HasSearched = false;
            SubmittedQueryText = string.Empty;
            SubmittedLibrarySearchScopeText = string.Empty;
            if (string.IsNullOrWhiteSpace(queryText))
            {
                StatusMessage = _strings.Get(UiTextKey.SearchPrompt);
                return;
            }

            UnifiedSearchResult result;
            if (_search is IUnifiedSearchScopedService scoped)
            {
                result = await scoped.SubmitScopedAsync(
                    new UnifiedSearchRequest(
                        queryText,
                        librarySearchScope),
                    operation.Token);
            }
            else if (librarySearchScope
                != LibrarySearchScope.Names)
            {
                if (IsCurrent(generation))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.SearchScopedUnsupported);
                }
                return;
            }
            else
            {
                result = await _search.SubmitAsync(
                    queryText,
                    operation.Token);
            }
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested
                || !IsHostBindingCurrent(hostGeneration)
                || publicationGeneration
                    != Volatile.Read(ref _publishedResultGeneration))
            {
                return;
            }

            ApplyResult(result, publicationGeneration, hostGeneration);
            if (result.Status is UnifiedSearchStatus.PartiallyFailed or UnifiedSearchStatus.Failed
                && IsCurrent(generation) && !operation.IsCancellationRequested
                && IsHostBindingCurrent(hostGeneration))
            {
                SetRetryRequest(new UnifiedSearchRequest(queryText, librarySearchScope));
            }
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested
                || !IsHostBindingCurrent(hostGeneration))
                return;
            Groups.Clear();
            HasSearched = !string.IsNullOrWhiteSpace(queryText);
            SubmittedQueryText = queryText ?? string.Empty;
            SubmittedLibrarySearchScopeText = SubmittedScopeText(librarySearchScope);
            StatusMessage = _strings.Get(UiTextKey.SearchFailed);
            if (HasSearched)
            {
                SetRetryRequest(new UnifiedSearchRequest(queryText, librarySearchScope));
            }
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    public async Task OpenResultAsync(
        SearchResultRowViewModel? row,
        CancellationToken cancellationToken)
    {
        if (row is null)
            return;
        if (!IsCurrentPublishedRow(row))
            return;
        if (!TryGetCurrentHostBinding(out long hostGeneration))
        {
            ReportStartupUnavailable();
            return;
        }

        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            SearchNavigationResult result = await _navigation.OpenResultAsync(
                row.Item,
                operation.Token);
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested
                || !IsHostBindingCurrent(hostGeneration))
                return;
            ReportNavigationResult(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(generation)
                && !operation.IsCancellationRequested
                && IsHostBindingCurrent(hostGeneration))
                StatusMessage = _strings.Get(UiTextKey.SearchNavigationFailed);
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    public async Task OpenRelatedFilesAsync(
        SearchResultRowViewModel? row,
        CancellationToken cancellationToken)
    {
        if (row is null || !IsCurrentPublishedRow(row))
            return;
        if (!TryGetRelatedFilesKind(row.Item, out TaxonomyKind kind))
            return;
        if (!TryGetCurrentHostBinding(out long hostGeneration))
        {
            ReportStartupUnavailable();
            return;
        }
        if (_navigation is not ITaxonomyLibraryNavigationAdapter navigation)
        {
            StatusMessage = _strings.Get(UiTextKey.SearchNavigationFailed);
            return;
        }

        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            SearchNavigationResult result =
                await navigation.OpenTaxonomyLibraryAsync(
                    kind,
                    row.Item.Id,
                    row.Item.DisplayName,
                    operation.Token);
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested
                || !IsHostBindingCurrent(hostGeneration))
                return;
            ReportNavigationResult(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(generation)
                && !operation.IsCancellationRequested
                && IsHostBindingCurrent(hostGeneration))
                StatusMessage = _strings.Get(UiTextKey.SearchNavigationFailed);
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    public async Task OpenMoreAsync(
        SearchGroupViewModel? group,
        CancellationToken cancellationToken)
    {
        if (group?.HasMore != true
            || string.IsNullOrWhiteSpace(group.QueryText))
        {
            return;
        }
        if (!IsCurrentPublishedGroup(group))
            return;
        if (!TryGetCurrentHostBinding(out long hostGeneration))
        {
            ReportStartupUnavailable();
            return;
        }

        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            SearchNavigationResult result;
            if (group.Kind == UnifiedSearchGroupKind.Library
                && group.LibrarySearchScope
                    != LibrarySearchScope.Names)
            {
                if (_navigation
                    is not IScopedSearchNavigationAdapter scoped)
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.SearchScopedUnsupported);
                    return;
                }
                result =
                    await scoped.OpenGroupWithLibrarySearchScopeAsync(
                        group.QueryText,
                        group.Kind,
                        group.LibrarySearchScope,
                        operation.Token);
            }
            else
            {
                result = await _navigation.OpenGroupAsync(
                    group.QueryText,
                    group.Kind,
                    operation.Token);
            }
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested
                || !IsHostBindingCurrent(hostGeneration))
                return;
            ReportNavigationResult(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(generation)
                && !operation.IsCancellationRequested
                && IsHostBindingCurrent(hostGeneration))
                StatusMessage = _strings.Get(UiTextKey.SearchNavigationFailed);
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    public void ReportNavigationResult(SearchNavigationResult result)
    {
        if (result.Outcome != SearchNavigationOutcome.Opened)
            CancelActiveOperation();

        StatusMessage = result.Outcome switch
        {
            SearchNavigationOutcome.TargetMissing =>
                _strings.Get(UiTextKey.SearchNavigationMissing),
            SearchNavigationOutcome.ShuttingDown =>
                _strings.Get(UiTextKey.SearchNavigationShuttingDown),
            SearchNavigationOutcome.Failed
                when string.Equals(
                    result.ErrorCode,
                    "desktop.search.metadata_flush_failed",
                    StringComparison.Ordinal) =>
                _strings.Get(UiTextKey.SearchNavigationMetadataFailed),
            SearchNavigationOutcome.Failed =>
                _strings.Get(UiTextKey.SearchNavigationFailed),
            _ => string.Empty
        };
    }

    public void ReportStartupUnavailable() =>
        ClearUnavailableSearch(UiTextKey.SearchUnavailableBeforeReady);

    internal void ReportHostChanged() =>
        ClearUnavailableSearch(UiTextKey.SearchHostChanged);

    private void ClearUnavailableSearch(string messageKey)
    {
        _submittedHostGeneration = null;
        InvalidatePublishedResults();
        CancelActiveOperation();
        SetRetryRequest(null);
        Groups.Clear();
        HasSearched = false;
        SubmittedQueryText = string.Empty;
        SubmittedLibrarySearchScopeText = string.Empty;
        StatusMessage = _strings.Get(messageKey);
    }

    public void CancelPendingOperation() => CancelActiveOperation();

    private string SubmittedScopeText(LibrarySearchScope scope) =>
        _strings.Get(scope == LibrarySearchScope.NamesAndMusicTags
            ? UiTextKey.SearchSubmittedScopeMusicTags
            : UiTextKey.SearchSubmittedScopeNames);

    private void ApplyResult(
        UnifiedSearchResult result,
        long publicationGeneration,
        long hostGeneration)
    {
        if (publicationGeneration
                != Volatile.Read(ref _publishedResultGeneration)
            || !IsHostBindingCurrent(hostGeneration))
        {
            return;
        }

        SubmittedQueryText = result.QueryText;
        SubmittedLibrarySearchScopeText = SubmittedScopeText(result.LibrarySearchScope);
        HasSearched = result.Status is
            UnifiedSearchStatus.Completed or
            UnifiedSearchStatus.PartiallyFailed or
            UnifiedSearchStatus.Failed;
        StatusMessage = result.Status switch
        {
            UnifiedSearchStatus.EmptyQuery =>
                _strings.Get(UiTextKey.SearchPrompt),
            UnifiedSearchStatus.InvalidQuery
                when string.Equals(
                    result.ErrorCode,
                    UnifiedSearchErrorCode.TextTooLong,
                    StringComparison.Ordinal) =>
                _strings.Get(UiTextKey.SearchTextTooLong),
            UnifiedSearchStatus.InvalidQuery =>
                _strings.Get(UiTextKey.SearchTextInvalid),
            UnifiedSearchStatus.Completed =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.SearchCompletedFormat),
                    result.QueryText),
            UnifiedSearchStatus.PartiallyFailed =>
                _strings.Get(UiTextKey.SearchPartiallyFailed),
            UnifiedSearchStatus.Failed =>
                _strings.Get(UiTextKey.SearchFailed),
            _ => _strings.Get(UiTextKey.SearchFailed)
        };

        Groups.Clear();
        if (result.Status is UnifiedSearchStatus.EmptyQuery
            or UnifiedSearchStatus.InvalidQuery)
        {
            return;
        }

        foreach (UnifiedSearchGroupResult group in result.Groups)
        {
            Groups.Add(BuildGroup(
                group,
                result.QueryText,
                group.Kind == UnifiedSearchGroupKind.Library
                    ? result.LibrarySearchScope
                    : LibrarySearchScope.Names,
                publicationGeneration,
                hostGeneration));
        }
    }

    private SearchGroupViewModel BuildGroup(
        UnifiedSearchGroupResult group,
        string queryText,
        LibrarySearchScope librarySearchScope,
        long publicationGeneration,
        long hostGeneration)
    {
        IReadOnlyList<SearchResultRowViewModel> items =
            group.Items.Select(item => BuildRow(
                item,
                publicationGeneration,
                hostGeneration)).ToArray();
        string statusText = group.Status switch
        {
            UnifiedSearchGroupStatus.Failed => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SearchGroupFailedFormat),
                group.ErrorCode ?? "search.failed"),
            UnifiedSearchGroupStatus.Succeeded when items.Count == 0 =>
                _strings.Get(UiTextKey.SearchGroupNoMatches),
            _ => string.Empty
        };
        string moreText = group.HasMore == true
            ? _strings.Get(UiTextKey.SearchGroupHasMore)
            : string.Empty;
        return new SearchGroupViewModel(
            group.Kind,
            queryText,
            librarySearchScope,
            group.Status,
            _strings.Get(GroupTitleKey(group.Kind)),
            _strings.Get(GroupDescriptionKey(group.Kind)),
            items,
            statusText,
            moreText,
            group.HasMore,
            group.ErrorCode)
        {
            PublicationGeneration = publicationGeneration,
            HostBindingGeneration = hostGeneration
        };
    }

    private SearchResultRowViewModel BuildRow(
        UnifiedSearchItem item,
        long publicationGeneration,
        long hostGeneration)
    {
        string detail = item.Group switch
        {
            UnifiedSearchGroupKind.Library => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SearchLibraryItemDetailFormat),
                MediaKindText(item.MediaKind),
                AvailabilityText(item.Availability)),
            UnifiedSearchGroupKind.Inbox => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SearchInboxItemDetailFormat),
                MediaKindText(item.MediaKind),
                InboxStateText(item.InboxState)),
            _ => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SearchTaxonomyItemDetailFormat),
                TaxonomyKindText(item.TaxonomyKind),
                item.ReferenceCount ?? 0)
        };
        string actualNameText = ActualNameText(item);
        string musicTitleText = string.IsNullOrWhiteSpace(item.MusicTitle)
            ? string.Empty
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SearchResultMusicTitleFormat),
                item.MusicTitle);
        string actionText = ActionText(item.Group);
        bool showRelatedFiles = TryGetRelatedFilesKind(
            item,
            out TaxonomyKind relatedKind);
        string relatedFilesActionText = showRelatedFiles
            ? _strings.Get(UiTextKey.SearchResultActionViewLibraryFiles)
            : string.Empty;
        string relatedFilesAccessibleName = showRelatedFiles
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.SearchResultRelatedFilesAccessibleNameFormat),
                TaxonomyKindText(relatedKind),
                item.DisplayName)
            : string.Empty;
        return new SearchResultRowViewModel(
            item,
            item.DisplayName,
            actualNameText,
            detail,
            actionText,
            AccessibleName(
                item,
                actualNameText,
                musicTitleText,
                detail,
                actionText),
            musicTitleText,
            relatedFilesActionText,
            relatedFilesAccessibleName,
            showRelatedFiles)
        {
            PublicationGeneration = publicationGeneration,
            HostBindingGeneration = hostGeneration
        };
    }

    private string ActualNameText(UnifiedSearchItem item)
    {
        if (item.Group is UnifiedSearchGroupKind.Authors
            or UnifiedSearchGroupKind.Series
            or UnifiedSearchGroupKind.Tags)
        {
            return string.Empty;
        }
        string? actualName = LeafName(item.ActualFilename);
        if (actualName is null)
            return _strings.Get(UiTextKey.SearchActualNameNotRecorded);
        string format = _strings.Get(item.Group switch
        {
            UnifiedSearchGroupKind.Library
                when item.EntryKind
                    == LibraryAssetEntryKind.ImageDirectory =>
                UiTextKey.SearchLibraryActualFolderFormat,
            UnifiedSearchGroupKind.Library
                when item.EntryKind
                    == LibraryAssetEntryKind.SoftwarePackage =>
                UiTextKey.SearchLibrarySoftwarePackageFormat,
            UnifiedSearchGroupKind.Library
                when item.EntryKind == LibraryAssetEntryKind.File =>
                UiTextKey.SearchLibraryActualFileFormat,
            UnifiedSearchGroupKind.Library =>
                UiTextKey.SearchLibraryActualNameFormat,
            UnifiedSearchGroupKind.Inbox =>
                UiTextKey.SearchInboxActualNameFormat,
            _ => UiTextKey.SearchActualNameNotRecorded
        });
        return format.Contains("{0}", StringComparison.Ordinal)
            ? string.Format(CultureInfo.CurrentCulture, format, actualName)
            : format;
    }

    private string AccessibleName(
        UnifiedSearchItem item,
        string actualNameText,
        string musicTitleText,
        string detail,
        string actionText)
    {
        var parts = new List<string>(5)
        {
            item.DisplayName,
            _strings.Get(GroupTitleKey(item.Group))
        };
        if (!string.IsNullOrWhiteSpace(actualNameText))
            parts.Add(actualNameText);
        if (!string.IsNullOrWhiteSpace(musicTitleText))
            parts.Add(musicTitleText);
        parts.Add(detail);
        parts.Add(actionText);
        return string.Join(
            _strings.Get(UiTextKey.SearchResultAccessibleNameSeparator),
            parts);
    }

    private string ActionText(UnifiedSearchGroupKind group) =>
        _strings.Get(group switch
        {
            UnifiedSearchGroupKind.Library =>
                UiTextKey.SearchResultActionLibrary,
            UnifiedSearchGroupKind.Inbox =>
                UiTextKey.SearchResultActionInbox,
            _ => UiTextKey.SearchResultActionTaxonomy
        });

    private static bool TryGetRelatedFilesKind(
        UnifiedSearchItem item,
        out TaxonomyKind kind)
    {
        kind = item.Group switch
        {
            UnifiedSearchGroupKind.Authors => TaxonomyKind.Author,
            UnifiedSearchGroupKind.Series => TaxonomyKind.Series,
            UnifiedSearchGroupKind.Tags => TaxonomyKind.Tag,
            _ => default
        };
        return item.Group switch
        {
            UnifiedSearchGroupKind.Authors =>
                item.TaxonomyKind == TaxonomyKind.Author,
            UnifiedSearchGroupKind.Series =>
                item.TaxonomyKind == TaxonomyKind.Series,
            UnifiedSearchGroupKind.Tags =>
                item.TaxonomyKind == TaxonomyKind.Tag,
            _ => false
        } && item.Id != Guid.Empty
            && !string.IsNullOrWhiteSpace(item.DisplayName);
    }

    private static string? LeafName(string? actualName)
    {
        if (string.IsNullOrWhiteSpace(actualName))
            return null;
        string trimmed = actualName.Trim();
        string withoutTrailingSeparators = trimmed.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string leaf = Path.GetFileName(withoutTrailingSeparators);
        return string.IsNullOrWhiteSpace(leaf) ? null : leaf;
    }

    private string MediaKindText(MediaKind? kind) =>
        _strings.Get(kind switch
        {
            MediaKind.Image => UiTextKey.LibraryMediaKindImage,
            MediaKind.Video => UiTextKey.LibraryMediaKindVideo,
            MediaKind.Comic => UiTextKey.LibraryMediaKindComic,
            MediaKind.Audio => UiTextKey.LibraryMediaKindAudio,
            MediaKind.Software => UiTextKey.LibraryMediaKindSoftware,
            MediaKind.EBook => UiTextKey.LibraryMediaKindEBook,
            _ => UiTextKey.LibraryMediaKindUnknown
        });

    private string AvailabilityText(LibraryAssetAvailability? availability) =>
        _strings.Get(availability switch
        {
            LibraryAssetAvailability.Available =>
                UiTextKey.LibraryAvailabilityAvailable,
            LibraryAssetAvailability.ConfirmedMissing =>
                UiTextKey.LibraryAvailabilityConfirmedMissing,
            LibraryAssetAvailability.RootMissing =>
                UiTextKey.LibraryAvailabilityRootMissing,
            LibraryAssetAvailability.VolumeNotReady =>
                UiTextKey.LibraryAvailabilityVolumeNotReady,
            LibraryAssetAvailability.AccessDenied =>
                UiTextKey.LibraryAvailabilityAccessDenied,
            LibraryAssetAvailability.IoUnavailable =>
                UiTextKey.LibraryAvailabilityIoUnavailable,
            LibraryAssetAvailability.InvalidPath =>
                UiTextKey.LibraryAvailabilityInvalidPath,
            _ => UiTextKey.LibraryAvailabilityUnknown
        });

    private string InboxStateText(InboxItemState? state) =>
        state is InboxItemState value
            ? InboxStateTextPresenter.Project(value, null, _strings).StatusText
            : _strings.Get(UiTextKey.InboxStatusUnknown);

    private string TaxonomyKindText(TaxonomyKind? kind) =>
        _strings.Get(kind switch
        {
            TaxonomyKind.Author => UiTextKey.TaxonomyKindAuthor,
            TaxonomyKind.Series => UiTextKey.TaxonomyKindSeries,
            TaxonomyKind.Tag => UiTextKey.TaxonomyKindTag,
            _ => UiTextKey.SearchTaxonomyKindUnknown
        });

    private static string GroupTitleKey(UnifiedSearchGroupKind kind) =>
        kind switch
        {
            UnifiedSearchGroupKind.Library => UiTextKey.SearchGroupLibraryTitle,
            UnifiedSearchGroupKind.Inbox => UiTextKey.SearchGroupInboxTitle,
            UnifiedSearchGroupKind.Authors => UiTextKey.SearchGroupAuthorsTitle,
            UnifiedSearchGroupKind.Series => UiTextKey.SearchGroupSeriesTitle,
            UnifiedSearchGroupKind.Tags => UiTextKey.SearchGroupTagsTitle,
            _ => UiTextKey.SearchGroupUnknownTitle
        };

    private static string GroupDescriptionKey(UnifiedSearchGroupKind kind) =>
        kind switch
        {
            UnifiedSearchGroupKind.Library =>
                UiTextKey.SearchGroupLibraryDescription,
            UnifiedSearchGroupKind.Inbox =>
                UiTextKey.SearchGroupInboxDescription,
            UnifiedSearchGroupKind.Authors =>
                UiTextKey.SearchGroupAuthorsDescription,
            UnifiedSearchGroupKind.Series =>
                UiTextKey.SearchGroupSeriesDescription,
            UnifiedSearchGroupKind.Tags =>
                UiTextKey.SearchGroupTagsDescription,
            _ => UiTextKey.SearchGroupUnknownDescription
        };

    private (long Generation, CancellationTokenSource Operation)
        BeginOperation(CancellationToken cancellationToken)
    {
        var operation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationTokenSource? previous;
        long generation;
        lock (_operationSync)
        {
            generation = ++_operationGeneration;
            previous = _activeOperation;
            _activeOperation = operation;
        }
        previous?.Cancel();
        IsBusy = true;
        OnPropertyChanged(nameof(CanSubmit));
        return (generation, operation);
    }

    private bool IsCurrent(long generation)
    {
        lock (_operationSync)
            return generation == _operationGeneration;
    }

    private long InvalidatePublishedResults() =>
        Interlocked.Increment(ref _publishedResultGeneration);

    private bool IsCurrentPublishedRow(SearchResultRowViewModel row)
    {
        if (row.PublicationGeneration
                != Volatile.Read(ref _publishedResultGeneration)
            || !IsHostBindingCurrent(row.HostBindingGeneration))
        {
            return false;
        }
        foreach (SearchGroupViewModel group in Groups)
        {
            foreach (SearchResultRowViewModel candidate in group.Items)
            {
                if (ReferenceEquals(candidate, row))
                    return true;
            }
        }
        return false;
    }

    private bool IsCurrentPublishedGroup(SearchGroupViewModel group)
    {
        if (group.PublicationGeneration
                != Volatile.Read(ref _publishedResultGeneration)
            || !IsHostBindingCurrent(group.HostBindingGeneration))
        {
            return false;
        }
        return Groups.Any(candidate => ReferenceEquals(candidate, group));
    }

    private bool TryGetCurrentHostBinding(out long generation)
    {
        generation = _shell?.HostBindingGeneration ?? 0;
        return _shell is null
            || (_shell.StartupState == StartupState.Ready
                && IsHostBindingCurrent(generation));
    }

    private bool IsHostBindingCurrent(long generation) =>
        _shell is null
        || generation == _shell.HostBindingGeneration;

    private void CancelActiveOperation()
    {
        CancellationTokenSource? active;
        lock (_operationSync)
        {
            _operationGeneration++;
            active = _activeOperation;
            _activeOperation = null;
        }
        active?.Cancel();
        IsBusy = false;
        OnPropertyChanged(nameof(CanSubmit));
    }

    private void CompleteOperation(
        long generation,
        CancellationTokenSource operation)
    {
        bool updateBusy = false;
        lock (_operationSync)
        {
            if (ReferenceEquals(_activeOperation, operation))
                _activeOperation = null;
            if (generation == _operationGeneration)
                updateBusy = true;
        }
        operation.Dispose();
        if (updateBusy)
            IsBusy = false;
        OnPropertyChanged(nameof(CanSubmit));
    }

    partial void OnQueryTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(CanSubmit));
    }

    partial void OnIncludeMusicTagsChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(RequestedLibrarySearchScope));
    }

    partial void OnStatusMessageChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(ShellStatusVisibility));
    }

    partial void OnHasSearchedChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ResultsVisibility));
        OnPropertyChanged(
            nameof(SubmittedLibrarySearchScopeVisibility));
    }
}
