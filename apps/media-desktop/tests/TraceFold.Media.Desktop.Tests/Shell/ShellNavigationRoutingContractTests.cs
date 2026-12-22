using System.Xml.Linq;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Shell;

public sealed class ShellNavigationRoutingContractTests
{
    [Fact]
    public void User_navigation_uses_item_invocation_with_a_tag_fallback()
    {
        string root = FindRepositoryRoot();
        string desktop = Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop");
        XDocument shell = XDocument.Load(
            Path.Combine(desktop, "Shell", "ShellPage.xaml"));
        XElement navigation = Assert.Single(
            shell.Descendants(),
            element => element.Name.LocalName == "NavigationView");

        Assert.Equal(
            "OnItemInvoked",
            navigation.Attribute("ItemInvoked")?.Value);
        Assert.Null(navigation.Attribute("SelectionChanged"));

        string code = File.ReadAllText(
            Path.Combine(desktop, "Shell", "ShellPage.xaml.cs"));
        Assert.Contains(
            "NavigationViewItemInvokedEventArgs args",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "args.InvokedItemContainer?.Tag as string",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "(args.InvokedItem as NavigationViewItem)?.Tag as string",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "new ShellMenuNavigationRouter(viewModel)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_menuNavigation.BeginInvocation(key)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_menuNavigation.CommitDirect(invocation, SelectAndShow)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_menuSearchNavigation.NavigateActivityAsync",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_menuNavigation.CommitSpecialAsync(",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_suppressSelectionChanged",
            code,
            StringComparison.Ordinal);

        string previewCode = File.ReadAllText(
            Path.Combine(
                desktop,
                "Controls",
                "MediaPreviewControl.xaml.cs"));
        Assert.Contains(
            "MediaPreviewReleaseSequence.Release(",
            previewCode,
            StringComparison.Ordinal);
        Assert.True(
            previewCode.IndexOf(
                "() => VideoPreview.Source = null",
                StringComparison.Ordinal)
            < previewCode.IndexOf(
                "() => VideoPreview.SetMediaPlayer(null)",
                StringComparison.Ordinal));
        Assert.True(
            previewCode.IndexOf(
                "() => VideoPreview.SetMediaPlayer(null)",
                StringComparison.Ordinal)
            < previewCode.IndexOf(
                "player.Dispose();",
                StringComparison.Ordinal));

        string inboxCode = File.ReadAllText(
            Path.Combine(desktop, "Pages", "InboxPage.xaml.cs"));
        Assert.Contains(
            "InboxPageCleanup.RunAsync(",
            inboxCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"InboxPageUnloadCleanupFailed\"",
            inboxCode,
            StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current =
            new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            "Unable to locate the TraceFold repository.");
    }
}
