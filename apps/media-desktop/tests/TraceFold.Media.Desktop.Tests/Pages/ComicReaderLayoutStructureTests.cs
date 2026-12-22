using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

/// <summary>
/// Static source and pure presentation-gate checks only. Actual XAML
/// rendering, controls and UIA runtime behavior require a separately
/// authorized GUI run.
/// </summary>
public sealed class ComicReaderLayoutStructureTests
{
    private const string DesktopRoot =
        "apps/media-desktop/src/TraceFold.Media.Desktop";

    [Fact]
    public void Presentation_receipt_requires_host_and_ancestor_visibility()
    {
        static bool Eligible(bool hostVisible, bool ancestorVisible) =>
            NativeComicReaderControl.IsPagePresentationDisplayEligible(
                bitmapHasPositiveSize: true,
                imageIsLoaded: true,
                hostIsVisible: hostVisible,
                effectivelyVisible: ancestorVisible,
                pageFrameIsVisible: true,
                viewportIsLoadedWithPositiveSize: true,
                imageHasPositiveBounds: true,
                hasPositiveViewportIntersection: true);

        Assert.True(Eligible(hostVisible: true, ancestorVisible: true));
        Assert.False(Eligible(hostVisible: false, ancestorVisible: true));
        Assert.False(Eligible(hostVisible: true, ancestorVisible: false));
        Assert.True(Eligible(hostVisible: true, ancestorVisible: true));
    }

