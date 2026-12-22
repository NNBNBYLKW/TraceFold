using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Application.Activity;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class ActivityPage : Page
{
    public ActivityPage(ActivityPageViewModel viewModel)
    {
        ViewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public ActivityPageViewModel ViewModel { get; }

    private async void OnOpenInboxClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: ActivityRowViewModel row
            })
        {
            await ViewModel.OpenInboxAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnOpenHistoryInboxClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.OpenHistoryInboxAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnOpenHistoryLookupInboxClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.OpenHistoryLookupInboxAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnOpenHistoryLookupOutputClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.OpenHistoryLookupOutputAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnOpenHistoryOutputClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.OpenHistoryOutputAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnRetryHistoryClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.RetryHistoryAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnRetryHistoryLookupClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.RetryHistoryLookupAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnViewHistoryLookupInboxAttemptsClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: PreprocessingHistoryRowViewModel row
            })
        {
            await ViewModel.ViewHistoryLookupInboxAttemptsAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnOpenSoftwareImportLibraryClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: RecentSoftwareImportRowViewModel row
            })
        {
            await ViewModel.OpenSoftwareImportInLibraryAsync(
                row,
                CancellationToken.None);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _ = ViewModel.SuspendForNavigation();
    }

    private async void OnHistoryStateFilterSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = args;
        if (!IsLoaded
            || sender is not ComboBox
            {
                SelectedItem: ComboBoxItem { Tag: string raw }
            })
        {
            return;
        }

        PreprocessingHistoryState? stateFilter = null;
        if (!StringComparer.Ordinal.Equals(raw, "All"))
        {
            if (!Enum.TryParse<PreprocessingHistoryState>(
                    raw,
                    ignoreCase: false,
                    out PreprocessingHistoryState parsed)
                || !Enum.IsDefined(parsed))
            {
                return;
            }
            stateFilter = parsed;
        }
        await ViewModel.ChangeHistoryStateFilterAsync(
            stateFilter,
            CancellationToken.None);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ViewModel.ResumeForNavigation();
    }
}
