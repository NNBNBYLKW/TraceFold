using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class SearchPage : Page
{
    public SearchPage(SearchPageViewModel viewModel)
    {
        ViewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public SearchPageViewModel ViewModel { get; }

    internal event EventHandler? RetrySearchRequested;

    private void OnRetrySearchClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel.CanRetry)
            RetrySearchRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void OnOpenResultClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: SearchResultRowViewModel row
            })
        {
            await ViewModel.OpenResultAsync(row, CancellationToken.None);
        }
    }

    private async void OnOpenRelatedFilesClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: SearchResultRowViewModel row
            })
        {
            await ViewModel.OpenRelatedFilesAsync(
                row,
                CancellationToken.None);
        }
    }

    private async void OnOpenGroupMoreClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement
            {
                DataContext: SearchGroupViewModel group
            })
        {
            await ViewModel.OpenMoreAsync(group, CancellationToken.None);
        }
    }
}