    [Fact]
    public void Reading_bookmark_viewport_restore_uses_published_scroll_evidence()
    {
        string control = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "PageViewport.ViewChanged += OnPageViewportViewChanged",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "new PointerEventHandler(OnPageViewportUserInput)",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "new KeyEventHandler(OnPageViewportUserKeyInput)",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReadingPageViewportPosition.Normalize(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReadingPageViewportPosition.ShouldEnableFitWidthForRestore(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReadingViewportZoomApplyTicket",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "ClearPendingReadingViewportRestore();",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "settled: !args.IsIntermediate",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "settled: false",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "settled: true",
            control,
            StringComparison.Ordinal);

        int zoomChanged = control.IndexOf(
            "args.PropertyName is nameof(ComicReaderViewModel.ZoomFactor)",
            StringComparison.Ordinal);
        int clearZoomIntent = control.IndexOf(
            "ClearPendingReadingViewportRestore();",
            zoomChanged,
            StringComparison.Ordinal);
        int scheduleZoom = control.IndexOf(
            "ScheduleApplyZoom();",
            zoomChanged,
            StringComparison.Ordinal);
        Assert.True(
            zoomChanged >= 0
            && clearZoomIntent > zoomChanged
            && scheduleZoom > clearZoomIntent,
            "A user zoom change must cancel the pending position restore "
            + "before the newer zoom work is scheduled.");

        int fitChecked = control.IndexOf(
            "private void OnFitWidthChecked(",
            StringComparison.Ordinal);
        int fitCheckedClear = control.IndexOf(
            "ClearPendingReadingViewportRestore();",
            fitChecked,
            StringComparison.Ordinal);
        int fitCheckedApply = control.IndexOf(
            "ApplyZoom();",
            fitChecked,
            StringComparison.Ordinal);
        int fitUnchecked = control.IndexOf(
            "private void OnFitWidthUnchecked(",
            StringComparison.Ordinal);
        int fitUncheckedClear = control.IndexOf(
            "ClearPendingReadingViewportRestore();",
            fitUnchecked,
            StringComparison.Ordinal);
        int fitUncheckedApply = control.IndexOf(
            "ApplyZoom();",
            fitUnchecked,
            StringComparison.Ordinal);
        Assert.True(
            fitChecked >= 0
            && fitCheckedClear > fitChecked
            && fitUnchecked > fitCheckedClear
            && fitCheckedApply > fitChecked
            && fitCheckedApply < fitUnchecked,
            "A fit-width gesture must cancel the pending position restore "
            + "before applying the new zoom.");
        Assert.True(
            fitUncheckedClear > fitUnchecked
            && fitUncheckedApply > fitUncheckedClear,
            "Clearing fit width must also take priority over a pending "
            + "position restore.");

        int notifyPresented = control.IndexOf(
            "viewModel.NotifyPageImageOpened(",
            StringComparison.Ordinal);
        int applyRestore = control.IndexOf(
            "ApplyPendingReadingViewportRestore(",
            notifyPresented,
            StringComparison.Ordinal);
        Assert.True(
            notifyPresented >= 0 && applyRestore > notifyPresented,
            "Viewport restoration must follow the published-page receipt.");
    }

    [Fact]
    public void Continuous_bookmark_restore_uses_only_image_content_geometry()
    {
        string control = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "TryGetUniformContentBounds(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryResolveContinuousPageTarget(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "NormalizeContinuousPageOffset(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryNormalizeContinuousVisiblePageOffset(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "NotifyContinuousBookmarkViewportOffset(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "InvalidateContinuousBookmarkViewportOffset(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "_continuousScrollIsIntermediate",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "CancelContinuousNavigationTarget(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "CancelLatestContinuousNavigationTarget()",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "PointerWheelChangedEvent",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnContinuousScrollViewportUserInput",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "VerifyContinuousNavigationRestore(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "RetryContinuousNavigationRestoreAfterDelayAsync(",
            control,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "PublishContinuousPageViewportOffset",
            control,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_direction_is_an_explicit_keyboard_choice_only_in_reading()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement readingTools = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "StackPanel"
            && Attribute(element, "Visibility")
                == "{Binding ReadingPageToolsVisibility}");
        XElement[] radioButtons = readingTools.Descendants()
            .Where(element => element.Name.LocalName == "RadioButton")
            .ToArray();
        Assert.Equal(5, radioButtons.Length);

        XElement leftToRight = Assert.Single(radioButtons, element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderReadingDirectionLeftToRight");
        XElement rightToLeft = Assert.Single(radioButtons, element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderReadingDirectionRightToLeft");
        XElement singlePage = Assert.Single(radioButtons, element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderReadingPageLayoutSingle");
        XElement doublePage = Assert.Single(radioButtons, element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderReadingPageLayoutDouble");
        XElement continuous = Assert.Single(radioButtons, element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderReadingPageLayoutContinuous");
        Assert.Same(leftToRight.Parent, rightToLeft.Parent);
        Assert.Same(singlePage.Parent, doublePage.Parent);
        Assert.Same(singlePage.Parent, continuous.Parent);
        Assert.NotSame(leftToRight.Parent, singlePage.Parent);
        Assert.All(radioButtons, element =>
            Assert.Null(Attribute(element, "GroupName")));
        Assert.Equal(
            "{Binding IsLeftToRightReading, Mode=TwoWay}",
            Attribute(leftToRight, "IsChecked"));
        Assert.Equal(
            "{Binding IsRightToLeftReading, Mode=TwoWay}",
            Attribute(rightToLeft, "IsChecked"));
        Assert.Equal(
            "{Binding IsSinglePageReading, Mode=TwoWay}",
            Attribute(singlePage, "IsChecked"));
        Assert.Equal(
            "{Binding IsDoublePageReading, Mode=TwoWay}",
            Attribute(doublePage, "IsChecked"));
        Assert.Equal(
            "{Binding IsContinuousPageReading, Mode=TwoWay}",
            Attribute(continuous, "IsChecked"));

        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "viewModel.IsRightToLeftReading",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ResolveReadingCanvasNavigation(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "nameof(ComicReaderViewModel.IsDoublePageReading)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "nameof(ComicReaderViewModel.ReadingDirection)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "Grid.SetColumn(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"ComicReaderCompanionPageImage\"",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnCompanionPageImageFailed",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnContinuousPageContainerEffectiveViewportChanged",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectContinuousPrimaryPage(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "BindContinuousPageElement(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "UnbindContinuousPageImage(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ContinuousNavigationTargetPageId",
            code,
            StringComparison.Ordinal);
        XElement continuousViewport = Assert.Single(
            xaml.Descendants(),
            element =>
                element.Name.LocalName == "ListView"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderContinuousPageViewport");
        Assert.Equal(
            "{Binding Pages}",
            Attribute(continuousViewport, "ItemsSource"));
        Assert.Equal(
            "{Binding ContinuousReadingVisibility}",
            Attribute(continuousViewport, "Visibility"));
        Assert.Contains(
            continuousViewport.Descendants(),
            element =>
                element.Name.LocalName == "Image"
                && Attribute(element, "Source")
                    == "{x:Bind ReadingImage, Mode=OneWay}");
        Assert.Contains(
            continuousViewport.Descendants(),
            element =>
                Attribute(
                    element,
                    "DataContextChanged")
                    == "OnContinuousPageContainerDataContextChanged");
        Assert.Contains(
            continuousViewport.Descendants(),
            element =>
                Attribute(
                    element,
                    "Unloaded")
                    == "OnContinuousPageImageUnloaded");
    }

    [Fact]
    public void Reading_bookmark_delete_is_confirmation_gated_while_editor_keeps_its_action()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement delete = Assert.Single(xaml.Descendants(), element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderDeleteBookmarkButton");
        Assert.Equal(
            "OnDeleteBookmarkClick",
            Attribute(delete, "Click"));
        Assert.Null(Attribute(delete, "Command"));
        Assert.Equal(
            "{Binding CanDeleteBookmarkAction}",
            Attribute(delete, "IsEnabled"));

        string control = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "BeginSelectedReadingBookmarkDelete(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "CompleteSelectedReadingBookmarkDeleteAsync(",
            control,
            StringComparison.Ordinal);
        Assert.Contains(
            "await viewModel.DeleteBookmarkCommand.ExecuteAsync(null)",
            control,
            StringComparison.Ordinal);
        string confirmation = File.ReadAllText(Source(
            "Dialogs",
            "ComicReaderBookmarkDeleteConfirmationService.cs"));
        Assert.Contains(
            "DefaultButton = ContentDialogButton.Close",
            confirmation,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"ComicReaderBookmarkDeleteConfirmDialog\"",
            confirmation,
            StringComparison.Ordinal);

        string window = File.ReadAllText(Source(
            "Controls",
            "ComicEditorWindow.xaml.cs"));
        Assert.Contains(
            "ReaderControl.VolumeDisplayName = safeName",
            window,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReaderControl.UiStrings = strings",
            window,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_bookmarks_expose_atomic_rename_controls_and_resources()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement renamePanel = Assert.Single(
            xaml.Descendants(),
            element =>
                element.Name.LocalName == "StackPanel"
                && Attribute(element, "Visibility")
                    == "{Binding ReadingBookmarkRenameVisibility}");
        XElement nameInput = Assert.Single(
            renamePanel.Descendants(),
            element =>
                element.Name.LocalName == "TextBox"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderRenameBookmarkLabel");
        XElement renameButton = Assert.Single(
            renamePanel.Descendants(),
            element =>
                element.Name.LocalName == "Button"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderRenameBookmarkButton");
        Assert.Equal(
            "{Binding RenameBookmarkLabel, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            Attribute(nameInput, "Text"));
        Assert.Equal(
            "{Binding RenameBookmarkCommand}",
            Attribute(renameButton, "Command"));
        Assert.Equal(
            "{Binding RenameBookmarkActionLabel}",
            Attribute(renameButton, "Content"));

        foreach (string culture in new[] { "en-US", "zh-Hans" })
        {
            XDocument resources = XDocument.Load(Source(
                "Strings",
                culture,
                "Resources.resw"));
            string[] names = resources.Descendants()
                .Where(element => element.Name.LocalName == "data")
                .Select(element => Attribute(element, "name") ?? string.Empty)
                .ToArray();
            Assert.Contains("ComicReaderRenameBookmark", names);
            Assert.Contains(
                "ComicReaderRenameBookmarkLabelPlaceholder",
                names);
            Assert.Contains(
                "ComicReaderRenameBookmarkLabel.PlaceholderText",
                names);
            Assert.Contains(
                "ComicReaderRenameBookmarkLabel.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                names);
            Assert.Contains(
                "ComicReaderRenameBookmarkButton.Content",
                names);
            Assert.Contains(
                "ComicReaderRenameBookmarkButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                names);
        }
    }

    [Fact]
    public void Reading_bookmark_rows_expose_page_and_in_page_position()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement list = Assert.Single(xaml.Descendants(), element =>
            Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderBookmarkList");
        XElement row = Assert.Single(
            list.Descendants(),
            element =>
                element.Name.LocalName == "StackPanel"
                && Attribute(
                    element,
                    "AutomationProperties.Name")
                    == "{x:Bind AccessibleName}");
        Assert.Contains(
            row.Descendants(),
            element =>
                element.Name.LocalName == "TextBlock"
                && Attribute(element, "Text")
                    == "{x:Bind PagePositionText}");
        Assert.Contains(
            row.Descendants(),
            element =>
                element.Name.LocalName == "TextBlock"
                && Attribute(element, "Text")
                    == "{x:Bind PageOffsetText}"
                && Attribute(element, "Visibility")
                    == "{x:Bind ReadingPageOffsetVisibility}");
        Assert.Contains(
            row.Descendants(),
            element =>
                element.Name.LocalName == "TextBlock"
                && Attribute(
                    element,
                    "AutomationProperties.Name")
                    == "{x:Bind PageOffsetText}");

        foreach (string culture in new[] { "en-US", "zh-Hans" })
        {
            XDocument resources = XDocument.Load(Source(
                "Strings",
                culture,
                "Resources.resw"));
            string[] names = resources.Descendants()
                .Where(element => element.Name.LocalName == "data")
                .Select(element =>
                    Attribute(element, "name") ?? string.Empty)
                .ToArray();
            Assert.Contains(
                "ComicReaderBookmarkPagePositionFormat",
                names);
            Assert.Contains(
                "ComicReaderBookmarkPageOffsetApproxFormat",
                names);
            Assert.Contains(
                "ComicReaderBookmarkAccessibleNameFormat",
                names);
            Assert.Contains(
                "ComicReaderBookmarkAccessibleNameWithoutPageOffsetFormat",
                names);
        }
    }

    [Fact]
    public void Reading_bookmark_navigation_exposes_filtered_list_commands_and_position()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement navigation = Assert.Single(
            xaml.Descendants(),
            element =>
                element.Name.LocalName == "StackPanel"
                && Attribute(element, "Visibility")
                    == "{Binding ReadingBookmarkNavigationVisibility}");
        XElement previous = Assert.Single(
            navigation.Descendants(),
            element =>
                element.Name.LocalName == "Button"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderPreviousBookmarkButton");
        XElement next = Assert.Single(
            navigation.Descendants(),
            element =>
                element.Name.LocalName == "Button"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderNextBookmarkButton");
        foreach ((XElement button, string command, string label) in new[]
        {
            (
                previous,
                "{Binding PreviousBookmarkCommand}",
                "{Binding PreviousBookmarkLabel}"
            ),
            (
                next,
                "{Binding NextBookmarkCommand}",
                "{Binding NextBookmarkLabel}"
            )
        })
        {
            Assert.Equal(command, Attribute(button, "Command"));
            Assert.Equal(label, Attribute(button, "Content"));
            Assert.Equal(
                label,
                Attribute(button, "AutomationProperties.Name"));
            Assert.Equal(
                "{Binding BookmarkNavigationHelp}",
                Attribute(button, "AutomationProperties.HelpText"));
            Assert.Equal(
                "{Binding BookmarkNavigationHelp}",
                Attribute(button, "ToolTipService.ToolTip"));
        }

        XElement position = Assert.Single(
            navigation.Descendants(),
            element =>
                Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderBookmarkSelectionPosition");
        Assert.Equal("TextBlock", position.Name.LocalName);
        Assert.Equal(
            "{Binding SelectedBookmarkPositionText}",
            Attribute(position, "Text"));
        Assert.Equal(
            "{Binding SelectedBookmarkPositionVisibility}",
            Attribute(position, "Visibility"));
        Assert.Equal(
            "Polite",
            Attribute(position, "AutomationProperties.LiveSetting"));

        XElement notice = Assert.Single(
            navigation.Descendants(),
            element =>
                Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderBookmarkNavigationNotice");
        Assert.Equal("TextBlock", notice.Name.LocalName);
        Assert.Equal(
            "{Binding BookmarkNavigationNoticeText}",
            Attribute(notice, "Text"));
        Assert.Equal(
            "{Binding BookmarkNavigationNoticeVisibility}",
            Attribute(notice, "Visibility"));
        Assert.Equal(
            "Polite",
            Attribute(notice, "AutomationProperties.LiveSetting"));

        XElement list = Assert.Single(
            xaml.Descendants(),
            element =>
                Attribute(
                    element,
                    "AutomationProperties.AutomationId")
                    == "ComicReaderBookmarkList");
        Assert.Equal("ComicBookmarkList", Attribute(list, "Name"));
        Assert.Equal(
            "{Binding VisibleBookmarks}",
            Attribute(list, "ItemsSource"));
        Assert.Equal(
            "{Binding SelectedBookmark, Mode=TwoWay}",
            Attribute(list, "SelectedItem"));

        string codeBehind = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "_subscribed.ReadingBookmarkNavigationTargetSelected +=",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(_subscribed, sender)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(sender.SelectedBookmark, target)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "sender.VisibleBookmarks.Any(item =>",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "ComicBookmarkList.ScrollIntoView(target);",
            codeBehind,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ComicBookmarkList.Focus(",
            codeBehind,
            StringComparison.Ordinal);

        foreach (string culture in new[] { "en-US", "zh-Hans" })
        {
            XDocument resources = XDocument.Load(Source(
                "Strings",
                culture,
                "Resources.resw"));
            string[] names = resources.Descendants()
                .Where(element => element.Name.LocalName == "data")
                .Select(element =>
                    Attribute(element, "name") ?? string.Empty)
                .ToArray();
            foreach (string key in new[]
            {
                "ComicReaderPreviousBookmark",
                "ComicReaderNextBookmark",
                "ComicReaderBookmarkNavigationHelp",
                "ComicReaderBookmarkSelectionPositionFormat",
                "ComicReaderBookmarkDraftBlocksNavigation",
                "ComicReaderBookmarkUnavailableNavigation"
            })
            {
                Assert.Contains(key, names);
            }
        }
    }

    [Fact]
    public void Continuous_primary_page_uses_the_real_viewport_center()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Guid third = Guid.NewGuid();
        ContinuousPageBounds[] pages =
        [
            new(first, -180, 300),
            new(second, 120, 260),
            new(third, 380, 180)
        ];

        Assert.Equal(
            second,
            NativeComicReaderControl.SelectContinuousPrimaryPage(
                pages,
                viewportHeight: 300));
        Assert.Null(
            NativeComicReaderControl.SelectContinuousPrimaryPage(
                pages,
                viewportHeight: 0));

        ContinuousPageBounds[] afterReverseScroll =
        [
            new(third, -40, 120),
            new(second, 80, 260),
            new(first, 340, 300)
        ];
        Assert.Equal(
            second,
            NativeComicReaderControl.SelectContinuousPrimaryPage(
                afterReverseScroll,
                viewportHeight: 300));
    }

    [Fact]
    public void Continuous_recycled_elements_rebind_and_unbind_by_original_identity()
    {
        var firstElement = new object();
        var secondElement = new object();
        Guid firstPage = Guid.NewGuid();
        Guid secondPage = Guid.NewGuid();
        var elementPages = new Dictionary<object, Guid>();
        var pageElements = new Dictionary<Guid, object>();

        NativeComicReaderControl.BindContinuousPageElement(
            firstElement,
            firstPage,
            elementPages,
            pageElements);
        Assert.Same(
            firstElement,
            pageElements[firstPage]);

        NativeComicReaderControl.BindContinuousPageElement(
            firstElement,
            secondPage,
            elementPages,
            pageElements);
        Assert.DoesNotContain(firstPage, pageElements.Keys);
        Assert.Same(
            firstElement,
            pageElements[secondPage]);

        NativeComicReaderControl.BindContinuousPageElement(
            secondElement,
            secondPage,
            elementPages,
            pageElements);
        Assert.Same(
            secondElement,
            pageElements[secondPage]);
        Assert.DoesNotContain(firstElement, elementPages.Keys);

        NativeComicReaderControl.UnbindContinuousPageElement(
            secondElement,
            elementPages,
            pageElements);
        Assert.Empty(elementPages);
        Assert.Empty(pageElements);
    }

    [Fact]
    public void Reading_direction_swaps_only_the_double_page_visual_columns()
    {
        Assert.Equal(
            0,
            NativeComicReaderControl.ResolvePageColumn(
                ComicReadingDirection.LeftToRight,
                isPrimary: true,
                hasCompanion: true));
        Assert.Equal(
            1,
            NativeComicReaderControl.ResolvePageColumn(
                ComicReadingDirection.LeftToRight,
                isPrimary: false,
                hasCompanion: true));
        Assert.Equal(
            1,
            NativeComicReaderControl.ResolvePageColumn(
                ComicReadingDirection.RightToLeft,
                isPrimary: true,
                hasCompanion: true));
        Assert.Equal(
            0,
            NativeComicReaderControl.ResolvePageColumn(
                ComicReadingDirection.RightToLeft,
                isPrimary: false,
                hasCompanion: true));
        Assert.Equal(
            0,
            NativeComicReaderControl.ResolvePageColumn(
                ComicReadingDirection.RightToLeft,
                isPrimary: true,
                hasCompanion: false));
    }

    [Fact]
    public void Fit_width_double_page_uses_equal_columns_and_each_page_aspect()
    {
        Assert.True(ComicPageFitWidthLayout.TryCalculate(
            viewportWidth: 1000,
            borderWidth: 2,
            primaryPixelWidth: 400,
            primaryPixelHeight: 800,
            companionPixelWidth: 300,
            companionPixelHeight: 900,
            includeCompanion: true,
            out ComicPageFitWidthLayoutResult layout));

        Assert.True(layout.HasCompanion);
        Assert.True(layout.Companion.HasValue);
        ComicPageFitWidthPageSize companion =
            layout.Companion.GetValueOrDefault();
        Assert.Equal(1000, layout.FrameWidth, 6);
        Assert.Equal(1493, layout.FrameHeight, 6);
        Assert.Equal(497, layout.Primary.Width, 6);
        Assert.Equal(497, companion.Width, 6);
        Assert.Equal(994, layout.Primary.Height, 6);
        Assert.Equal(1491, companion.Height, 6);
    }

    [Fact]
    public void Fit_width_tail_and_invalid_companion_use_full_primary_width()
    {
        Assert.True(ComicPageFitWidthLayout.TryCalculate(
            viewportWidth: 1000,
            borderWidth: 2,
            primaryPixelWidth: 400,
            primaryPixelHeight: 800,
            companionPixelWidth: 0,
            companionPixelHeight: 0,
            includeCompanion: true,
            out ComicPageFitWidthLayoutResult layout));

        Assert.False(layout.HasCompanion);
        Assert.Equal(1000, layout.FrameWidth, 6);
        Assert.Equal(1998, layout.FrameHeight, 6);
        Assert.Equal(998, layout.Primary.Width, 6);
        Assert.Equal(1996, layout.Primary.Height, 6);
    }

    [Fact]
    public void Fit_width_extreme_narrow_and_resize_remain_finite()
    {
        Assert.True(ComicPageFitWidthLayout.TryCalculate(
            viewportWidth: 3,
            borderWidth: 2,
            primaryPixelWidth: 100,
            primaryPixelHeight: 900,
            companionPixelWidth: 80,
            companionPixelHeight: 1200,
            includeCompanion: true,
            out ComicPageFitWidthLayoutResult narrow));
        Assert.True(narrow.FrameWidth > 0);
        Assert.True(narrow.FrameHeight > 0);
        Assert.True(narrow.Primary.Width > 0);
        Assert.True(narrow.Companion?.Width > 0);

        Assert.True(ComicPageFitWidthLayout.TryCalculate(
            viewportWidth: 1200,
            borderWidth: 2,
            primaryPixelWidth: 100,
            primaryPixelHeight: 900,
            companionPixelWidth: 80,
            companionPixelHeight: 1200,
            includeCompanion: true,
            out ComicPageFitWidthLayoutResult wide));
        Assert.True(wide.Primary.Width > narrow.Primary.Width);
        Assert.True(
            wide.Primary.Height > narrow.Primary.Height);
        Assert.True(wide.Companion.HasValue);
        Assert.True(narrow.Companion.HasValue);
        Assert.True(
            wide.Companion.Value.Height
            > narrow.Companion.Value.Height);
    }

    [Fact]
    public void Fit_width_rejects_invalid_viewport_and_primary_pixels()
    {
        Assert.False(ComicPageFitWidthLayout.TryCalculate(
            0,
            2,
            100,
            200,
            100,
            200,
            includeCompanion: true,
            out _));
        Assert.False(ComicPageFitWidthLayout.TryCalculate(
            1000,
            2,
            double.NaN,
            200,
            100,
            200,
            includeCompanion: true,
            out _));
    }

    [Theory]
    [InlineData(ComicReaderSessionMode.Reading, true, false, true)]
    [InlineData(ComicReaderSessionMode.Reading, false, true, true)]
    [InlineData(ComicReaderSessionMode.Reading, false, false, false)]
    [InlineData(ComicReaderSessionMode.Preview, true, false, false)]
    [InlineData(ComicReaderSessionMode.Editor, false, true, false)]
    public void Fit_width_is_limited_to_reading_single_or_double(
        ComicReaderSessionMode mode,
        bool single,
        bool doublePage,
        bool expected)
    {
        Assert.Equal(
            expected,
            NativeComicReaderControl.IsFitWidthEligible(
                mode,
                single,
                doublePage));
    }

    [Fact]
    public void Fit_width_restore_prefers_native_zoom_and_handles_invalid_values()
    {
        Assert.Equal(
            1.5,
            NativeComicReaderControl.ResolveFitWidthRestoreZoom(
                nativeZoomFactor: 1.5,
                viewModelZoomFactor: 1.25));
        Assert.Equal(
            1.25,
            NativeComicReaderControl.ResolveFitWidthRestoreZoom(
                nativeZoomFactor: double.NaN,
                viewModelZoomFactor: 1.25));
        Assert.Equal(
            1,
            NativeComicReaderControl.ResolveFitWidthRestoreZoom(
                nativeZoomFactor: double.PositiveInfinity,
                viewModelZoomFactor: double.NaN));
        Assert.Equal(
            3,
            NativeComicReaderControl.ResolveFitWidthRestoreZoom(
                nativeZoomFactor: 7,
                viewModelZoomFactor: 1));
        Assert.Equal(
            0.5,
            NativeComicReaderControl.ResolveFitWidthRestoreZoom(
                nativeZoomFactor: 0.1,
                viewModelZoomFactor: 0.25));
    }

    [Fact]
    public void Native_zoom_and_paged_resize_keep_the_actual_zoom_model()
    {
        Assert.True(
            NativeComicReaderControl.TryResolveNativeZoomUpdate(
                nativeZoomFactor: 1.7,
                viewModelZoomFactor: 1,
                fitWidthReading: false,
                synchronizingNativeZoom: false,
                out double nativeZoom));
        Assert.Equal(1.7, nativeZoom);
        Assert.False(
            NativeComicReaderControl.TryResolveNativeZoomUpdate(
                nativeZoomFactor: 1.7,
                viewModelZoomFactor: 1,
                fitWidthReading: true,
                synchronizingNativeZoom: false,
                out _));
        Assert.False(
            NativeComicReaderControl.TryResolveNativeZoomUpdate(
                nativeZoomFactor: 1.7,
                viewModelZoomFactor: 1,
                fitWidthReading: false,
                synchronizingNativeZoom: true,
                out _));

        Assert.True(NativeComicReaderControl.IsPagedResizeProtected(
            fitWidthReading: false,
            pagedReading: true,
            presentationConfirmed: true,
            hasPendingViewportRestore: false));
        Assert.False(NativeComicReaderControl.IsPagedResizeProtected(
            fitWidthReading: false,
            pagedReading: true,
            presentationConfirmed: true,
            hasPendingViewportRestore: true));
        Assert.False(NativeComicReaderControl.IsPagedResizeProtected(
            fitWidthReading: false,
            pagedReading: true,
            presentationConfirmed: false,
            hasPendingViewportRestore: false));
    }

    [Fact]
    public void Native_zoom_view_changed_is_wired_before_paged_resize_fit()
    {
        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        int viewChangedStart = code.IndexOf(
            "private void OnPageViewportViewChanged",
            StringComparison.Ordinal);
        int viewChangedEnd = code.IndexOf(
            "private void OnPageViewportUserInput",
            StringComparison.Ordinal);
        int sizeChangedStart = code.IndexOf(
            "private void OnPageViewportSizeChanged",
            StringComparison.Ordinal);
        int sizeChangedEnd = code.IndexOf(
            "private void OnPageImageOpened",
            StringComparison.Ordinal);
        Assert.True(
            viewChangedStart >= 0
            && viewChangedEnd > viewChangedStart
            && sizeChangedStart >= 0
            && sizeChangedEnd > sizeChangedStart,
            "Viewport event handlers are missing.");

        string viewChanged = code.Substring(
            viewChangedStart,
            viewChangedEnd - viewChangedStart);
        string sizeChanged = code.Substring(
            sizeChangedStart,
            sizeChangedEnd - sizeChangedStart);
        Assert.Contains(
            "SynchronizeNativeZoomFactor();",
            viewChanged,
            StringComparison.Ordinal);
        Assert.Contains(
            "_syncingNativeZoom",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsPagedResizeProtected(",
            sizeChanged,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ = FitPageToViewport();",
            sizeChanged,
            StringComparison.Ordinal);
        Assert.Contains(
            "else",
            sizeChanged,
            StringComparison.Ordinal);
        Assert.Contains(
            "ApplyZoom();",
            sizeChanged,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Fit_width_restore_captures_native_zoom_and_reapplies_it_on_mode_change()
    {
        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        int manualStart = code.IndexOf(
            "private void OnFitWidthChecked",
            StringComparison.Ordinal);
        int manualEnd = code.IndexOf(
            "private void OnFitWidthUnchecked",
            StringComparison.Ordinal);
        int automaticStart = code.IndexOf(
            "private void EnableFitWidthForReadingPositionRestore",
            StringComparison.Ordinal);
        int automaticEnd = code.IndexOf(
            "private void PublishReadingPageViewportOffset",
            StringComparison.Ordinal);
        int disableStart = code.IndexOf(
            "private void DisableFitWidth",
            StringComparison.Ordinal);
        int disableEnd = code.IndexOf(
            "private void SetFitWidthPresentation",
            StringComparison.Ordinal);
        int layoutStart = code.IndexOf(
            "private void ApplyReadingLayout",
            StringComparison.Ordinal);
        int layoutEnd = code.IndexOf(
            "private void ApplyCurrentPageImage",
            StringComparison.Ordinal);

        Assert.True(
            manualStart >= 0
            && manualEnd > manualStart
            && automaticStart >= 0
            && automaticEnd > automaticStart
            && disableStart >= 0
            && disableEnd > disableStart
            && layoutStart >= 0
            && layoutEnd > layoutStart,
            "Fit-width lifecycle methods are missing.");
        Assert.Contains(
            "CaptureFitWidthRestoreZoom(viewModel)",
            code.Substring(manualStart, manualEnd - manualStart),
            StringComparison.Ordinal);
        Assert.Contains(
            "CaptureFitWidthRestoreZoom(_subscribed)",
            code.Substring(automaticStart, automaticEnd - automaticStart),
            StringComparison.Ordinal);
        string manualExit = code.Substring(
            manualEnd,
            disableStart - manualEnd);
        Assert.Contains(
            "_subscribed.ZoomFactor = Math.Clamp(",
            manualExit,
            StringComparison.Ordinal);
        Assert.Contains(
            "ApplyZoom();",
            manualExit,
            StringComparison.Ordinal);
        Assert.Contains(
            "_pendingFitWidthZoomRestore",
            code.Substring(disableStart, disableEnd - disableStart),
            StringComparison.Ordinal);
        Assert.Contains(
            "_subscribed.ZoomFactor = Math.Clamp(",
            code.Substring(disableStart, disableEnd - disableStart),
            StringComparison.Ordinal);
        Assert.Contains(
            "ApplyPendingFitWidthZoomRestore(continuous);",
            code.Substring(
                layoutStart,
                layoutEnd - layoutStart),
            StringComparison.Ordinal);
        Assert.Contains(
            "PageViewport.ChangeView(",
            code.Substring(
                layoutStart,
                layoutEnd - layoutStart),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Fit_width_accessibility_name_is_mode_neutral_in_both_languages()
    {
        static string Value(string language) =>
            XDocument.Load(Source(
                "Strings",
                language,
                "Resources.resw"))
            .Descendants("data")
            .Single(element =>
                (string?)element.Attribute("name")
                    == "ComicReaderFitWidthToggle.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name")
            .Element("value")!
            .Value;

        string english = Value("en-US");
        Assert.Equal("Fit the page to the available width", english);
        Assert.False(english.Contains("single", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("适合宽度", Value("zh-Hans"));
    }

    [Fact]
    public void Reading_direction_controls_have_static_uia_contract_entries()
    {
        using JsonDocument manifest = JsonDocument.Parse(
            File.ReadAllText(Source(
                "..",
                "..",
                "tools",
                "ui-acceptance-contract",
                "stage5cc-uia-contract.json")));
        JsonElement entries = manifest.RootElement.GetProperty("entries");
        foreach ((string id, string nameZh, string nameEn) in new[]
        {
            (
                "ComicReaderReadingDirectionLeftToRight",
                "从左到右",
                "Left to right"),
            (
                "ComicReaderReadingDirectionRightToLeft",
                "从右到左",
                "Right to left"),
        })
        {
            JsonElement entry = Assert.Single(
                entries.EnumerateArray(),
                item => item.GetProperty("automationId").GetString() == id);
            Assert.Equal(
                "Controls/NativeComicReaderControl.xaml",
                entry.GetProperty("file").GetString());
            Assert.Equal(
                "RadioButton",
                entry.GetProperty("controlType").GetString());
            Assert.Equal(
                nameZh,
                entry.GetProperty("nameByLanguage")
                    .GetProperty("zh-Hans")
                    .GetString());
            Assert.Equal(
                nameEn,
                entry.GetProperty("nameByLanguage")
                    .GetProperty("en-US")
                    .GetString());
        }
    }

    [Fact]
    public void Reader_viewport_fits_images_and_drives_real_zoom()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement viewport = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ScrollViewer"
            && Attribute(element, "Name") == "PageViewport");
        XElement image = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Image"
            && Attribute(element, "Name") == "PageImage");

        Assert.Equal("Enabled", Attribute(viewport, "ZoomMode"));
        Assert.Equal("0.5", Attribute(viewport, "MinZoomFactor"));
        Assert.Equal("3", Attribute(viewport, "MaxZoomFactor"));
        Assert.Equal("Center", Attribute(viewport, "HorizontalContentAlignment"));
        Assert.Equal("Center", Attribute(viewport, "VerticalContentAlignment"));
        XElement navigation = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Grid"
            && Attribute(element, "Name") == "ReaderNavigationBar");
        Assert.Equal(
            "{Binding NavigationToolsVisibility}",
            Attribute(navigation, "Visibility"));
        Assert.Equal(
            "OnPageViewportSizeChanged",
            Attribute(viewport, "SizeChanged"));
        Assert.Equal("OnPageImageOpened", Attribute(image, "ImageOpened"));
        Assert.Null(Attribute(image, "Width"));
        Assert.Null(Attribute(image, "Height"));
        Assert.Contains(xaml.Descendants(), element =>
            element.Name.LocalName == "Grid"
            && Attribute(element, "Name") == "PerPageImageHost");
        XElement imageFrame = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Border"
            && Attribute(element, "Name") == "PageImageFrame");
        Assert.Equal("Center", Attribute(imageFrame, "HorizontalAlignment"));
        Assert.Equal("Center", Attribute(imageFrame, "VerticalAlignment"));
        Assert.Equal(
            "{ThemeResource CardBackgroundFillColorDefaultBrush}",
            Attribute(imageFrame, "Background"));
        Assert.Equal(
            "{ThemeResource CardStrokeColorDefaultBrush}",
            Attribute(imageFrame, "BorderBrush"));
        Assert.Equal("1", Attribute(imageFrame, "BorderThickness"));
        XElement viewportHost = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Border"
            && Attribute(element, "Name") == "PageViewportHost");
        Assert.Equal("Transparent", Attribute(viewportHost, "Background"));
        Assert.Equal("0", Attribute(viewportHost, "BorderThickness"));
        Assert.Equal("260", Attribute(viewportHost, "MinHeight"));

        XElement progress = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ProgressBar"
            && Attribute(element, "AutomationProperties.AutomationId")
                == "ComicReaderProgress");
        Assert.Equal("0", Attribute(progress, "Minimum"));
        Assert.Equal("1", Attribute(progress, "Maximum"));
        Assert.Equal(
            "{Binding PageProgressValue}",
            Attribute(progress, "Value"));
        Assert.Equal("PageProgressBar", Attribute(progress, "Name"));
        Assert.Equal("0", Attribute(progress, "Opacity"));
        Assert.Equal("False", Attribute(progress, "IsHitTestVisible"));
        XElement progressHost = Assert.IsType<XElement>(progress.Parent);
        Assert.Equal("Grid", progressHost.Name.LocalName);
        XElement progressTrack = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Grid"
            && Attribute(element, "Name") == "PageProgressTrack");
        Assert.Same(progressTrack, progressHost);
        XElement progressBorder = Assert.IsType<XElement>(progressTrack.Parent);
        Assert.Equal("Border", progressBorder.Name.LocalName);
        Assert.Equal(
            "1",
            Attribute(progressBorder, "BorderThickness"));
        Assert.Equal("2", Attribute(progressBorder, "Padding"));
        XElement progressLayer = Assert.IsType<XElement>(progressBorder.Parent);
        Assert.Equal("PageProgressLayer", Attribute(progressLayer, "Name"));
        Assert.Equal(
            "{Binding ReadingProgressVisibility}",
            Attribute(progressLayer, "Visibility"));
        Assert.Equal(
            "OnPageProgressTrackSizeChanged",
            Attribute(progressTrack, "SizeChanged"));
        Assert.Equal(
            "OnPageProgressTrackLoaded",
            Attribute(progressTrack, "Loaded"));
        XElement fill = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Border"
            && Attribute(element, "Name") == "PageProgressFill");
        Assert.Equal(
            "{ThemeResource AccentFillColorDefaultBrush}",
            Attribute(fill, "Background"));
        XElement marker = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Border"
            && Attribute(element, "Name") == "PageProgressMarker");
        Assert.Equal("Canvas", marker.Parent?.Name.LocalName);
        Assert.Null(Attribute(marker, "HorizontalAlignment"));
        Assert.Equal("False", Attribute(marker, "IsHitTestVisible"));
        Assert.Equal("Collapsed", Attribute(marker, "Visibility"));
        XElement bookmarks = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Expander"
            && Attribute(element, "Name") == "BookmarksExpander");
        Assert.Equal(
            "{Binding BookmarkToolsVisibility}",
            Attribute(bookmarks, "Visibility"));

        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "_activePageImage.Width = width;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_activePageImage.Height = height;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_activeManagedPageImage is BitmapSource bitmap",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "availableWidth / bitmap.PixelWidth",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageImageFrame.Width = width + 2;",
            code,
            StringComparison.Ordinal);
        Assert.Contains("ProgressTrackAdvance(", code, StringComparison.Ordinal);
        Assert.Contains(
            "PageProgressTrack.ActualWidth",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageProgressFill.Width = advance;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "Math.Min(\n            PageProgressMarkerPreferredWidth,\n            totalWidth);",
            code.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "Canvas.SetLeft(",
            code,
            StringComparison.Ordinal);
        Assert.Contains("PageViewport.ChangeView(", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Progress_marker_tracks_fill_end_and_clamps_both_edges()
    {
        MethodInfo method = typeof(NativeComicReaderControl).GetMethod(
            "ProgressTrackAdvance",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "Progress track geometry helper is missing.");
        static double At(MethodInfo method, double value) =>
            (double)(method.Invoke(
                null,
                [value, 4d, 100d])
                ?? throw new InvalidOperationException(
                    "Progress marker geometry result is missing."));

        Assert.InRange(At(method, 0d), 0d, 0d);
        Assert.InRange(At(method, 1d / 3d), 31.999d, 32.001d);
        Assert.InRange(At(method, 2d / 3d), 63.999d, 64.001d);
        Assert.InRange(At(method, 100d), 96d, 96d);
        Assert.InRange(
            (double)method.Invoke(null, [2d / 3d, 4d, 160d])!,
            103.999d,
            104.001d);
        Assert.InRange(
            (double)method.Invoke(null, [1d, 2d, 2d])!,
            0d,
            0d);
    }

    [Fact]
    public void Page_order_and_move_controls_are_grouped_without_horizontal_blind_scroll()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement expand = Assert.Single(xaml.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ComicReaderExpandButton");

        (string Id, string Command)[] orderActions =
        [
            ("ComicReaderMovePageUpButton", "{Binding MovePageUpCommand}"),
            ("ComicReaderMovePageDownButton", "{Binding MovePageDownCommand}"),
            ("ComicReaderNaturalOrderButton", "{Binding SetNaturalOrderCommand}"),
            ("ComicReaderSourceOrderButton", "{Binding SetSourceOrderCommand}"),
            ("ComicReaderUndoButton", "{Binding UndoCommand}"),
            ("ComicReaderRedoButton", "{Binding RedoCommand}"),
            ("ComicReaderSortNameAscendingButton",
                "{Binding SortByNameAscendingCommand}"),
            ("ComicReaderSortNameDescendingButton",
                "{Binding SortByNameDescendingCommand}"),
            ("ComicReaderSortTimeAscendingButton",
                "{Binding SortByTimeAscendingCommand}"),
            ("ComicReaderSortTimeDescendingButton",
                "{Binding SortByTimeDescendingCommand}")
        ];
        XElement[] orderButtons = orderActions.Select(action =>
            Assert.Single(xaml.Descendants(), element =>
                element.Name.LocalName == "Button"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId") == action.Id))
            .ToArray();

        for (int index = 0; index < orderActions.Length; index++)
        {
            Assert.Equal(
                orderActions[index].Command,
                Attribute(orderButtons[index], "Command"));
            Assert.False(IsInsideHorizontalBlindScroll(orderButtons[index]));
        }

        XElement orderGrid = Assert.Single(orderButtons
            .Select(button => button.Parent!)
            .Distinct());
        Assert.Equal("Grid", orderGrid.Name.LocalName);
        Assert.Equal("*,*", Attribute(orderGrid, "ColumnDefinitions"));
        Assert.Equal(
            "Auto,Auto,Auto,Auto,Auto",
            Attribute(orderGrid, "RowDefinitions"));
        AssertNonOverlappingGridFill(orderGrid, orderButtons, 5, 2);
        for (int row = 0; row < 5; row++)
        {
            (int Row, int Column, _, _) = GridPlacement(orderButtons[row * 2]);
            (int PairedRow, int PairedColumn, _, _) =
                GridPlacement(orderButtons[row * 2 + 1]);
            Assert.Equal(row, Row);
            Assert.Equal(row, PairedRow);
            Assert.Equal(0, Column);
            Assert.Equal(1, PairedColumn);
        }

        (string Id, string Command)[] targetActions =
        [
            ("ComicReaderMoveBeforeButton", "{Binding MoveBeforePageCommand}"),
            ("ComicReaderMoveAfterButton", "{Binding MoveAfterPageCommand}"),
            ("ComicReaderReverseSelectionButton",
                "{Binding ReverseSelectedPagesCommand}")
        ];
        XElement[] targetButtons = targetActions.Select(action =>
            Assert.Single(xaml.Descendants(), element =>
                element.Name.LocalName == "Button"
                && Attribute(
                    element,
                    "AutomationProperties.AutomationId") == action.Id))
            .ToArray();
        for (int index = 0; index < targetActions.Length; index++)
        {
            Assert.Equal(
                targetActions[index].Command,
                Attribute(targetButtons[index], "Command"));
            Assert.False(IsInsideHorizontalBlindScroll(targetButtons[index]));
        }

        XElement targetSelector = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ComboBox"
            && Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderMoveTargetSelector");
        XElement targetPanel = Assert.IsType<XElement>(targetSelector.Parent);
        XElement targetGrid = Assert.Single(targetButtons
            .Select(button => button.Parent!)
            .Distinct());
        Assert.Equal("StackPanel", targetPanel.Name.LocalName);
        Assert.True(Attribute(targetPanel, "Orientation") is null or "Vertical");
        Assert.Equal("Stretch", Attribute(targetSelector, "HorizontalAlignment"));
        Assert.False(IsInsideHorizontalBlindScroll(targetSelector));
        Assert.Same(targetPanel, targetGrid.Parent);
        Assert.Equal("*,*", Attribute(targetGrid, "ColumnDefinitions"));
        Assert.Equal("Auto,Auto", Attribute(targetGrid, "RowDefinitions"));
        AssertNonOverlappingGridFill(targetGrid, targetButtons, 2, 2);

        (int BeforeRow, int BeforeColumn, _, _) = GridPlacement(targetButtons[0]);
        (int AfterRow, int AfterColumn, _, _) = GridPlacement(targetButtons[1]);
        (int ReverseRow, int ReverseColumn, int ReverseRowSpan,
            int ReverseColumnSpan) = GridPlacement(targetButtons[2]);
        Assert.Equal(0, BeforeRow);
        Assert.Equal(0, BeforeColumn);
        Assert.Equal(0, AfterRow);
        Assert.Equal(1, AfterColumn);
        Assert.Equal(1, ReverseRow);
        Assert.Equal(0, ReverseColumn);
        Assert.Equal(1, ReverseRowSpan);
        Assert.Equal(2, ReverseColumnSpan);

        Assert.Equal("OnOpenEditorClick", Attribute(expand, "Click"));
    }

    [Fact]
    public void Inspector_exposes_separate_reading_and_editor_window_entries()
    {
        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));

        Assert.Contains("OpenEditorRequested?.Invoke", code,
            StringComparison.Ordinal);
        Assert.Contains("NotifyPageImageOpened(", code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "NotifyPageImageOpened(image.Source)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "image.ImageOpened += OnPerPageImageOpened;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "image.ImageFailed += OnPerPageImageFailed;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "image.EffectiveViewportChanged +=",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "{ IsHostVisible: true } imageRoot",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "xamlRoot.Changed += OnPagePresentationXamlRootChanged;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "current is not ScrollContentPresenter presenter",
            code,
            StringComparison.Ordinal);
        Assert.Contains(".TransformBounds(", code, StringComparison.Ordinal);
        Assert.Contains(
            "presentation.ManagedSource",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "bool bitmapReady = presentation.ManagedSource is BitmapSource",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PixelWidth: > 0",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PixelHeight: > 0",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "PerPageImageHost.Children.Any",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "HasEffectiveViewport",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "!ReferenceEquals(image, _activePageImage)",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ContentDialog", code,
            StringComparison.Ordinal);

        XDocument reader = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        Assert.Equal(
            "OnReaderPreviewKeyDown",
            Attribute(reader.Root!, "PreviewKeyDown"));
        Assert.Equal(3, reader.Descendants().Count(element =>
            Attribute(element, "Visibility")
                == "{Binding EditorToolsVisibility}"));
        XElement goToPage = Assert.Single(reader.Descendants(), element =>
            element.Name.LocalName == "Button"
            && Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderGoToPageButton");
        Assert.Equal(
            "{Binding EditorToolsVisibility}",
            Attribute(goToPage, "Visibility"));
        XElement readingStatus = Assert.Single(
            reader.Descendants(),
            element => Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderReadingStatus");
        Assert.Equal(
            "{Binding ReadingStatusVisibility}",
            Attribute(readingStatus, "Visibility"));
        Assert.Equal(
            "{Binding StatusMessage}",
            Attribute(readingStatus, "Text"));
        XElement sharedStatus = Assert.Single(
            reader.Descendants(),
            element => Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderStatus");
        Assert.Equal(
            "{Binding NonReadingStatusVisibility}",
            Attribute(sharedStatus, "Visibility"));

        XDocument window = XDocument.Load(Source(
            "Controls",
            "ComicEditorWindow.xaml"));
        Assert.Equal("Window", window.Root?.Name.LocalName);
        Assert.Contains(window.Descendants(), element =>
            element.Name.LocalName == "NativeComicReaderControl"
            && Attribute(element, "CanExpand") == "False");
        Assert.Contains(window.Descendants(), element =>
            element.Name.LocalName == "ScrollViewer"
            && Attribute(element, "VerticalScrollBarVisibility") == "Auto");
        XElement editorScroll = Assert.Single(window.Descendants(), element =>
            element.Name.LocalName == "ScrollViewer"
            && Attribute(element, "Name") == "EditorContentScroll");
        Assert.Equal(
            "OnEditorContentSizeChanged",
            Attribute(editorScroll, "SizeChanged"));
        XElement editorReader = Assert.Single(window.Descendants(), element =>
            element.Name.LocalName == "NativeComicReaderControl");
        Assert.Null(Attribute(editorReader, "PageViewportHeight"));

        string windowCode = File.ReadAllText(Source(
            "Controls",
            "ComicEditorWindow.xaml.cs"));
        Assert.Contains(
            "args.NewSize.Height - PageViewportVerticalReserveDip",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "MinimumPageViewportHeightDip",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "Activated += OnActivated;",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "WindowActivationState.Deactivated",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReaderControl.CancelPendingPageDrag();",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "bool showPointerCheckHud = false",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReaderControl.ConfigurePointerCheckHud(showPointerCheckHud);",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains("presenter.IsResizable = true;", windowCode,
            StringComparison.Ordinal);
        Assert.Contains("presenter.IsMaximizable = true;", windowCode,
            StringComparison.Ordinal);
        Assert.Contains("ComicReaderWindowTitleFormat", windowCode,
            StringComparison.Ordinal);
        Assert.Contains("WaitForActivatedAsync", windowCode,
            StringComparison.Ordinal);

        string pageCode = File.ReadAllText(Source(
            "Pages",
            "LibraryPage.xaml.cs"));
        Assert.Contains("OpenEditorRequested +=", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("ComicEditorTarget.Create(", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("volume.SourceVersionId", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("volume.SourceManifest.SourceSha256", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("_comicEditors.OpenAsync(", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("_comicEditors.OpenReaderAsync(", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("ComicReaderSessionMode.Reading", pageCode,
            StringComparison.Ordinal);
        Assert.Contains("OnComicReaderOpenClick", pageCode,
            StringComparison.Ordinal);

        XDocument library = XDocument.Load(Source(
            "Pages",
            "LibraryPage.xaml"));
        Assert.Contains(library.Descendants(), element =>
            element.Name.LocalName == "Button"
            && element.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value
                == "LibraryPageComicReaderOpenButton"
            && Attribute(element, "Click")
                == "OnComicReaderOpenClick");
        Assert.Contains(library.Descendants(), element =>
            element.Name.LocalName == "TextBlock"
            && element.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value
                == "LibraryPageComicReaderSavedPosition");

        string coordinatorCode = File.ReadAllText(Source(
            "Services",
            "ComicEditorWindowCoordinator.cs"));
        Assert.Contains("OpenReaderAsync(", coordinatorCode,
            StringComparison.Ordinal);
        Assert.Contains("ConfirmWindowActivatedAsync(", coordinatorCode,
            StringComparison.Ordinal);
        Assert.Contains("_active.SessionMode != sessionMode",
            coordinatorCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "ApplyCurrentPageImage();",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "HasVisiblePagePresentation(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            ".TransformBounds(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsEffectivelyVisible(",
            code,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Fit_width_is_a_reading_paged_toggle()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement toggle = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ToggleButton"
            && Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderFitWidthToggle");

        XElement parent = Assert.IsType<XElement>(toggle.Parent);
        Assert.Equal(
            "{Binding ReadingFitWidthVisibility}",
            Attribute(parent, "Visibility"));
        Assert.Equal("OnFitWidthChecked", Attribute(toggle, "Checked"));
        Assert.Equal("OnFitWidthUnchecked", Attribute(toggle, "Unchecked"));
        Assert.Equal(
            "适合宽度",
            Attribute(toggle, "Content"));
        XElement slider = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Slider"
            && Attribute(
                element,
                "AutomationProperties.AutomationId")
                == "ComicReaderZoomSlider");
        Assert.Equal("PagedZoomSlider", Attribute(slider, "Name"));
        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains(
            "sessionMode == ComicReaderSessionMode.Reading",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageImageFrame.VerticalAlignment = alignment",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_activePageImage.VerticalAlignment = alignment",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "companion.VerticalAlignment = alignment",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "DisableFitWidth(restoreZoom: true);",
            code,
            StringComparison.Ordinal);

        Assert.Contains(
            "_fitWidthReading",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PagedZoomSlider.IsEnabled = false;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageImageFrame.VerticalAlignment = alignment",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ComicPageFitWidthLayout.TryCalculate(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "GetFitWidthViewportWidth()",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageViewport.ViewportWidth",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageViewport.ZoomMode = enabled",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "? ZoomMode.Disabled",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            ": ZoomMode.Enabled",
            code,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Page_order_editor_uses_extended_selection_drag_keyboard_and_bounded_thumbnails()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement pageList = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ListView"
            && Attribute(element, "AutomationProperties.AutomationId")
                == "ComicReaderPageList");

        Assert.Equal("Extended", Attribute(pageList, "SelectionMode"));
        Assert.Null(Attribute(pageList, "CanDragItems"));
        Assert.Null(Attribute(pageList, "AllowDrop"));
        Assert.Null(Attribute(pageList, "DragItemsStarting"));
        Assert.Null(Attribute(pageList, "DragOver"));
        Assert.Null(Attribute(pageList, "Drop"));
        Assert.Equal("OnPageListKeyDown", Attribute(pageList, "KeyDown"));

        XElement thumbnail = Assert.Single(pageList.Descendants(), element =>
            element.Name.LocalName == "Image"
            && Attribute(element, "Source")?.Contains(
                "Thumbnail",
                StringComparison.Ordinal) == true);
        XElement pageRow = thumbnail.Parent!.Parent!;
        Assert.Equal(
            "OnPageThumbnailLoaded",
            Attribute(pageRow, "Loaded"));
        Assert.Equal(
            "OnPageThumbnailUnloaded",
            Attribute(pageRow, "Unloaded"));
        Assert.Equal("Transparent", Attribute(pageRow, "Background"));
        Assert.Null(Attribute(pageRow, "PointerPressed"));
        Assert.Equal(
            "{x:Bind AutomationId}",
            Attribute(pageRow, "AutomationProperties.AutomationId"));
        Assert.Equal(
            "{x:Bind AccessibleName, Mode=OneWay}",
            Attribute(pageRow, "AutomationProperties.Name"));
        XElement dropIndicator = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "Border"
            && Attribute(element, "Name") == "PageDropIndicator");
        Assert.Equal("False", Attribute(dropIndicator, "IsHitTestVisible"));
        Assert.Equal("Collapsed", Attribute(dropIndicator, "Visibility"));
        Assert.Equal(
            "{ThemeResource AccentFillColorDefaultBrush}",
            Attribute(dropIndicator, "Background"));

        XElement[] timeSorts = [.. xaml.Descendants().Where(element =>
            Attribute(element, "AutomationProperties.AutomationId")
                is "ComicReaderSortTimeAscendingButton"
                    or "ComicReaderSortTimeDescendingButton")];
        Assert.Equal(2, timeSorts.Length);
        Assert.All(timeSorts, timeSort =>
        {
            Assert.Equal(
                "{Binding CanSortByTime}",
                Attribute(timeSort, "IsEnabled"));
            Assert.Contains(
                "时间",
                Attribute(timeSort, "AutomationProperties.HelpText")
                    ?? string.Empty,
                StringComparison.Ordinal);
        });

        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        Assert.Contains("MovePagesBeforeOrAfterAsync(", code, StringComparison.Ordinal);
        Assert.DoesNotContain("StandardDataFormats.Text", code, StringComparison.Ordinal);
        Assert.DoesNotContain("DataPackageOperation", code, StringComparison.Ordinal);
        Assert.DoesNotContain("CanDragItems", code, StringComparison.Ordinal);
        Assert.Contains("PageList.AddHandler(", code, StringComparison.Ordinal);
        Assert.Contains(
            "UIElement.PointerPressedEvent",
            code,
            StringComparison.Ordinal);
        Assert.Contains("UIElement.PointerMovedEvent", code, StringComparison.Ordinal);
        Assert.Contains(
            "UIElement.PointerReleasedEvent",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "UIElement.PointerWheelChangedEvent",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "UIElement.PointerCaptureLostEvent",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "FindPageContainer(args.OriginalSource as DependencyObject)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageList.ItemFromContainer(container)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(PageList.ContainerFromItem(page), container)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "captureOwner.CapturePointer(pointer)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "owner?.PointerCaptures?.Any(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "owner.ReleasePointerCapture(pointer)",
            code,
            StringComparison.Ordinal);
        Assert.Contains("GetSystemMetricsForDpi(", code, StringComparison.Ordinal);
        Assert.Contains(
            "XamlRoot?.RasterizationScale",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "Point hostPoint = args.GetCurrentPoint(null).Position;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "UpdatePageDropIndicator(state, state.LastHostPoint)",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "SetPointerCheckHudState(\"wheel\")",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "TransformToVisual(PageList)\n            .Inverse",
            code.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "FindElementsInHostCoordinates",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "FindVisualDescendants<ListViewItem>(PageList)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageList.ContainerFromItem(page)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "double width = container.ActualWidth;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "double pointerX = hostPoint.X - hostOrigin.X;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PointerUpdateKind.LeftButtonPressed",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PointerUpdateKind.LeftButtonReleased",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ViewChanging += OnPageDragScrollViewChanging",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ViewChanged += OnPageDragScrollViewChanged",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "_pageDragScrollingViewers.Count == 0",
            code,
            StringComparison.Ordinal);
        Assert.Contains("_subscribed.IsBusy", code, StringComparison.Ordinal);
        Assert.Contains("WouldChangePageOrder(", code, StringComparison.Ordinal);
        Assert.Contains("SequenceEqual(current)", code, StringComparison.Ordinal);
        Assert.Contains(
            "IsWithinPageDragViewports(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryGetPageDragViewportBounds(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ScrollContentPresenter",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "FindViewerScrollBar(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"VerticalScrollBar\"",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"HorizontalScrollBar\"",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "FindVisualDescendantByName<ScrollContentPresenter>(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ExcludeScrollBar(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsVisibleScrollBar(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "RequiresPressedContainerForValidity = rowOwns;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "bool requirePressedContainer = !state.IsActive",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "IsPageListLineVisible(",
            code,
            StringComparison.Ordinal);
        Assert.Contains("_thumbnailRequests", code, StringComparison.Ordinal);
        Assert.Contains("request.Cancel();", code, StringComparison.Ordinal);
        Assert.Contains(
            "ThumbnailRequestOwnership.TryRemoveOwned(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "element.Tag as ThumbnailRequestHandle",
            code,
            StringComparison.Ordinal);
        Assert.Contains("request?.Page", code, StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(realized, element)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "request.Cancellation.Cancel();",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "nameof(ComicReaderViewModel.SelectionVersion)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageSelectionProjection.Apply(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ThumbnailCapacityAvailable",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ThumbnailDemandQueue<ComicPageItemViewModel>",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ResumeDeferredThumbnailRequests",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "GetKeyStateForCurrentThread(key)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "canceled-capture-lost",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(source, state.CaptureOwner)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "BorrowedCaptureLostDeferred",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "borrowed-capture-lost-await-up",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "leftStillPressed",
            code,
            StringComparison.Ordinal);
        Assert.Contains("press-context", code, StringComparison.Ordinal);
        Assert.Contains("press-busy", code, StringComparison.Ordinal);
        Assert.Contains("press-source", code, StringComparison.Ordinal);
        Assert.Contains("press-modifier", code, StringComparison.Ordinal);
        Assert.Contains(
            "CancelPageDrag(restoreSelection:\n            _pageDrag?.IsActive == true);",
            code.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "existing.PointerId == args.Pointer.PointerId",
            code,
            StringComparison.Ordinal);
        Assert.Contains("capture-other-owner", code, StringComparison.Ordinal);
        Assert.Contains("capture-stale-row", code, StringComparison.Ordinal);
        Assert.Contains(
            "active-row-borrowed",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "active-list-borrowed",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "active-viewport-borrowed",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "state.CaptureAcquired = !alreadyOwned;",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (!alreadyOwned && !captureOwner.CapturePointer(pointer))",
            code,
            StringComparison.Ordinal);
        Assert.Contains("released-scroll", code, StringComparison.Ordinal);
        Assert.Contains("released-context", code, StringComparison.Ordinal);
        Assert.Contains("active-no-target", code, StringComparison.Ordinal);
        Assert.Contains("active-drag-group", code, StringComparison.Ordinal);
        Assert.Contains("active-target-before", code, StringComparison.Ordinal);
        Assert.Contains("active-target-after", code, StringComparison.Ordinal);
        Assert.Contains("save-called", code, StringComparison.Ordinal);

        XElement pointerHud = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "TextBlock"
            && Attribute(element, "Name") == "ComicPointerCheckHud");
        Assert.Equal("False", Attribute(pointerHud, "IsHitTestVisible"));
        Assert.Equal("16", Attribute(pointerHud, "Height"));
        Assert.Equal("pointer-check: idle", Attribute(pointerHud, "Text"));
        Assert.Equal("NoWrap", Attribute(pointerHud, "TextWrapping"));
        Assert.Equal("Collapsed", Attribute(pointerHud, "Visibility"));
        XElement pageListPanel = Assert.Single(pageList.Ancestors()
            .Where(ancestor =>
                ancestor.Name.LocalName == "StackPanel")
            .Take(1));
        Assert.Same(pageListPanel, pointerHud.Parent);
        Assert.Contains(
            "PointerCheckSourceSha256",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"1B09263173078DACB4EBAC453C6EB1E70EE150112D3DAF797731D98FA02B00FD\"",
            code,
            StringComparison.Ordinal);

        string viewModel = File.ReadAllText(Source(
            "Pages",
            "ComicReaderViewModel.cs"));
        Assert.Contains(
            "MaximumQueuedThumbnailRequests = 16",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "MaximumCachedThumbnails = 32",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "ThumbnailCachePolicy.TouchAndTrim(",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "TouchCachedThumbnail(page);",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "ThumbnailDecodeMaxDimension = 128",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "await DrainThumbnailLoadsAsync(cancellationToken);",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "_thumbnailClosing = true;",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "RecordThumbnailCleanupFailure(content, error);",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "var stream = content.Content.AsRandomAccessStream();",
            viewModel,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "using var stream = content.Content.AsRandomAccessStream();",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "_thumbnailCleanupFailureContent",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "_sessionCleanupFailed",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "CancelThumbnailLoads();",
            viewModel,
            StringComparison.Ordinal);

        string coordinator = File.ReadAllText(Source(
            "Services",
            "ComicEditorWindowCoordinator.cs"));
        Assert.Contains(
            "IOwnedValidationChildMarkerSource? ownedValidationChildMarkerSource = null",
            coordinator,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"TRACEFOLD_COMIC_POINTER_CHECK\"",
            coordinator,
            StringComparison.Ordinal);
        Assert.Contains(
            "return new ComicEditorWindow(",
            coordinator,
            StringComparison.Ordinal);
        Assert.Contains(
            "showPointerCheckHud,",
            coordinator,
            StringComparison.Ordinal);
        Assert.Contains(
            "editor.ViewModel.SessionMode,",
            coordinator,
            StringComparison.Ordinal);
        Assert.Contains(
            "editor.ViewModel.StopAcceptingReadingPresentations",
            coordinator,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Old_thumbnail_completion_cannot_remove_newer_request_for_same_page()
    {
        using var oldRequest = new CancellationTokenSource();
        using var currentRequest = new CancellationTokenSource();
        var requests = new Dictionary<string, CancellationTokenSource>
        {
            ["page"] = currentRequest
        };

        Assert.False(ThumbnailRequestOwnership.TryRemoveOwned(
            requests,
            "page",
            oldRequest));
        Assert.Same(currentRequest, requests["page"]);

        Assert.True(ThumbnailRequestOwnership.TryRemoveOwned(
            requests,
            "page",
            currentRequest));
        Assert.False(requests.ContainsKey("page"));
    }

    [Fact]
    public void Thumbnail_cache_hit_promotes_page_before_next_eviction()
    {
        var cache = new LinkedList<string>();
        for (int index = 0; index < 32; index++)
        {
            ThumbnailCachePolicy.TouchAndTrim(
                cache,
                $"page-{index:D2}",
                32);
        }

        ThumbnailCachePolicy.TouchAndTrim(
            cache,
            "page-00",
            32);
        string[] evicted = ThumbnailCachePolicy.TouchAndTrim(
            cache,
            "page-32",
            32);

        Assert.Equal(new[] { "page-01" }, evicted);
        Assert.Contains("page-00", cache);
    }

    [Fact]
    public void More_than_32_stable_realized_pages_drain_without_eviction_feedback_loop()
    {
        string[] pages = Enumerable.Range(0, 40)
            .Select(index => $"page-{index:D2}")
            .ToArray();
        string[] sidebarPages = pages.Take(20).ToArray();
        string[] expandedPages = pages.Skip(20).ToArray();
        var sidebarDeferred = new ThumbnailDemandQueue<string>();
        var expandedDeferred = new ThumbnailDemandQueue<string>();
        var cache = new LinkedList<string>();
        foreach (string page in sidebarPages)
        {
            sidebarDeferred.Defer(page);
        }

        foreach (string page in expandedPages)
        {
            expandedDeferred.Defer(page);
        }

        int decodeCount = 0;
        while (sidebarDeferred.Count > 0 || expandedDeferred.Count > 0)
        {
            string[] pending = sidebarDeferred
                .Snapshot(_ => true)
                .Take(8)
                .Concat(expandedDeferred
                    .Snapshot(_ => true)
                    .Take(8))
                .ToArray();
            Assert.NotEmpty(pending);
            foreach (string page in pending)
            {
                decodeCount++;
                ThumbnailCachePolicy.TouchAndTrim(cache, page, 32);
                sidebarDeferred.Served(page);
                expandedDeferred.Served(page);
            }

            Assert.InRange(decodeCount, 1, pages.Length);
        }

        Assert.Equal(pages.Length, decodeCount);
        Assert.Equal(32, cache.Count);
        Assert.Empty(sidebarDeferred.Snapshot(_ => true));
        Assert.Empty(expandedDeferred.Snapshot(_ => true));
        Assert.DoesNotContain(pages[0], cache);
    }

    [Fact]
    public void Shared_page_demand_is_released_in_both_views_without_second_decode()
    {
        var sidebar = new ThumbnailDemandQueue<string>();
        var expanded = new ThumbnailDemandQueue<string>();
        var cache = new LinkedList<string>();
        sidebar.Defer("shared-page");
        expanded.Defer("shared-page");

        int decodeCount = 0;
        if (!cache.Contains("shared-page"))
        {
            decodeCount++;
            ThumbnailCachePolicy.TouchAndTrim(
                cache,
                "shared-page",
                32);
        }

        sidebar.Served("shared-page");
        foreach (string page in expanded.Snapshot(_ => true))
        {
            if (cache.Contains(page))
            {
                expanded.Served(page);
            }
        }

        Assert.Equal(1, decodeCount);
        Assert.Empty(sidebar.Snapshot(_ => true));
        Assert.Empty(expanded.Snapshot(_ => true));
    }

    private static string Source(params string[] relativeParts)
    {
        string relative = Path.Combine(
            new[] { DesktopRoot }.Concat(relativeParts).ToArray());
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string path = Path.Combine(current.FullName, relative);
            if (File.Exists(path))
            {
                return path;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            "Repository file is missing: " + relative);
    }

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute =>
            attribute.Name.LocalName == localName)?.Value;

    private static bool IsInsideHorizontalBlindScroll(XElement element) =>
        element.Ancestors().Any(ancestor =>
            ancestor.Name.LocalName == "ScrollViewer"
            && Attribute(ancestor, "HorizontalScrollMode") == "Enabled"
            && Attribute(ancestor, "VerticalScrollMode") == "Disabled");

    private static void AssertNonOverlappingGridFill(
        XElement grid,
        IReadOnlyCollection<XElement> children,
        int rowCount,
        int columnCount)
    {
        var occupied = new HashSet<(int Row, int Column)>();
        foreach (XElement child in children)
        {
            Assert.Same(grid, child.Parent);
            (int row, int column, int rowSpan, int columnSpan) =
                GridPlacement(child);
            Assert.InRange(row, 0, rowCount - 1);
            Assert.InRange(column, 0, columnCount - 1);
            Assert.InRange(rowSpan, 1, rowCount - row);
            Assert.InRange(columnSpan, 1, columnCount - column);

            for (int occupiedRow = row;
                 occupiedRow < row + rowSpan;
                 occupiedRow++)
            {
                for (int occupiedColumn = column;
                     occupiedColumn < column + columnSpan;
                     occupiedColumn++)
                {
                    string id = Attribute(
                        child,
                        "AutomationProperties.AutomationId")
                        ?? child.Name.LocalName;
                    Assert.True(
                        occupied.Add((occupiedRow, occupiedColumn)),
                        $"{id} overlaps grid cell "
                        + $"({occupiedRow},{occupiedColumn}).");
                }
            }
        }

        Assert.Equal(rowCount * columnCount, occupied.Count);
    }

    private static (int Row, int Column, int RowSpan, int ColumnSpan)
        GridPlacement(XElement element) =>
        (
            GridValue(element, "Grid.Row"),
            GridValue(element, "Grid.Column"),
            GridValue(element, "Grid.RowSpan", 1),
            GridValue(element, "Grid.ColumnSpan", 1)
        );

    private static int GridValue(
        XElement element,
        string name,
        int defaultValue = 0) =>
        int.Parse(
            Attribute(element, name)
                ?? defaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.CultureInfo.InvariantCulture);
}
