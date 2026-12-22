using System.Xml.Linq;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderStructureTests
{
    [Fact]
    public void Pdf_zoom_feedback_has_its_own_row_outside_the_horizontal_controls()
    {
        var page = XDocument.Load(Path.Combine(FindRepositoryRoot(), "apps", "media-desktop",
            "src", "TraceFold.Media.Desktop", "Pages", "LibraryPage.xaml"));
        XElement FindControl(string id) => page.Descendants().Single(
            element => (string?)element.Attribute("AutomationProperties.AutomationId") == id);

        var feedback = FindControl("LibraryEBookReaderZoomStatus");
        var feedbackRow = Assert.IsType<XElement>(feedback.Parent);
        var zoomControls = Assert.IsType<XElement>(
            FindControl("LibraryEBookReaderZoomFitPage").Parent);
        var toolbar = Assert.IsType<XElement>(zoomControls.Parent);
        Assert.Same(toolbar.Parent, feedbackRow.Parent);
        Assert.NotEqual((string?)zoomControls.Attribute("Grid.Row") ?? "0",
            (string?)feedbackRow.Attribute("Grid.Row") ?? "0");
        Assert.NotNull(feedback.Attribute("ToolTipService.ToolTip"));
    }

    [Fact]
    public void Ebook_bookmark_tools_default_to_compact_and_scroll_without_retaining_expansion()
    {
        string root = FindRepositoryRoot();
        XDocument page = XDocument.Load(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/LibraryPage.xaml"));
        XElement expander = page.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId")
            == "LibraryEBookReaderBookmarksExpander");
        Assert.Equal("Expander", expander.Name.LocalName);
        Assert.Equal("False", (string?)expander.Attribute("IsExpanded"));
        Assert.Equal("3", (string?)expander.Attribute("Grid.Row"));
        Assert.Equal("书签", (string?)expander.Attribute("Header"));
        Assert.Equal(
            "LibraryPageEBookReaderBookmarksExpander",
            (string?)expander.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml")));
        Assert.Null(expander.Attribute("MinHeight"));

        XElement scroller = Assert.Single(expander.Elements(), element =>
            element.Name.LocalName == "ScrollViewer");
        Assert.Equal("160", (string?)scroller.Attribute("MaxHeight"));
        Assert.Equal(
            "Auto",
            (string?)scroller.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal(
            "Enabled",
            (string?)scroller.Attribute("VerticalScrollMode"));
        Assert.Equal(
            "Disabled",
            (string?)scroller.Attribute("HorizontalScrollBarVisibility"));
        Assert.Null(scroller.Attribute("MinHeight"));
        foreach (string id in new[]
                 {
                     "LibraryEBookReaderBookmarkFilter",
                     "LibraryEBookReaderBookmarkFilterClear",
                     "LibraryEBookReaderBookmarkFilterSummary",
                     "LibraryEBookReaderBookmarkFilterNoMatches",
                     "LibraryEBookReaderBookmarkLabel",
                     "LibraryEBookReaderBookmarkAddButton",
                     "LibraryEBookReaderBookmarkPicker",
                     "LibraryEBookReaderBookmarkJumpButton",
                     "LibraryEBookReaderBookmarkDeleteButton",
                     "LibraryEBookReaderPreviousBookmarkButton",
                     "LibraryEBookReaderNextBookmarkButton",
                     "LibraryEBookReaderBookmarkSelectionPosition",
                     "LibraryEBookReaderBookmarkRenameLabel",
                     "LibraryEBookReaderBookmarkRenameButton",
                     "LibraryEBookReaderBookmarkEmpty",
                     "LibraryEBookReaderBookmarkNotice"
                 })
        {
            Assert.Single(scroller.Descendants(), element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == id);
        }

        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/LibraryPage.xaml.cs"));
        Assert.Contains(
            "nameof(EBookPdfReaderViewModel.IsOpen)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookReaderBookmarksExpander.IsExpanded = false;",
            codeBehind,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Library_page_exposes_selectable_epub_text_and_dynamic_navigation()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Pages",
            "LibraryPage.xaml"));
        string chinese = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Strings",
            "zh-Hans",
            "Resources.resw"));
        string english = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Strings",
            "en-US",
            "Resources.resw"));
        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Pages",
            "LibraryPage.xaml.cs"));
        string themeNotifications = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Reading",
            "EBookReaderSystemThemeNotifications.cs"));
        string visualTokens = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Styles",
            "VisualTokens.xaml"));

        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.Inspector.EpubTextReaderOpenVisibility",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.Inspector.EBookBookmarkSearchVisibility",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchPanel\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchBox\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookBookmarkSearch.Query, Mode=TwoWay",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookBookmarkSearch.SearchCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookBookmarkSearch.CancelCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookBookmarkSearch.ClearCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchStatus\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchResults\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookBookmarkSearchHitOpenClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchPreviewButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookBookmarkSearchHitPreviewClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Content=\"{x:Bind SelectionPreviewButtonText, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind SelectionPreviewText, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.Inspector.PdfReaderOpenVisibility",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind EBookReader.PageVisibility",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Source=\"{x:Bind EBookReader.PageImage",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "x:Name=\"EBookPdfScrollViewer\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "ViewChanged=\"OnEBookPdfViewChanged\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Key=\"Add\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Key=\"Subtract\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Key=\"Number0\"",
            xaml,
            StringComparison.Ordinal);
        foreach (string zoomId in new[]
                 {
                     "LibraryEBookReaderZoom100",
                     "LibraryEBookReaderZoom150",
                     "LibraryEBookReaderZoom200",
                     "LibraryEBookReaderZoomFitWidth",
                     "LibraryEBookReaderZoomFitPage",
                     "LibraryEBookReaderZoomReset",
                     "LibraryEBookReaderZoomValue",
                     "LibraryEBookReaderZoomStatus",
                     "LibraryEBookReaderPdfRotationLabel",
                     "LibraryEBookReaderPdfRotateLeft",
                     "LibraryEBookReaderPdfRotateRight",
                     "LibraryEBookReaderPdfRotationReset",
                     "LibraryEBookReaderPdfRotationValue"
                 })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{zoomId}\"",
                xaml,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "EBookPdfScrollViewer.ChangeView(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "PdfReaderZoomPolicy.NextHigher(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "PdfReaderZoomPolicy.NextLower(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "ApplyEBookPdfZoomSession(ticket, identity)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookPdfFitWidthClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookPdfFitPageClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "x:Name=\"EBookPdfPageBorder\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "x:Name=\"EBookPdfPageLayout\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "<Canvas",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "x:Name=\"EBookPdfPageImage\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "ImageOpened=\"OnEBookPdfPageImageOpened\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "ImageFailed=\"OnEBookPdfPageImageFailed\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookPdfRotateRightClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookPdfRotateLeftClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookPdfRotationResetClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookPdfScrollViewer.ViewportWidth",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookPdfPageBorder.ActualWidth",
            codeBehind,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "EBookPdfScrollViewer.ExtentWidth",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind EBookReader.ChapterVisibility",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "x:Name=\"EBookChapterText\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "FontSize=\"{x:Bind EBookReader.EpubFontSize, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.EpubFontSizeText, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.DecreaseEpubFontSizeCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.ResetEpubFontSizeCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.IncreaseEpubFontSizeCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.LiveSetting=\"Polite\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderDecreaseFontSizeButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderResetFontSizeButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderIncreaseFontSizeButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderPalette\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectedIndex=\"{x:Bind EBookReader.EpubReadingPaletteIndex, Mode=TwoWay}\"",
            xaml,
            StringComparison.Ordinal);
        foreach (string palette in new[]
                 {
                     "Application",
                     "White",
                     "Paper",
                     "Dark"
                 })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"LibraryEBookReaderPalette{palette}\"",
                xaml,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderSaveSettingsButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.SaveEpubReadingSettingsCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.EpubReadingSettingsNotice, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        foreach (string control in new[]
                 {
                     "Label",
                     "AddButton",
                     "Picker",
                     "JumpButton",
                     "DeleteButton",
                     "RenameLabel",
                     "RenameButton"
                 })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"LibraryEBookReaderBookmark{control}\"",
                xaml,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.AddBookmarkCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.JumpToBookmarkCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.DeleteBookmarkCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderPreviousBookmarkButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderNextBookmarkButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderBookmarkSelectionPosition\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.PreviousBookmarkCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.NextBookmarkCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.HelpText=\"{x:Bind EBookReader.BookmarkNavigationHelp, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.Name=\"{x:Bind EBookReader.PreviousBookmarkLabel, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.Name=\"{x:Bind EBookReader.NextBookmarkLabel, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.LiveSetting=\"Polite\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.Name=\"{x:Bind EBookReader.SelectedBookmarkPositionText, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.SelectedBookmarkPositionText, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "BookmarkNavigationNotice",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.RenameBookmarkCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "KeyDown=\"OnEBookReaderBookmarkRenameKeyDown\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectionChanged=\"OnEBookChapterTextSelectionChanged\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnEBookReaderBookmarkRenameKeyDown",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnEBookBookmarkSearchQuerySubmitted",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "RevalidateOpenRequestAsync(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchToggleButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchInspectorToggleButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind EBookBookmarkSearch.PanelVisibility, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchCloseButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookBookmarkSearchNotice\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookBookmarkSearchToggleClick\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Click=\"OnEBookBookmarkSearchCloseClick\"",
            xaml,
            StringComparison.Ordinal);
        int targetSynchronizationIndex = codeBehind.IndexOf(
            "LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(",
            StringComparison.Ordinal);
        int readerOpenIndex = codeBehind.IndexOf(
            "OpenSelectedEBookReaderAsync(",
            targetSynchronizationIndex,
            StringComparison.Ordinal);
        Assert.True(targetSynchronizationIndex >= 0);
        Assert.True(readerOpenIndex > targetSynchronizationIndex);
        Assert.Contains(
            "new LibraryGridSelectionSurface(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "OpenAtBookmarkAsync(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryProgrammaticSelection.CompleteOpenedResultAsync(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "bookmarkHit is not null",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryBeginOpen(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryPrepareTargetSelection(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryConfirmTargetSelection(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryBeginReaderOpen(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryReportOpened(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "UpdateLibraryContext(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryCaptureOpenContext(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "BatchSelectionUnsupported",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookBookmarkSearchBatchSelectionUnsupported",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnEBookChapterTextSelectionChanged",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryMapVerifiedSelection",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryMapRange",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderProgressNotice\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.ProgressNotice, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.AutomationId=\"LibraryEBookReaderRetryProgressSaveButton\"",
            xaml, StringComparison.Ordinal);
        Assert.Contains("Command=\"{x:Bind EBookReader.RetryProgressSaveCommand, Mode=OneWay}\"",
            xaml, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{x:Bind EBookReader.RetryProgressSaveVisibility, Mode=OneWay}\"",
            xaml, StringComparison.Ordinal);
        Assert.Contains("重试保存当前电子书的阅读位置", chinese, StringComparison.Ordinal);
        Assert.Contains("Retry saving the current reading position", english, StringComparison.Ordinal);
        Assert.Contains(
            "书签随空间数据库一起备份和恢复",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "书签名称已更新",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "Bookmark renamed",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "文本选区",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "text selection",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderChapterSearchBox\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.EpubSearchQuery, Mode=TwoWay",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.FindPreviousEpubChapterMatchCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.FindNextEpubChapterMatchCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.ClearEpubChapterSearchCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.EpubSearchNotice",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderBookSearchBox\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.EpubBookSearchQuery, Mode=TwoWay",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.SearchEpubBookCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.ClearEpubBookSearchCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderBookSearchResults\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectedItem=\"{x:Bind EBookReader.SelectedEpubBookSearchHit, Mode=TwoWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.OpenEpubBookSearchHitCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderBookSearchReturnButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.ReturnToEpubChapterBeforeSearchCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderBookSearchReturnNotice\"",
            xaml,
            StringComparison.Ordinal);
        XDocument searchDocument = XDocument.Parse(xaml);
        XElement returnButton = searchDocument.Descendants().Single(
            element =>
                element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == "LibraryEBookReaderBookSearchReturnButton");
        XElement returnContainer =
            Assert.IsType<XElement>(returnButton.Parent);
        XElement returnNotice = searchDocument.Descendants().Single(
            element =>
                element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == "LibraryEBookReaderBookSearchReturnNotice");
        Assert.Equal("StackPanel", returnContainer.Name.LocalName);
        Assert.DoesNotContain(returnNotice, returnContainer.Descendants());
        Assert.Equal(
            "{x:Bind EBookReader.EpubSearchReturnNoticeVisibility, Mode=OneWay}",
            returnNotice.Attribute("Visibility")?.Value);
        Assert.Contains(
            "MaxLength=\"128\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "x:Name=\"EBookChapterScrollViewer\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "MaxHeight=\"520\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsReadOnly=\"True\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Content=\"{x:Bind EBookReader.PreviousNavigationText",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Content=\"{x:Bind EBookReader.NextNavigationText",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "ItemsSource=\"{x:Bind EBookReader.TableOfContents",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.JumpToTableOfContentsCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookChapterText.Select(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookChapterText.GetRectFromCharacterIndex",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookChapterText.StartBringIntoView",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "nameof(EBookPdfReaderViewModel.EpubFontSize)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "nameof(EBookPdfReaderViewModel.EpubReadingPalette)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "SubscribeEBookSystemThemeNotifications(lifetimeGeneration);",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "ThemeSettings.CreateForWindowId(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "environment.AppWindowId",
            codeBehind,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ".Changed +=",
            themeNotifications,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ".Changed -=",
            themeNotifications,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookReaderPaletteBrushState",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "_epubPaletteBrushState.ApplyAt(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "UIColorType.Background",
            themeNotifications,
            StringComparison.Ordinal);
        Assert.Contains(
            "_settings.ColorValuesChanged",
            themeNotifications,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnSourceChanged",
            themeNotifications,
            StringComparison.Ordinal);
        Assert.Contains(
            "QueueEpubReadingPalette(long lifetimeGeneration)",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "lifetimeGeneration == 0",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryEBookReaderHighContrastReadFailed",
            themeNotifications,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "AccessibilitySettings",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookChapterText.ActualThemeChanged",
            codeBehind,
            StringComparison.Ordinal);
        foreach (string probe in new[]
                 {
                     "EBookPaletteDefaultNormalProbe",
                     "EBookPaletteDefaultPointerOverProbe",
                     "EBookPaletteDefaultFocusedProbe",
                     "EBookPaletteDefaultDisabledProbe"
                 })
        {
            Assert.Contains(
                $"x:Name=\"{probe}\"",
                xaml,
                StringComparison.Ordinal);
            Assert.Contains(
                probe,
                codeBehind,
                StringComparison.Ordinal);
        }
        foreach (string resourceKey in new[]
                 {
                     "TextControlBackground",
                     "TextControlBackgroundPointerOver",
                     "TextControlBackgroundFocused",
                     "TextControlBackgroundDisabled",
                     "TextControlForeground",
                     "TextControlForegroundPointerOver",
                     "TextControlForegroundFocused",
                     "TextControlForegroundDisabled"
                 })
        {
            Assert.Contains(
                $"{{ThemeResource {resourceKey}}}",
                xaml,
                StringComparison.Ordinal);
        }
        Assert.DoesNotContain(
            "EBookChapterText.Resources.Remove(",
            codeBehind,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "EBookChapterText.Resources[key] =",
            codeBehind,
            StringComparison.Ordinal);
        foreach (string resourceKey in new[]
                 {
                     "TextControlBackground",
                     "TextControlBackgroundPointerOver",
                     "TextControlBackgroundFocused",
                     "TextControlForeground",
                     "TextControlForegroundPointerOver",
                     "TextControlForegroundFocused"
                 })
        {
            Assert.Contains(
                $"\"{resourceKey}\"",
                codeBehind,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "TraceFoldEBookReaderWhiteBackgroundBrush",
            visualTokens,
            StringComparison.Ordinal);
        Assert.Contains(
            "TraceFoldEBookReaderPaperBackgroundBrush",
            visualTokens,
            StringComparison.Ordinal);
        Assert.Contains(
            "TraceFoldEBookReaderDarkBackgroundBrush",
            visualTokens,
            StringComparison.Ordinal);
        foreach (string brushKey in new[]
                 {
                     "TextControlBackground",
                     "TextControlBackgroundPointerOver",
                     "TextControlBackgroundFocused",
                     "TextControlBackgroundDisabled",
                     "TextControlForeground",
                     "TextControlForegroundPointerOver",
                     "TextControlForegroundFocused",
                     "TextControlForegroundDisabled"
                 })
        {
            Assert.Contains(
                $"<SolidColorBrush x:Key=\"{brushKey}\"",
                xaml,
                StringComparison.Ordinal);
        }
        Assert.DoesNotContain(
            "ResourceKey=\"TraceFoldEBookReaderTextControl",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderTocPicker\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderTocFilterInput\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.TableOfContentsFilterText, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "MaxLength=\"256\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsEnabled=\"{x:Bind EBookReader.CanFilterTableOfContents, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.ClearTableOfContentsFilterCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.TableOfContentsFilterSummary, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderTocNoMatches\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind EBookReader.TableOfContentsNoMatchesVisibility, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind IdentityText}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.Name=\"{x:Bind AccessibleName}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEBookReaderTocJumpButton.Content",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>跳到该章</value>",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEBookReaderTocJumpButton.Content",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>Go to chapter</value>",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEBookReaderTocFilterInput.PlaceholderText",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEBookReaderTocFilterClearButton.Content",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>清除筛选</value>",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEBookReaderTocFilterInput.PlaceholderText",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEBookReaderTocFilterClearButton.Content",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>Clear filter</value>",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEBookReaderNavigationInput\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind EBookReader.NavigationPositionText, Mode=TwoWay",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "KeyDown=\"OnEBookReaderNavigationPositionKeyDown\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind EBookReader.JumpToNavigationPositionCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "MaxLength=\"10\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEpubTextReaderOpenButton.Content",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>阅读章节文本</value>",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPageEpubTextReaderOpenButton.Content",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>Read chapter text</value>",
            english,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_position_recording_is_rechecked_after_publication()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Reading",
            "EBookPdfReaderViewModel.cs"));

        int publication = source.IndexOf(
            "PageImage = image;",
            StringComparison.Ordinal);
        int record = source.IndexOf(
            "_positionCache.Record(",
            publication,
            StringComparison.Ordinal);
        int persist = source.IndexOf(
            "PersistPublishedPositionAsync(",
            record,
            StringComparison.Ordinal);
        Assert.True(publication >= 0);
        Assert.True(record > publication);
        Assert.True(persist > record);
        string between = source[publication..record];
        Assert.Contains(
            "generation != Volatile.Read(ref _generation)",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "cancellationToken.IsCancellationRequested",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(_document, document)",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(_session, session)",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "session.EnsureActive();",
            between,
            StringComparison.Ordinal);

        Assert.Contains("allowRetryCurrent", source, StringComparison.Ordinal);
        Assert.Equal(
            2,
            CountOccurrences(
                source,
                "&& (!allowRetryCurrent || !CanRetry))"));
    }

    [Fact]
    public void Epub_anchor_notifications_are_rechecked_before_progress_commit()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Reading",
            "EBookPdfReaderViewModel.cs"));

        int anchor = source.IndexOf(
            "ApplyChapterAnchor(chapter, targetFragment);",
            StringComparison.Ordinal);
        int record = source.IndexOf(
            "_positionCache.Record(",
            anchor,
            StringComparison.Ordinal);
        Assert.True(anchor >= 0);
        Assert.True(record > anchor);
        string between = source[anchor..record];
        Assert.Contains(
            "IsCurrentPublishedSession(",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "generation",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "cancellationToken",
            between,
            StringComparison.Ordinal);
        Assert.Contains(
            "session.EnsureActive();",
            between,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Ebook_reader_dynamic_keys_exist_in_both_languages()
    {
        string root = FindRepositoryRoot();
        string[] keys =
        [
            "EBookReaderPdfOpening",
            "EBookReaderEpubOpening",
            "EBookReaderPagePositionFormat",
            "EBookReaderChapterPositionFormat",
            "EBookReaderPreviousPage",
            "EBookReaderNextPage",
            "EBookReaderPreviousChapter",
            "EBookReaderNextChapter",
            "EBookReaderChapterUnsupported",
            "EBookReaderChapterNoText",
            "EBookReaderChapterInvalid",
            "EBookReaderChapterBudget",
            "EBookReaderPdfZoomPercentFormat",
            "EBookReaderPdfZoomValueAccessibleFormat",
            "EBookReaderPdfZoomRejectedFormat",
            "EBookReaderPdfFitWidthAppliedFormat",
            "EBookReaderPdfFitWidthLimitedFormat",
            "EBookReaderPdfFitWidthFailedFormat",
            "EBookReaderPdfFitWidthUnavailable",
            "EBookReaderPdfFitPageAppliedFormat",
            "EBookReaderPdfFitPageLimitedFormat",
            "EBookReaderPdfFitPageFailedFormat",
            "EBookReaderPdfFitPageUnavailable",
            "EBookReaderPdfRotationAngleFormat",
            "EBookReaderPdfRotationAccessibleFormat",
            "EBookReaderPdfRotationHelpText",
            "EBookReaderPdfRotationResetHelpText",
            "EBookReaderPdfRotationUnavailable",
            "EBookReaderPdfRotationRestoreFailedFormat",
            "EBookReaderChapterSearchNoMatch",
            "EBookReaderChapterSearchMatchFormat",
            "EBookReaderChapterSearchLimitedFormat",
            "EBookReaderBookSearchSearching",
            "EBookReaderBookSearchNoMatchFormat",
            "EBookReaderBookSearchMatchFormat",
            "EBookReaderBookSearchLimitedSuffix",
            "EBookReaderBookSearchFailed",
            "EBookReaderBookSearchStaleResult",
            "EBookReaderBookSearchHitPositionFormat",
            "EBookReaderBookSearchHitAccessibleFormat",
            "EBookReaderBookSearchReturnActionFormat",
            "EBookReaderBookSearchReturnFailed",
            "EBookReaderBookSearchReturnSelectionUnavailable",
            "LibraryPageEBookReaderBookSearchHeading.Text",
            "LibraryPageEBookReaderBookSearchBox.Header",
            "LibraryPageEBookReaderBookSearchBox.PlaceholderText",
            "LibraryPageEBookReaderBookSearchBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookSearchButton.Content",
            "LibraryPageEBookReaderBookSearchButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookSearchClearButton.Content",
            "LibraryPageEBookReaderBookSearchClearButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookSearchHint.Text",
            "LibraryPageEBookReaderBookSearchOpenButton.Content",
            "LibraryPageEBookReaderBookSearchOpenButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookSearchReturnHint.Text",
            "LibraryPageEBookReaderBookSearchReturnButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "EBookReaderTocMissing",
            "EBookReaderTocInvalid",
            "EBookReaderTocNoSupportedTargets",
            "EBookReaderTocFragmentChapterOnly",
            "EBookReaderTocFragmentLocated",
            "EBookReaderTocFragmentUnavailable",
            "EBookReaderTocFilterCountFormat",
            "EBookReaderTocFilterTooLongFormat",
            "EBookReaderTocEntryIdentityFormat",
            "EBookReaderTocEntryAccessibleFormat",
            "LibraryPageEBookReaderTocFilterInput.PlaceholderText",
            "LibraryPageEBookReaderTocFilterInput.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderTocFilterClearButton.Content",
            "LibraryPageEBookReaderTocFilterClearButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderTocFilterSummary.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderTocNoMatches.Text",
            "LibraryPageEBookReaderFontSizeLabel.Text",
            "LibraryPageEBookReaderFontSizeValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoomLabel.Text",
            "LibraryPageEBookReaderZoomLabel.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoom100.Content",
            "LibraryPageEBookReaderZoom100.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoom150.Content",
            "LibraryPageEBookReaderZoom150.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoom200.Content",
            "LibraryPageEBookReaderZoom200.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoomFitWidth.Content",
            "LibraryPageEBookReaderZoomFitWidth.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoomFitPage.Content",
            "LibraryPageEBookReaderZoomFitPage.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoomReset.Content",
            "LibraryPageEBookReaderZoomReset.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderZoomValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPdfRotationLabel.Text",
            "LibraryPageEBookReaderPdfRotationLabel.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPdfRotateLeft.Content",
            "LibraryPageEBookReaderPdfRotateLeft.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPdfRotateRight.Content",
            "LibraryPageEBookReaderPdfRotateRight.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPdfRotationReset.Content",
            "LibraryPageEBookReaderPdfRotationReset.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPdfRotationValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderDecreaseFontSizeButton.Content",
            "LibraryPageEBookReaderDecreaseFontSizeButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderResetFontSizeButton.Content",
            "LibraryPageEBookReaderResetFontSizeButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderIncreaseFontSizeButton.Content",
            "LibraryPageEBookReaderIncreaseFontSizeButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPalette.Header",
            "LibraryPageEBookReaderPalette.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPaletteApplication.Content",
            "LibraryPageEBookReaderPaletteApplication.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPaletteWhite.Content",
            "LibraryPageEBookReaderPaletteWhite.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPalettePaper.Content",
            "LibraryPageEBookReaderPalettePaper.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderPaletteDark.Content",
            "LibraryPageEBookReaderPaletteDark.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderSearchHeading.Text",
            "LibraryPageEBookReaderSearchBox.Header",
            "LibraryPageEBookReaderSearchBox.PlaceholderText",
            "LibraryPageEBookReaderSearchBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderSearchPreviousButton.Content",
            "LibraryPageEBookReaderSearchPreviousButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderSearchNextButton.Content",
            "LibraryPageEBookReaderSearchNextButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderSearchClearButton.Content",
            "LibraryPageEBookReaderSearchClearButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderSearchHint.Text",
            "EBookReaderNavigationPageFormat",
            "EBookReaderNavigationChapterFormat",
            "EBookReaderNavigationPageAction",
            "EBookReaderNavigationChapterAction",
            "EBookReaderNavigationPageAccessibleFormat",
            "EBookReaderNavigationChapterAccessibleFormat",
            "EBookReaderNavigationInvalidFormat",
            "EBookReaderBookmarkSaved",
            "EBookReaderBookmarkDeleted",
            "EBookReaderBookmarkDeleteTitle",
            "EBookReaderBookmarkDeleteConfirmationFormat",
            "EBookReaderBookmarkDeleteConfirm",
            "EBookReaderBookmarkDeleteConflict",
            "EBookReaderBookmarkDeleteDialogName",
            "EBookReaderBookmarkUnavailable",
            "EBookReaderBookmarkFull",
            "EBookReaderBookmarkRefreshFailed",
            "EBookReaderBookmarkPersistenceFailed",
            "EBookReaderBookmarkAccessibleNameFormat",
            "EBookReaderPreviousBookmark",
            "EBookReaderNextBookmark",
            "EBookReaderBookmarkNavigationHelp",
            "EBookReaderBookmarkNavigationSelectionPositionFormat",
            "EBookBookmarkSearchHeading",
            "EBookBookmarkSearchPlaceholder",
            "EBookBookmarkSearchBoxAutomationName",
            "EBookBookmarkSearchAction",
            "EBookBookmarkSearchCancel",
            "EBookBookmarkSearchClear",
            "EBookBookmarkSearchInvalid",
            "EBookBookmarkSearchSearching",
            "EBookBookmarkSearchNoBookmarks",
            "EBookBookmarkSearchNoMatch",
            "EBookBookmarkSearchMatchFormat",
            "EBookBookmarkSearchLimitedSuffix",
            "EBookBookmarkSearchFailed",
            "EBookBookmarkSearchStale",
            "EBookBookmarkSearchTargetUnavailable",
            "EBookBookmarkSearchOpened",
            "EBookBookmarkSearchOpenedBookOnly",
            "EBookBookmarkSearchOpen",
            "EBookBookmarkSearchOpenAutomationNameFormat",
            "EBookBookmarkSearchHitAccessibleFormat",
            "EBookBookmarkSearchBookTitleMatch",
            "EBookBookmarkSearchLabelMatch",
            "EBookBookmarkSearchBothMatch",
            "EBookBookmarkSearchPdfPositionFormat",
            "EBookBookmarkSearchEpubPositionFormat",
            "EBookBookmarkSearchPreview",
            "EBookBookmarkSearchHidePreview",
            "EBookBookmarkSearchPreviewLoading",
            "EBookBookmarkSearchPreviewUnavailable",
            "EBookBookmarkSearchPreviewAccessibleFormat",
            "EBookBookmarkSearchHidePreviewAccessibleFormat",
            "EBookBookmarkSearchPreviewTextAccessibleFormat",
            "EBookBookmarkSearchBatchSelectionUnsupported",
            "LibraryPageEBookBookmarkSearchToggleButton.Content",
            "LibraryPageEBookBookmarkSearchToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText",
            "LibraryPageEBookBookmarkSearchInspectorToggleButton.Content",
            "LibraryPageEBookBookmarkSearchInspectorToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchInspectorToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText",
            "LibraryPageEBookBookmarkSearchCloseButton.Content",
            "LibraryPageEBookBookmarkSearchCloseButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchHeading.Text",
            "LibraryPageEBookBookmarkSearchBox.Header",
            "LibraryPageEBookBookmarkSearchBox.PlaceholderText",
            "LibraryPageEBookBookmarkSearchBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchButton.Content",
            "LibraryPageEBookBookmarkSearchButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchCancelButton.Content",
            "LibraryPageEBookBookmarkSearchCancelButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchClearButton.Content",
            "LibraryPageEBookBookmarkSearchClearButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookBookmarkSearchResults.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "EBookReaderProgressSaving",
            "EBookReaderProgressSaved",
            "EBookReaderProgressSaveFailed",
            "EBookReaderProgressRestoreFailed",
            "EBookReaderProgressRestoreInvalid",
            "LibraryPageEBookReaderBookmarksExpander.Header",
            "LibraryPageEBookReaderBookmarksExpander.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookmarksHeading.Text",
            "LibraryPageEBookReaderBookmarksPersistence.Text",
            "LibraryPageEBookReaderBookmarkLabel.PlaceholderText",
            "LibraryPageEBookReaderBookmarkLabel.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookmarkAddButton.Content",
            "LibraryPageEBookReaderBookmarkAddButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookmarkPicker.PlaceholderText",
            "LibraryPageEBookReaderBookmarkPicker.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookmarkJumpButton.Content",
            "LibraryPageEBookReaderBookmarkJumpButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookmarkDeleteButton.Content",
            "LibraryPageEBookReaderBookmarkDeleteButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "LibraryPageEBookReaderBookmarkEmpty.Text"
        ];
        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            string resources = File.ReadAllText(Path.Combine(
                root,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop",
                "Strings",
                language,
                "Resources.resw"));
            foreach (string key in keys)
            {
                Assert.Contains(
                    $"name=\"{key}\"",
                    resources,
                    StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Pdf_rotation_uses_real_canvas_geometry_and_session_guards()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml"));
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"));

        Assert.Contains(
            "<Canvas",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Canvas.Left=\"0\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Canvas.Top=\"0\"",
            xaml,
            StringComparison.Ordinal);
        foreach (string required in new[]
                 {
                     "PdfReaderRotationPolicy.TryCreateGeometry(",
                     "EBookPdfPageLayout.Width = geometry.Width;",
                     "EBookPdfPageLayout.Height = geometry.Height;",
                     "EBookPdfPageImage.Width = measurement.Width;",
                     "EBookPdfPageImage.Height = measurement.Height;",
                     "CenterX = measurement.Width / 2",
                     "CenterY = measurement.Height / 2",
                     "Rotation = geometry.Degrees",
                     "TranslateX = geometry.TranslateX",
                     "TranslateY = geometry.TranslateY",
                     "EBookPdfPageImage.RenderTransform = null;",
                     "EBookPdfPageLayout.Width = double.NaN;",
                     "EBookPdfScrollViewer.ChangeView(",
                     "PdfReaderRotationPolicy.ObserveView(",
                     "PdfReaderRotationPolicy.DecideAfterViewChange(",
                     "PdfReaderRotationPolicy.DecideAfterSettledView(",
                     "TryCompleteEBookPdfRotation(request)",
                     "ScheduleEBookPdfRotationSettlement(request);",
                     "MaximumEBookPdfRotationSettlementPasses",
                     "request.SettlementQueued",
                     "CancelEBookPdfRotationForUserGesture();",
                     "UIElement.KeyDownEvent",
                     "HandleEBookPdfRotationViewChanged();",
                     "IsEBookPdfRotationRequestCurrent(",
                     "_ebookPdfRotationRequestState.IsCurrent("
                 })
        {
            Assert.Contains(
                required,
                code,
                StringComparison.Ordinal);
        }
        Assert.DoesNotContain(
            "<Grid x:Name=\"EBookPdfPageLayout\"",
            xaml,
            StringComparison.Ordinal);

        int firstTargetCheck = code.IndexOf(
            "if (TryCompleteEBookPdfRotation(request))",
            StringComparison.Ordinal);
        int changeRequest = code.IndexOf(
            "bool changeAccepted =",
            StringComparison.Ordinal);
        int changeDecision = code.IndexOf(
            "PdfReaderRotationPolicy.DecideAfterViewChange(",
            changeRequest,
            StringComparison.Ordinal);
        int failedObservation = code.IndexOf(
            "FailEBookPdfRotation(request);",
            changeDecision,
            StringComparison.Ordinal);
        Assert.True(firstTargetCheck >= 0);
        Assert.True(changeRequest > firstTargetCheck);
        Assert.True(changeDecision > changeRequest);
        Assert.True(failedObservation > changeDecision);
        Assert.DoesNotContain(
            "if (!TryChangeEBookPdfRotationView(stableZoom))",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (_ebookPdfRotationMutationDepth > 0)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "width <= 0",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "height <= 0",
            code,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_first_visible_layout_remeasures_after_collapsed_image_publication()
    {
        string root = FindRepositoryRoot();
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        int propertyStart = code.IndexOf(
            "private void OnEBookReaderPropertyChanged(",
            StringComparison.Ordinal);
        int viewportChanged = code.IndexOf(
            "bool pdfViewportChanged =",
            propertyStart,
            StringComparison.Ordinal);
        Assert.True(propertyStart >= 0 && viewportChanged > propertyStart);
        string property = code[propertyStart..viewportChanged];
        int pageImageQueue = property.IndexOf(
            "QueueEBookPdfRotationLayoutUpdate();",
            StringComparison.Ordinal);
        int pageImageReset = property.IndexOf(
            "_ebookPdfRotationMeasurement = null;",
            StringComparison.Ordinal);
        Assert.True(pageImageReset >= 0 && pageImageQueue > pageImageReset);
        int pageBecameVisible = property.IndexOf(
            "bool pageBecameVisible =",
            StringComparison.Ordinal);
        Assert.True(pageBecameVisible > pageImageQueue && pageImageQueue >= 0);
        int visibleQueue = property.IndexOf(
            "QueueEBookPdfRotationLayoutUpdate();",
            pageBecameVisible,
            StringComparison.Ordinal);
        Assert.True(visibleQueue > pageBecameVisible);
        Assert.Contains(
            "nameof(EBookPdfReaderViewModel.PageVisibility)",
            property,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ebookReader.PageVisibility == Visibility.Visible",
            property,
            StringComparison.Ordinal);

        int ensureStart = code.IndexOf(
            "private bool TryEnsureEBookPdfRotationMeasurement(",
            StringComparison.Ordinal);
        int applyLayoutStart = code.IndexOf(
            "private void ApplyEBookPdfRotationLayout(",
            ensureStart,
            StringComparison.Ordinal);
        Assert.True(ensureStart >= 0 && applyLayoutStart > ensureStart);
        string ensure = code[ensureStart..applyLayoutStart];
        int canMeasure = ensure.IndexOf(
            "PdfReaderRotationLayoutPolicy.CanMeasure(",
            StringComparison.Ordinal);
        int clearTransform = ensure.IndexOf(
            "EBookPdfPageImage.RenderTransform = null;",
            StringComparison.Ordinal);
        int clearLayout = ensure.IndexOf(
            "EBookPdfPageLayout.Width = double.NaN;",
            StringComparison.Ordinal);
        Assert.True(
            canMeasure >= 0
            && clearTransform > canMeasure
            && clearLayout > clearTransform);
        foreach (string required in new[]
                 {
                     "IsLoaded,",
                     "_ebookReader.IsLoading,",
                     "_ebookReader.PageVisibility == Visibility.Visible,",
                     "EBookPdfScrollViewer.Visibility == Visibility.Visible,",
                     "IsEBookPdfRotationMeasurementCurrentCore(",
                     "double width = EBookPdfPageImage.ActualWidth;",
                     "double height = EBookPdfPageImage.ActualHeight;"
                 })
        {
            Assert.Contains(required, ensure, StringComparison.Ordinal);
        }

        int queueStart = code.IndexOf(
            "private void QueueEBookPdfRotationLayoutUpdate()",
            StringComparison.Ordinal);
        int queueAttemptStart = code.IndexOf(
            "private void QueueEBookPdfRotationLayoutAttempt(",
            queueStart,
            StringComparison.Ordinal);
        int currentStart = code.IndexOf(
            "private bool IsEBookPdfRotationLayoutRequestCurrent(",
            queueAttemptStart,
            StringComparison.Ordinal);
        int attemptStart = code.IndexOf(
            "private void ApplyEBookPdfRotationLayoutAttempt(",
            currentStart,
            StringComparison.Ordinal);
        int openedStart = code.IndexOf(
            "private void OnEBookPdfPageImageOpened(",
            attemptStart,
            StringComparison.Ordinal);
        Assert.True(
            queueStart >= 0
            && queueAttemptStart > queueStart
            && currentStart > queueAttemptStart
            && attemptStart > currentStart
            && openedStart > attemptStart);

        string queue = code[queueStart..queueAttemptStart];
        Assert.Contains(
            "_ebookPdfRotationLayoutRecovery.Begin();",
            queue,
            StringComparison.Ordinal);
        Assert.Contains(
            "failedPasses: 0",
            queue,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "DispatcherQueue.HasThreadAccess",
            queue,
            StringComparison.Ordinal);

        string queueAttempt = code[queueAttemptStart..currentStart];
        Assert.Contains(
            "DispatcherQueue.TryEnqueue(",
            queueAttempt,
            StringComparison.Ordinal);
        Assert.Contains(
            "DispatcherQueuePriority.Low",
            queueAttempt,
            StringComparison.Ordinal);
        Assert.Contains(
            "ApplyEBookPdfRotationLayoutAttempt(",
            queueAttempt,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "DispatcherQueue.HasThreadAccess",
            queueAttempt,
            StringComparison.Ordinal);

        string current = code[currentStart..attemptStart];
        foreach (string required in new[]
                 {
                     "_pageLifetimeGeneration",
                     "_subscribedEBookReaderPresentationGeneration",
                     "_ebookPdfRotationLayoutRecovery.IsCurrent(requestGeneration)",
                     "_ebookReader.IsOpen",
                     "_ebookReader.ActiveFormat == EBookFormat.Pdf"
                 })
        {
            Assert.Contains(required, current, StringComparison.Ordinal);
        }

        string attempt = code[attemptStart..openedStart];
        Assert.Contains(
            "_ebookReader.IsLoading",
            attempt,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ebookReader.PageVisibility != Visibility.Visible",
            attempt,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookPdfScrollViewer.Visibility != Visibility.Visible",
            attempt,
            StringComparison.Ordinal);
        int retry = attempt.IndexOf(
            "PdfReaderRotationLayoutPolicy.CanRetry(failedPasses)",
            StringComparison.Ordinal);
        int measure = attempt.IndexOf(
            "TryEnsureEBookPdfRotationMeasurement(",
            StringComparison.Ordinal);
        Assert.True(measure >= 0 && retry > measure);
        int measurementCurrent = attempt.IndexOf(
            "IsEBookPdfRotationMeasurementCurrent(measurement)",
            measure,
            StringComparison.Ordinal);
        int apply = attempt.IndexOf(
            "ApplyEBookPdfRotationLayout(",
            measurementCurrent,
            StringComparison.Ordinal);
        int settle = attempt.IndexOf(
            "EBookPdfPageBorder.UpdateLayout();",
            apply,
            StringComparison.Ordinal);
        int zoom = attempt.IndexOf(
            "QueueEBookPdfZoomSessionUpdate();",
            settle,
            StringComparison.Ordinal);
        Assert.True(
            measurementCurrent > measure
            && apply > measurementCurrent
            && settle > apply
            && zoom > settle);
        Assert.Contains(
            "_ebookPdfFitRequest is null",
            attempt,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ebookPdfRotationRequest is not null",
            attempt,
            StringComparison.Ordinal);

        int unloadedStart = code.IndexOf(
            "private async void OnUnloaded(",
            StringComparison.Ordinal);
        int unsubscribe = code.IndexOf(
            "UnsubscribeAppliedQuery();",
            unloadedStart,
            StringComparison.Ordinal);
        Assert.True(unloadedStart >= 0 && unsubscribe > unloadedStart);
        string unloaded = code[unloadedStart..unsubscribe];
        int unloadedCancel = unloaded.IndexOf(
            "_ebookPdfRotationLayoutRecovery.Cancel();",
            StringComparison.Ordinal);
        int unloadedClear = unloaded.IndexOf(
            "_ebookPdfRotationMeasurement = null;",
            StringComparison.Ordinal);
        Assert.True(unloadedCancel >= 0 && unloadedClear > unloadedCancel);

        int openedEnd = code.IndexOf(
            "private void OnEBookPdfPageImageFailed(",
            openedStart,
            StringComparison.Ordinal);
        string opened = code[openedStart..openedEnd];
        Assert.Contains(
            "QueueEBookPdfRotationLayoutUpdate();",
            opened,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "TryEnsureEBookPdfRotationMeasurement",
            opened,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_fit_width_uses_direct_layout_and_does_not_reset_or_false_report()
    {
        string root = FindRepositoryRoot();
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"));
        int start = code.IndexOf(
            "private void OnEBookPdfFitWidthClick",
            StringComparison.Ordinal);
        int end = code.IndexOf(
            "private void OnEBookPdfFitPageClick",
            start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string handler = code[start..end];

        Assert.Contains(
            "EBookPdfScrollViewer.ViewportWidth",
            handler,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookPdfPageBorder.ActualWidth",
            handler,
            StringComparison.Ordinal);
        Assert.Contains(
            "ShowEBookPdfFitWidthUnavailable()",
            handler,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (!RequestEBookPdfZoom(",
            handler,
            StringComparison.Ordinal);
        int measurement = handler.IndexOf(
            "PdfReaderZoomPolicy.TryFitWidth(",
            StringComparison.Ordinal);
        int viewMutation = handler.IndexOf(
            "RequestEBookPdfZoom(",
            StringComparison.Ordinal);
        Assert.True(
            measurement >= 0 && viewMutation > measurement,
            "Fit width must measure the current control before mutating its zoom.");
        Assert.Equal(
            1,
            handler.Split(
                "RequestEBookPdfZoom(",
                StringSplitOptions.None).Length - 1);
        Assert.Equal(
            2,
            code.Split(
                "EBookPdfScrollViewer.ChangeView(",
                StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain(
            "PdfReaderZoomPolicy.DefaultZoom",
            handler,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "EBookPdfScrollViewer.ExtentWidth",
            handler,
            StringComparison.Ordinal);
        Assert.Contains(
            "PdfReaderZoomPolicy.DoesScaleFitWidth(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ShowEBookPdfZoomRejected(\n                    EBookPdfScrollViewer.ZoomFactor);",
            code.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_fit_page_uses_both_unscaled_dimensions_and_real_confirmation()
    {
        string root = FindRepositoryRoot();
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"));
        int start = code.IndexOf(
            "private void OnEBookPdfFitPageClick",
            StringComparison.Ordinal);
        int end = code.IndexOf(
            "private void OnEBookPdfZoomResetClick",
            start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string handler = code[start..end];

        foreach (string required in new[]
                 {
                     "EBookPdfScrollViewer.ViewportWidth",
                     "EBookPdfScrollViewer.ViewportHeight",
                     "EBookPdfPageBorder.ActualWidth",
                     "EBookPdfPageBorder.ActualHeight",
                     "PdfReaderZoomPolicy.TryFitPage(",
                     "resetScrollToOrigin: true"
                 })
        {
            Assert.Contains(required, handler, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(
            "EBookPdfScrollViewer.ExtentWidth",
            handler,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "EBookPdfScrollViewer.ExtentHeight",
            handler,
            StringComparison.Ordinal);
        Assert.Contains(
            "PdfReaderZoomPolicy.DoesScaleFitPage(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "PdfReaderZoomPolicy.DoesPageBoundsFitViewport(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "TransformToVisual(EBookPdfScrollViewer)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            ".TransformBounds(new Rect(",
            code.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookPdfScrollViewer.HorizontalOffset",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "EBookPdfScrollViewer.VerticalOffset",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "resetScrollToOrigin ? 0d : null",
            code,
            StringComparison.Ordinal);
        int fastPathStart = handler.IndexOf(
            "bool alreadyComplete =",
            StringComparison.Ordinal);
        int requestAfterFastPath = handler.IndexOf(
            "if (!RequestEBookPdfZoom(",
            fastPathStart,
            StringComparison.Ordinal);
        Assert.True(
            fastPathStart >= 0 && requestAfterFastPath > fastPathStart);
        string fastPath = handler[
            fastPathStart..requestAfterFastPath];
        Assert.Contains(
            "CompleteEBookPdfFit(",
            fastPath,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "EBookPdfZoomStatus.Text =",
            fastPath,
            StringComparison.Ordinal);
        Assert.Contains(
            "UiTextKey.EBookReaderPdfFitPageLimitedFormat",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            ".ShouldReportFitPageLimited(",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "UiTextKey.EBookReaderPdfFitPageFailedFormat",
            code,
            StringComparison.Ordinal);
        Assert.Equal(
            2,
            code.Split(
                "EBookPdfScrollViewer.ChangeView(",
                StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void Rotated_pdf_replays_only_a_remembered_successful_fit_on_settled_geometry()
    {
        string root = FindRepositoryRoot();
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        foreach (string methodName in new[]
                 {
                     "OnEBookPdfFitWidthClick",
                     "OnEBookPdfFitPageClick"
                 })
        {
            int start = code.IndexOf(
                $"private void {methodName}",
                StringComparison.Ordinal);
            Assert.True(start >= 0);
            int end = code.IndexOf(
                "\n    private ",
                start + 1,
                StringComparison.Ordinal);
            Assert.True(end > start);
            string handler = code[start..end];
            foreach (string required in new[]
                     {
                         "TryCaptureEBookPdfFitPresentation(",
                         "EBookPdfPageBorder.UpdateLayout();",
                         "IsEBookPdfFitPresentationCurrent(",
                         "_ebookPdfZoomRetention.BeginFitZoom(",
                         "PdfReaderZoomPolicy.TryFit",
                         "disableAnimation: true",
                         "ScheduleEBookPdfFitSettlement(request);",
                         "CancelEBookPdfFitRequestIfCurrent("
                     })
            {
                Assert.Contains(
                    required,
                    handler,
                    StringComparison.Ordinal);
            }
            Assert.True(
                handler.IndexOf(
                    "EBookPdfPageBorder.UpdateLayout();",
                    StringComparison.Ordinal)
                < handler.IndexOf(
                    "PdfReaderZoomPolicy.TryFit",
                    StringComparison.Ordinal));
            Assert.True(
                handler.IndexOf(
                    "IsEBookPdfFitPresentationCurrent(",
                    StringComparison.Ordinal)
                < handler.IndexOf(
                    "RequestEBookPdfZoom(",
                    StringComparison.Ordinal));
        Assert.True(
            handler.IndexOf(
                "_ebookPdfZoomRetention.BeginFitZoom(",
                StringComparison.Ordinal)
            < handler.IndexOf(
                "RequestEBookPdfZoom(",
                StringComparison.Ordinal));
        Assert.DoesNotContain(
            "_ebookPdfZoomRetention.AcceptUserZoom(",
            handler,
            StringComparison.Ordinal);
        }

        int rotateStart = code.IndexOf(
            "private void RotateEBookPdfTo",
            StringComparison.Ordinal);
        int reapplyStart = code.IndexOf(
            "private void ReapplyEBookPdfFitAfterRotation",
            rotateStart,
            StringComparison.Ordinal);
        Assert.True(rotateStart >= 0 && reapplyStart > rotateStart);
        string rotate = code[rotateStart..reapplyStart];
        int captureCarry = rotate.IndexOf(
            "_ebookPdfFitCarry.CaptureCurrent(",
            StringComparison.Ordinal);
        int cancelOldFit = rotate.IndexOf(
            "CancelEBookPdfFitRequest(clearStatus: true)",
            StringComparison.Ordinal);
        Assert.True(captureCarry >= 0);
        Assert.True(captureCarry < cancelOldFit);
        Assert.Contains(
            "            fitCarry);",
            rotate,
            StringComparison.Ordinal);

        int completeRotation = code.IndexOf(
            "private bool TryCompleteEBookPdfRotation",
            StringComparison.Ordinal);
        int rotationSettlement = code.IndexOf(
            "private void ScheduleEBookPdfRotationSettlement",
            completeRotation,
            StringComparison.Ordinal);
        Assert.True(
            completeRotation >= 0
            && rotationSettlement > completeRotation);
        string completedRotation =
            code[completeRotation..rotationSettlement];
        Assert.Contains(
            "ReapplyEBookPdfFitAfterRotation(\n"
                + "                fitCarry,\n"
                + "                request.Generation,\n"
                + "                request.TargetDegrees);",
            completedRotation,
            StringComparison.Ordinal);

        int tryEnsure = code.IndexOf(
            "private bool TryEnsureEBookPdfRotationMeasurement",
            reapplyStart,
            StringComparison.Ordinal);
        Assert.True(tryEnsure > reapplyStart);
        string reapply = code[reapplyStart..tryEnsure];
        int settleLayout = reapply.IndexOf(
            "EBookPdfPageBorder.UpdateLayout();",
            StringComparison.Ordinal);
        int afterLayoutGuards = reapply.IndexOf(
            "_ebookPdfFitRequests.IsQuiescentAt(",
            settleLayout,
            StringComparison.Ordinal);
        int afterLayoutCarry = reapply.IndexOf(
            "_ebookPdfFitCarry.IsCurrent(",
            afterLayoutGuards,
            StringComparison.Ordinal);
        int geometryRequest = reapply.IndexOf(
            "PdfReaderZoomPolicy.TryFitWidth(",
            afterLayoutCarry,
            StringComparison.Ordinal);
        Assert.True(settleLayout >= 0);
        Assert.True(afterLayoutGuards > settleLayout);
        Assert.True(afterLayoutCarry > afterLayoutGuards);
        Assert.True(geometryRequest > afterLayoutCarry);
        Assert.Contains(
            "_ebookPdfRotationRequestState.IsCompletionCurrent(",
            reapply,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ebookReader.PdfRotationDegrees != rotationDegrees",
            reapply,
            StringComparison.Ordinal);
        Assert.Contains(
            "disableAnimation: true",
            reapply,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ebookPdfZoomRetention.BeginFitZoom(",
            reapply,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_ebookPdfZoomRetention.AcceptUserZoom(",
            reapply,
            StringComparison.Ordinal);
        int alreadyComplete = reapply.IndexOf(
            "bool alreadyComplete =",
            geometryRequest,
            StringComparison.Ordinal);
        int fitViewRequest = reapply.IndexOf(
            "RequestEBookPdfZoom(",
            alreadyComplete,
            StringComparison.Ordinal);
        Assert.True(alreadyComplete > geometryRequest);
        Assert.True(fitViewRequest > alreadyComplete);
        Assert.DoesNotContain(
            "FailEBookPdfRotation",
            reapply,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "TrySetPdfRotationDegrees",
            reapply,
            StringComparison.Ordinal);
        Assert.Equal(
            2,
            reapply.Split(
                "PdfReaderZoomPolicy.TryFit",
                StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void Pdf_fit_completion_and_settlement_survive_layout_reentry_without_false_success()
    {
        string root = FindRepositoryRoot();
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        int completeStart = code.IndexOf(
            "private void CompleteEBookPdfFit",
            StringComparison.Ordinal);
        int observeStart = code.IndexOf(
            "private void ObserveEBookPdfFit",
            completeStart,
            StringComparison.Ordinal);
        Assert.True(completeStart >= 0 && observeStart > completeStart);
        string complete = code[completeStart..observeStart];
        int claim = complete.IndexOf(
            "_ebookPdfFitRequests.TryClaimCompletion(",
            StringComparison.Ordinal);
        int layout = complete.IndexOf(
            "EBookPdfPageBorder.UpdateLayout();",
            claim,
            StringComparison.Ordinal);
        int layoutIdentity = complete.IndexOf(
            "CaptureEBookPdfZoomPresentationIdentity();",
            layout,
            StringComparison.Ordinal);
        int completionGuard = complete.IndexOf(
            "_ebookPdfFitRequests.IsCompletionCurrent(",
            layoutIdentity,
            StringComparison.Ordinal);
        int presentationGuard = complete.IndexOf(
            "IsEBookPdfFitPresentationCurrent(",
            completionGuard,
            StringComparison.Ordinal);
        int actualZoom = complete.IndexOf(
            "double zoom = EBookPdfScrollViewer.ZoomFactor;",
            presentationGuard,
            StringComparison.Ordinal);
        int confirmStable = complete.IndexOf(
            "_ebookPdfZoomRetention.ConfirmFitZoom(observedZoom);",
            actualZoom,
            StringComparison.Ordinal);
        int recordCarry = complete.IndexOf(
            "_ebookPdfFitCarry.RecordSuccessfulFit(",
            actualZoom,
            StringComparison.Ordinal);
        int publishStatus = complete.IndexOf(
            "EBookPdfZoomStatus.Text =",
            recordCarry,
            StringComparison.Ordinal);
        Assert.True(claim >= 0);
        Assert.True(layout > claim);
        Assert.True(layoutIdentity > layout);
        Assert.True(completionGuard > layoutIdentity);
        Assert.True(presentationGuard > completionGuard);
        Assert.True(actualZoom > presentationGuard);
        Assert.True(confirmStable > actualZoom);
        Assert.True(recordCarry > confirmStable);
        Assert.True(publishStatus > recordCarry);
        Assert.DoesNotContain(
            "_ebookPdfZoomRetention.AcceptUserZoom(",
            complete,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_ebookPdfZoomRetention.ObserveFinalVisibleZoom(",
            complete,
            StringComparison.Ordinal);
        Assert.Contains(
            "bool fits = observedZoomValid\n"
                + "            && targetZoomObserved\n"
                + "            && geometryFits;",
            complete,
            StringComparison.Ordinal);

        int settleStart = code.IndexOf(
            "private void SettleEBookPdfFit",
            StringComparison.Ordinal);
        int cancelStart = code.IndexOf(
            "private void CancelEBookPdfFitRequest(",
            settleStart,
            StringComparison.Ordinal);
        Assert.True(settleStart >= 0 && cancelStart > settleStart);
        string settle = code[settleStart..cancelStart];
        foreach (string required in new[]
                 {
                     "PdfReaderZoomPolicy.DecideAfterFitObservation(",
                     "request.ViewRequestsIssued",
                     "PdfReaderZoomPolicy.MaximumFitViewRequests",
                     "PdfReaderFitSettlementAction.Retry",
                     "disableAnimation: true",
                     "CompleteEBookPdfFit(request);"
                 })
        {
            Assert.Contains(
                required,
                settle,
                StringComparison.Ordinal);
        }

        int requestStart = code.IndexOf(
            "private bool RequestEBookPdfZoom",
            StringComparison.Ordinal);
        int viewChanged = code.IndexOf(
            "private void OnEBookPdfViewChanged",
            requestStart,
            StringComparison.Ordinal);
        Assert.True(requestStart >= 0 && viewChanged > requestStart);
        string request = code[requestStart..viewChanged];
        int manualCancel = request.IndexOf(
            "_ebookPdfFitCarry.CancelForManualZoom();",
            StringComparison.Ordinal);
        int viewMutation = request.IndexOf(
            "EBookPdfScrollViewer.ChangeView(",
            StringComparison.Ordinal);
        Assert.True(manualCancel >= 0 && viewMutation > manualCancel);
        Assert.Contains(
            "if (restoreIntentGeneration is null\n"
                + "            && !preserveFitRequest)",
            request,
            StringComparison.Ordinal);
        int acceptedZoomBranch = request.IndexOf(
            "&& !preserveFitRequest",
            viewMutation,
            StringComparison.Ordinal);
        Assert.True(acceptedZoomBranch > viewMutation);
        Assert.Contains(
            "_ebookPdfZoomRetention.AcceptUserZoom(target);",
            request[acceptedZoomBranch..],
            StringComparison.Ordinal);

        int cancelFitStart = code.IndexOf(
            "private void CancelEBookPdfFitRequest(",
            settleStart,
            StringComparison.Ordinal);
        int showFitStart = code.IndexOf(
            "private void ShowEBookPdfFitWidthUnavailable",
            cancelFitStart,
            StringComparison.Ordinal);
        Assert.True(
            cancelFitStart >= 0
            && showFitStart > cancelFitStart);
        string fitCancellation =
            code[cancelFitStart..showFitStart];
        Assert.Equal(
            2,
            fitCancellation.Split(
                "_ebookPdfZoomRetention.CancelPendingFitZoom();",
                StringSplitOptions.None).Length - 1);
        Assert.Contains(
            "if (!ReferenceEquals(\n"
                + "                _ebookPdfFitRequest,\n"
                + "                request))",
            fitCancellation,
            StringComparison.Ordinal);

        int pointerPressed = code.IndexOf(
            "private void OnEBookPdfZoomPointerPressed",
            StringComparison.Ordinal);
        int pointerWheel = code.IndexOf(
            "private void OnEBookPdfZoomPointerWheelChanged",
            pointerPressed,
            StringComparison.Ordinal);
        Assert.True(pointerPressed >= 0 && pointerWheel > pointerPressed);
        string pressed = code[pointerPressed..pointerWheel];
        Assert.Contains(
            "BeginEBookPdfPointerGesture();",
            pressed,
            StringComparison.Ordinal);
        string viewCode = code[viewChanged..code.IndexOf(
            "private void ObserveEBookPdfFinalStableZoom",
            viewChanged,
            StringComparison.Ordinal)];
        Assert.Contains(
            "_ebookPdfPointerGestureStartZoom",
            viewCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ebookPdfFitCarry.CancelForManualZoom();",
            viewCode,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_zoom_restore_is_ui_affine_and_reports_observed_zoom()
    {
        string root = FindRepositoryRoot();
        string code = File.ReadAllText(Path.Combine(
            root,
            "apps/media-desktop/src/TraceFold.Media.Desktop/"
                + "Pages/LibraryPage.xaml.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        int queueStart = code.IndexOf(
            "private void QueueEBookPdfZoomSessionUpdate",
            StringComparison.Ordinal);
        int captureStart = code.IndexOf(
            "void CaptureAndApply()",
            queueStart,
            StringComparison.Ordinal);
        int dispatcherCheck = code.IndexOf(
            "if (DispatcherQueue.HasThreadAccess)",
            captureStart,
            StringComparison.Ordinal);
        int applyStart = code.IndexOf(
            "private void ApplyEBookPdfZoomSession",
            dispatcherCheck,
            StringComparison.Ordinal);
        Assert.True(
            queueStart >= 0
            && captureStart > queueStart
            && dispatcherCheck > captureStart
            && applyStart > dispatcherCheck);

        string queuePrefix = code[queueStart..captureStart];
        Assert.DoesNotContain(
            "EBookPdfScrollViewer.",
            queuePrefix,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "CancelEBookPdfFitRequest(",
            queuePrefix,
            StringComparison.Ordinal);

        string capture = code[captureStart..applyStart];
        Assert.Contains(
            "CancelEBookPdfFitRequest();",
            capture,
            StringComparison.Ordinal);
        Assert.Contains(
            "CaptureEBookPdfZoomPresentationIdentity();",
            capture,
            StringComparison.Ordinal);
        Assert.Contains(
            "DispatcherQueue.TryEnqueue(CaptureAndApply);",
            capture,
            StringComparison.Ordinal);

        int updateStart = code.IndexOf(
            "private void UpdateEBookPdfZoomValue",
            applyStart,
            StringComparison.Ordinal);
        Assert.True(updateStart > applyStart);
        string apply = code[applyStart..updateStart];
        Assert.Contains(
            "_ebookPdfZoomRetention.TryBeginRestore(",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "restoreIntentGeneration:",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "MaximumEBookPdfZoomRestoreAttempts = 2",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryPrepareRestoreRetry(",
            code,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "UpdateEBookPdfZoomValue(zoom);",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "UpdateEBookPdfZoomValue(\n"
                + "            EBookPdfScrollViewer.ZoomFactor);",
            apply,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Ebook_bookmark_search_dependencies_are_registered_in_production()
    {
        string root = FindRepositoryRoot();
        string composition = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Composition",
            "DesktopCompositionRoot.cs"));
        string infrastructure = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Infrastructure",
            "DependencyInjection.cs"));

        Assert.Contains(
            "AddSingleton<EBookBookmarkSearchViewModel>",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "AddSingleton<IEBookReaderBookmarkSearch>",
            infrastructure,
            StringComparison.Ordinal);
        Assert.Contains(
            "IEBookReaderBookmarkDeleteConfirmationService",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "AddSingleton<EfEBookReaderBookmarkStore>();",
            infrastructure,
            StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(
                    current.FullName,
                    "apps",
                    "media-desktop",
                    "TraceFold.MediaDesktop.slnx")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException(
            "Repository root was not found.");
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int offset = 0;
        while ((offset = text.IndexOf(
                   value,
                   offset,
                   StringComparison.Ordinal)) >= 0)
        {
            count += 1;
            offset += value.Length;
        }
        return count;
    }
}
