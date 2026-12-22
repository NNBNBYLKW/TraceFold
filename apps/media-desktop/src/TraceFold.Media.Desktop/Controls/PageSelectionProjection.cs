using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Controls;

internal static class PageSelectionProjection
{
    public static void Apply(
        IList<object> target,
        IEnumerable<ComicPageItemViewModel> selectedPages)
    {
        target.Clear();
        foreach (ComicPageItemViewModel page in selectedPages)
        {
            target.Add(page);
        }
    }
}
