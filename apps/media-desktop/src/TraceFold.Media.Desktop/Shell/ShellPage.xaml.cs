using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using Windows.System;

namespace TraceFold.Media.Desktop.Shell;

public sealed partial class ShellPage : Page
{
    private readonly IReadOnlyDictionary<string, Page> _pages;
    private readonly ISearchNavigationAdapter _searchNavigation;
    private readonly SearchSubmissionCoordinator _searchSubmission;
    private readonly SearchPage _searchPage;
    private readonly ShellSearchMenuCoordinator _menuSearchNavigation;
    private readonly ShellMenuNavigationRouter _menuNavigation;
    private readonly AudioLibraryNavigationCoordinator
        _audioLibraryNavigation;

    public ShellPage(
        ShellViewModel viewModel,
        InboxPage inboxPage,
        LibraryPage libraryPage,
        TaxonomyPage taxonomyPage,
        SearchPage searchPage,
        ActivityPage activityPage,
        SettingsPage settingsPage,
        AudioPlayerViewModel audio,
        SearchPageViewModel searchViewModel,
        ISearchNavigationAdapter searchNavigation,
        ILibraryAssetNavigationAdapter libraryAssetNavigation,
        DesktopSpaceIdentityPresentation spaceIdentity)
    {
        ViewModel = viewModel;
        Audio = audio;
        SearchViewModel = searchViewModel;
        _searchPage = searchPage;
        SpaceIdentity = spaceIdentity;
        _searchNavigation = searchNavigation;
        _audioLibraryNavigation =
            new AudioLibraryNavigationCoordinator(
                viewModel,
                libraryAssetNavigation);
        _searchSubmission = new SearchSubmissionCoordinator(
            searchNavigation,
            searchViewModel,
            viewModel);
        _menuSearchNavigation =
            new ShellSearchMenuCoordinator(searchNavigation);
        _menuNavigation = new ShellMenuNavigationRouter(viewModel);
        _pages = new Dictionary<string, Page>(StringComparer.Ordinal)
        {
            ["inbox"] = inboxPage,
            ["library"] = libraryPage,
            ["search"] = searchPage,
            ["activity"] = activityPage,
            ["taxonomy"] = taxonomyPage,
            ["settings"] = settingsPage
        };
        ActivityViewModel = activityPage.ViewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    public ShellViewModel ViewModel { get; }

    public AudioPlayerViewModel Audio { get; }

    public SearchPageViewModel SearchViewModel { get; }

    public ActivityPageViewModel ActivityViewModel { get; }

    public DesktopSpaceIdentityPresentation SpaceIdentity { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        _searchPage.RetrySearchRequested -= OnRetrySearchRequested;
        _searchPage.RetrySearchRequested += OnRetrySearchRequested;
        SearchViewModel.InvalidateStaleHost();
        MiniPlayer.QueueEntryLibraryNavigationRequested -=
            OnQueueEntryLibraryNavigationRequested;
        MiniPlayer.QueueEntryLibraryNavigationRequested +=
            OnQueueEntryLibraryNavigationRequested;
        SelectAndShow(ViewModel.SelectedPageKey);
        ApplyNavigationMode(ActualWidth);
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancelActiveAudioLibraryNavigation();
        _searchPage.RetrySearchRequested -= OnRetrySearchRequested;
        _searchSubmission.Invalidate();
        SearchViewModel.CancelPendingOperation();
        MiniPlayer.QueueEntryLibraryNavigationRequested -=
            OnQueueEntryLibraryNavigationRequested;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private async void OnQueueEntryLibraryNavigationRequested(
        object? sender,
        AudioQueueEntryLibraryNavigationRequestedEventArgs args)
    {
        _ = sender;
        await _audioLibraryNavigation.OpenAsync(
            args.ViewModel,
            args.Request);
    }

    private void CancelActiveAudioLibraryNavigation()
        => _audioLibraryNavigation.CancelActive();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyNavigationMode(e.NewSize.Width);

    /// <summary>
    /// Keeps the navigation rail in step with the real window width. The decision comes from
    /// the shared policy and the result stays in the view: no layout state is written into
    /// the shell view model.
    /// </summary>
    private void ApplyNavigationMode(double widthDip)
    {
        bool wide = WorkspaceLayoutPolicy.GetMode(widthDip) == WorkspaceLayoutMode.Wide;
        Navigation.PaneDisplayMode = wide
            ? NavigationViewPaneDisplayMode.Left
            : NavigationViewPaneDisplayMode.LeftCompact;
        Navigation.IsPaneOpen = wide;
    }

    private async void OnItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        _ = sender;
        string? key = args.InvokedItemContainer?.Tag as string
            ?? (args.InvokedItem as NavigationViewItem)?.Tag as string;
        if (key is null)
            return;

        try
        {
            await NavigateFromMenuAsync(key);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "ShellMenuNavigationFailed");
        }
    }

    private async Task NavigateFromMenuAsync(string key)
    {
        _searchSubmission.Invalidate();
        _menuSearchNavigation.Invalidate();
        SearchViewModel.CancelPendingOperation();
        ActivityViewModel.CancelPendingOperation();
        ShellMenuNavigationInvocation invocation =
            _menuNavigation.BeginInvocation(key);
        if (string.Equals(key, "activity", StringComparison.Ordinal))
        {
            await _menuNavigation.CommitSpecialAsync(
                invocation,
                _menuSearchNavigation.NavigateActivityAsync,
                SelectAndShow,
                ActivityViewModel.ReportNavigationResult,
                RestorePreviousPage,
                "desktop.activity.navigation_failed");
            return;
        }

        if (!string.Equals(key, "search", StringComparison.Ordinal))
        {
            _menuNavigation.CommitDirect(invocation, SelectAndShow);
            return;
        }

        await _menuNavigation.CommitSpecialAsync(
            invocation,
            _menuSearchNavigation.NavigateAsync,
            SelectAndShow,
            SearchViewModel.ReportNavigationResult,
            RestorePreviousPage,
            "desktop.search.navigation_failed");
    }

    private async void OnRetrySearchRequested(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, _searchPage)
            || ViewModel.SelectedPageKey != "search"
            || !SearchViewModel.CanRetry)
        {
            return;
        }

        _menuSearchNavigation.Invalidate();
        ActivityViewModel.CancelPendingOperation();
        await _searchSubmission.RetryAsync(CancellationToken.None);
    }

    private async void OnGlobalSearchClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        string queryText = SearchViewModel.QueryText;
        await SubmitGlobalSearchAsync(queryText);
    }

    private async void OnGlobalSearchKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (args.Key != VirtualKey.Enter)
            return;

        args.Handled = true;
        string queryText = SearchViewModel.QueryText;
        await SubmitGlobalSearchAsync(queryText);
    }

    private Task SubmitGlobalSearchAsync(string queryText)
    {
        var librarySearchScope =
            SearchSubmissionCoordinator.ResolveShellLibrarySearchScope(
                ViewModel.SelectedPageKey,
                SearchViewModel.RequestedLibrarySearchScope);
        _menuSearchNavigation.Invalidate();
        ActivityViewModel.CancelPendingOperation();
        return _searchSubmission.SubmitCapturedAsync(
            queryText,
            librarySearchScope,
            CancellationToken.None);
    }

    private void OnViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ShellViewModel.StartupState))
        {
            if (DispatcherQueue.HasThreadAccess)
                SearchViewModel.InvalidateStaleHost();
            else
                DispatcherQueue.TryEnqueue(SearchViewModel.InvalidateStaleHost);
            return;
        }

        if (args.PropertyName != nameof(ShellViewModel.SelectedPageKey))
        {
            return;
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            SelectAndShow(ViewModel.SelectedPageKey);
        }
        else
        {
            DispatcherQueue.TryEnqueue(
                () => SelectAndShow(ViewModel.SelectedPageKey));
        }
    }

    private void SelectAndShow(string key)
    {
        NavigationViewItem? item = Navigation.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(candidate => candidate.Tag as string == key);
        if (item is not null
            && !ReferenceEquals(Navigation.SelectedItem, item))
        {
            Navigation.SelectedItem = item;
        }

        ShowPage(key);
    }

    private void RestorePreviousPage(string key)
    {
        ViewModel.SelectedPageKey = key;
        SelectAndShow(key);
    }

    private void ShowPage(string key)
    {
        if (_pages.TryGetValue(key, out Page? page)
            && !ReferenceEquals(ContentFrame.Content, page))
        {
            ContentFrame.Content = page;
        }
    }

}
