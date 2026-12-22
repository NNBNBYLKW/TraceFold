using System.Xml.Linq;
using TraceFold.Media.Desktop.Controls;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Controls;

public sealed class ComicReaderPageRangeSelectionStructureTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Range_controls_are_in_editor_tools_and_keyboard_reachable()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement panel = Assert.Single(xaml.Descendants(), element =>
            element.Attribute(Xaml + "Name")?.Value
                == "PageRangeSelectionPanel");
        XElement editorTools = Assert.Single(panel.Ancestors(), element =>
            element.Name.LocalName == "StackPanel"
            && element.Attribute("Visibility")?.Value
                == "{Binding EditorToolsVisibility}");
        Assert.NotNull(editorTools);
        Assert.DoesNotContain(
            panel.Ancestors(),
            element => element.Name.LocalName == "ScrollViewer");
        Assert.Null(panel.Attribute("Width"));

        XElement startBox = Assert.Single(panel.Descendants(), element =>
            element.Name.LocalName == "TextBox"
            && element.Attribute(Xaml + "Name")?.Value
                == "PageRangeStartTextBox");
        XElement endBox = Assert.Single(panel.Descendants(), element =>
            element.Name.LocalName == "TextBox"
            && element.Attribute(Xaml + "Name")?.Value
                == "PageRangeEndTextBox");
        foreach ((XElement box, string inputBinding, string accessibleBinding) in new[]
        {
            (
                startBox,
                "{Binding PageRangeStartInput, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
                "{Binding PageRangeStartLabel}"),
            (
                endBox,
                "{Binding PageRangeEndInput, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
                "{Binding PageRangeEndLabel}")
        })
        {
            Assert.Null(box.Attribute("Width"));
            Assert.Equal("OnPageRangeInputKeyDown", box.Attribute("PreviewKeyDown")?.Value);
            Assert.Equal("OnPageRangeTextCompositionStarted",
                box.Attribute("TextCompositionStarted")?.Value);
            Assert.Equal("OnPageRangeTextCompositionEnded",
                box.Attribute("TextCompositionEnded")?.Value);
            Assert.Null(box.Attribute("TextChanged"));
            Assert.Equal(inputBinding, box.Attribute("Text")?.Value);
            Assert.Equal(accessibleBinding,
                box.Attribute("AutomationProperties.Name")?.Value);
            Assert.NotEqual("False", box.Attribute("IsTabStop")?.Value);
            Assert.Null(box.Attribute("IsEnabled"));
        }

        Assert.Equal(
            "ComicReaderPageRangeStartTextBox",
            startBox.Attribute("AutomationProperties.AutomationId")?.Value);
        Assert.Equal(
            "ComicReaderPageRangeEndTextBox",
            endBox.Attribute("AutomationProperties.AutomationId")?.Value);

        XElement apply = Assert.Single(panel.Descendants(), element =>
            element.Name.LocalName == "Button"
            && element.Attribute(Xaml + "Name")?.Value
                == "PageRangeApplyButton");
        Assert.Equal("OnPageRangeApplyClick", apply.Attribute("Click")?.Value);
        Assert.Equal(
            "ComicReaderPageRangeApplyButton",
            apply.Attribute("AutomationProperties.AutomationId")?.Value);
        Assert.Null(apply.Attribute("Command"));
        Assert.Equal("{Binding PageRangeApplyLabel}", apply.Attribute("Content")?.Value);
        Assert.Equal("{Binding PageRangeApplyLabel}",
            apply.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("Stretch", apply.Attribute("HorizontalAlignment")?.Value);
        Assert.NotEqual("False", apply.Attribute("IsTabStop")?.Value);

        XElement error = Assert.Single(panel.Descendants(), element =>
            element.Name.LocalName == "TextBlock"
            && element.Attribute(Xaml + "Name")?.Value
                == "PageRangeSelectionErrorText");
        Assert.Equal("Polite", error.Attribute("AutomationProperties.LiveSetting")?.Value);
        Assert.Equal(
            "ComicReaderPageRangeSelectionError",
            error.Attribute("AutomationProperties.AutomationId")?.Value);
        Assert.Equal("{Binding PageRangeSelectionError}", error.Attribute("Text")?.Value);
        Assert.Equal("{Binding PageRangeSelectionErrorVisibility}",
            error.Attribute("Visibility")?.Value);
        Assert.Equal("Wrap", error.Attribute("TextWrapping")?.Value);

        XDocument window = XDocument.Load(Source(
            "Controls",
            "ComicEditorWindow.xaml"));
        XElement scroll = Assert.Single(window.Descendants(), element =>
            element.Name.LocalName == "ScrollViewer"
            && element.Attribute(Xaml + "Name")?.Value == "EditorContentScroll");
        Assert.Equal("Disabled", scroll.Attribute("HorizontalScrollMode")?.Value);
        Assert.Equal("Enabled", scroll.Attribute("VerticalScrollMode")?.Value);
        Assert.Equal("Auto", scroll.Attribute("VerticalScrollBarVisibility")?.Value);
        Assert.Contains(scroll.Descendants(), element =>
            element.Name.LocalName == "NativeComicReaderControl");
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, true, true)]
    public void Range_apply_is_blocked_by_drag_or_drag_commit(
        bool hasPageDrag,
        bool dragCommitInProgress,
        bool dragCommitCancellationPending,
        bool expected)
    {
        Assert.Equal(
            expected,
            NativeComicReaderControl.IsPageRangeApplyBlockedByDrag(
                hasPageDrag,
                dragCommitInProgress,
                dragCommitCancellationPending));
    }

    [Fact]
    public void Range_application_is_explicit_and_guard_order_is_fail_closed()
    {
        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        string keyHandler = Slice(
            code,
            "private void OnPageRangeInputKeyDown(",
            "private bool TryApplyPageRangeSelectionFromInputs(");
        Assert.Contains("args.Handled", keyHandler, StringComparison.Ordinal);
        Assert.Contains("args.OriginalKey != VirtualKey.Enter", keyHandler, StringComparison.Ordinal);
        Assert.Contains("HasKeyboardNavigationModifier()", keyHandler, StringComparison.Ordinal);
        Assert.Contains("FocusManager.GetFocusedElement(root)", keyHandler, StringComparison.Ordinal);
        Assert.Contains("!ReferenceEquals(focused, textBox)", keyHandler, StringComparison.Ordinal);
        Assert.Contains("_pageRangeStartTextCompositionActive", keyHandler, StringComparison.Ordinal);
        Assert.Contains("_pageRangeEndTextCompositionActive", keyHandler, StringComparison.Ordinal);
        Assert.DoesNotContain("_readingPageTextCompositionActive", keyHandler, StringComparison.Ordinal);

        string apply = Slice(
            code,
            "private bool TryApplyPageRangeSelectionFromInputs(",
            "private void OnPageRangeTextCompositionStarted(");
        int dragGuard = apply.IndexOf(
            "IsPageRangeApplyBlockedByDrag(",
            StringComparison.Ordinal);
        int viewModelApply = apply.IndexOf(
            "viewModel.TryApplyPageRangeSelection()",
            StringComparison.Ordinal);
        int sync = apply.IndexOf(
            "SyncPageListSelection();",
            StringComparison.Ordinal);
        Assert.True(dragGuard >= 0 && viewModelApply > dragGuard && sync > viewModelApply);
        Assert.Contains("hasPageDrag: _pageDrag is not null", apply, StringComparison.Ordinal);
        Assert.Contains("dragCommitInProgress: _pageDragCommitInProgress", apply, StringComparison.Ordinal);
        Assert.Contains(
            "dragCommitCancellationPending:\n                    _pageDragCommitCancellation is not null",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "viewModel.PageRangeStartInput = PageRangeStartTextBox.Text;",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "viewModel.PageRangeEndInput = PageRangeEndTextBox.Text;",
            apply,
            StringComparison.Ordinal);

        string click = Slice(
            code,
            "private void OnPageRangeApplyClick(",
            "private void OnPageRangeInputKeyDown(");
        Assert.Contains("TryApplyPageRangeSelectionFromInputs();", click, StringComparison.Ordinal);
        Assert.DoesNotContain("async", click, StringComparison.Ordinal);

        string readingKey = Slice(
            code,
            "private async void OnReadingPageNumberKeyDown(",
            "private void OnReadingPageNumberTextChanged(");
        Assert.Contains("_readingPageTextCompositionActive", readingKey, StringComparison.Ordinal);
        Assert.DoesNotContain("_pageRange", readingKey, StringComparison.Ordinal);
    }

    [Fact]
    public void Range_sync_sets_primary_and_keeps_extended_selection_under_native_callback_guard()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement pageList = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ListView"
            && element.Attribute(Xaml + "Name")?.Value == "PageList");
        Assert.Equal("Extended", pageList.Attribute("SelectionMode")?.Value);
        Assert.Equal("OnPageSelectionChanged", pageList.Attribute("SelectionChanged")?.Value);
        Assert.Equal("OnPageListKeyDown", pageList.Attribute("KeyDown")?.Value);

        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        string selectionChanged = Slice(
            code,
            "private void OnPageSelectionChanged(",
            "private void SyncPageListSelection()");
        int nativeGuard = selectionChanged.IndexOf(
            "if (_syncingPageSelection)",
            StringComparison.Ordinal);
        int nativeForward = selectionChanged.IndexOf(
            "_subscribed.SetSelectedPages(",
            StringComparison.Ordinal);
        Assert.True(nativeGuard >= 0 && nativeForward > nativeGuard);

        string sync = Slice(
            code,
            "private void SyncPageListSelection()",
            "private void ApplyPageListSelectionProjection(");
        Assert.Contains("_syncingPageSelection = true;", sync, StringComparison.Ordinal);
        Assert.Contains("ApplyPageListSelectionProjection(selectedPages, primary);", sync, StringComparison.Ordinal);
        Assert.Contains("_syncingPageSelection = false;", sync, StringComparison.Ordinal);
        Assert.Contains("selected.Contains(selectedPrimary)", sync, StringComparison.Ordinal);

        string projection = Slice(
            code,
            "private void ApplyPageListSelectionProjection(",
            "private static ComicPageItemViewModel[] PageListSelectionOrder(");
        int selectedItem = projection.IndexOf(
            "PageList.SelectedItem = primary;",
            StringComparison.Ordinal);
        int selectedItems = projection.IndexOf(
            "PageSelectionProjection.Apply(",
            StringComparison.Ordinal);
        Assert.True(selectedItem >= 0 && selectedItems > selectedItem);
        Assert.Contains("PageList.SelectedItems,", projection, StringComparison.Ordinal);
        Assert.Contains("pageListOrder);", projection, StringComparison.Ordinal);

        string ordering = Slice(
            code,
            "private static ComicPageItemViewModel[] PageListSelectionOrder(",
            "private void OnPageListPointerPressed(");
        Assert.Contains("ordered[0] = primary;", ordering, StringComparison.Ordinal);
        Assert.Contains("if (!ReferenceEquals(page, primary))", ordering, StringComparison.Ordinal);

        string dragApply = Slice(
            code,
            "private void ApplyPageSelection(",
            "private static bool PageSelectionsEqual(");
        Assert.Contains("ApplyPageListSelectionProjection(ordered, primary);", dragApply, StringComparison.Ordinal);
        Assert.Contains("_syncingPageSelection = true;", dragApply, StringComparison.Ordinal);
    }

    [Fact]
    public void Range_selection_uses_linear_hash_sets_and_revalidates_current_page_ids()
    {
        string viewModel = File.ReadAllText(Source(
            "Pages",
            "ComicReaderViewModel.cs"));
        string setSelection = Slice(
            viewModel,
            "public void SetSelectedPages(",
            "public bool TryApplyPageRangeSelection()");
        Assert.Contains(
            "HashSet<ComicPageItemViewModel> currentPages = new(Pages.Count);",
            setSelection,
            StringComparison.Ordinal);
        Assert.Contains(
            "selectedPages.Where(currentPages.Contains).ToHashSet();",
            setSelection,
            StringComparison.Ordinal);
        Assert.Contains(
            "currentPages.Contains(MoveTargetPage)",
            setSelection,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ".Where(Pages.Contains)",
            setSelection,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Pages.LastOrDefault(",
            setSelection,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "!Pages.Contains(MoveTargetPage)",
            setSelection,
            StringComparison.Ordinal);

        string apply = Slice(
            viewModel,
            "public bool TryApplyPageRangeSelection()",
            "private bool TryGetCurrentEditorVolume(");
        Assert.Contains(
            "for (int index = 0; index < Pages.Count; index++)",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (page.PageId != currentVolume.DisplayPageIds[index])",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "new ComicPageItemViewModel[endPage - startPage + 1]",
            apply,
            StringComparison.Ordinal);
        Assert.Contains(
            "SetSelectedPages(range, range[0]);",
            apply,
            StringComparison.Ordinal);
        foreach (string forbidden in new[]
        {
            "_reading",
            "WriteAsync",
            "Navigate",
            "CommitCustomOrder",
            "Progress"
        })
        {
            Assert.DoesNotContain(forbidden, apply, StringComparison.Ordinal);
        }

        string guard = Slice(
            viewModel,
            "private bool TryGetCurrentEditorVolume(",
            "internal static bool TryParsePageRangeSelection(");
        foreach (string required in new[]
        {
            "_sessionMode != ComicReaderSessionMode.Editor",
            "|| IsBusy",
            "|| _sessionCleanupFailed",
            "|| IsHostStopSealed",
            "|| _session is null",
            "|| _pageRowsSession is null",
            "|| !ReferenceEquals(_pageRowsSession, _session)",
            "|| _verifiedEditorTargetVersion == 0",
            "|| Pages.Count != current.DisplayPageIds.Count"
        })
        {
            Assert.Contains(required, guard, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Range_panel_preserves_edit_undo_and_drag_routes()
    {
        XDocument xaml = XDocument.Load(Source(
            "Controls",
            "NativeComicReaderControl.xaml"));
        XElement pageList = Assert.Single(xaml.Descendants(), element =>
            element.Name.LocalName == "ListView"
            && element.Attribute(Xaml + "Name")?.Value == "PageList");
        Assert.Equal("Extended", pageList.Attribute("SelectionMode")?.Value);
        Assert.Equal("OnPageListKeyDown", pageList.Attribute("KeyDown")?.Value);
        Assert.Equal("OnPageSelectionChanged", pageList.Attribute("SelectionChanged")?.Value);

        string code = File.ReadAllText(Source(
            "Controls",
            "NativeComicReaderControl.xaml.cs"));
        string keyRoute = Slice(
            code,
            "private async void OnPageListKeyDown(",
            "private void OnReaderPreviewKeyDown(");
        Assert.Contains("await _subscribed.UndoCommand.ExecuteAsync(null)", keyRoute, StringComparison.Ordinal);
        Assert.Contains("await _subscribed.RedoCommand.ExecuteAsync(null)", keyRoute, StringComparison.Ordinal);
        Assert.Contains("ResolvePageListUndoRedoShortcut(", code, StringComparison.Ordinal);
        Assert.Contains("ReverseSelectedPagesCommand.CanExecute(null)", keyRoute, StringComparison.Ordinal);
        Assert.Contains("_pageDragCommitInProgress = true;", code, StringComparison.Ordinal);
        Assert.Contains("CommitPageDragAsync(", code, StringComparison.Ordinal);
        Assert.Contains("_pageDrag?.IsActive", code, StringComparison.Ordinal);
    }

    private static string Slice(
        string text,
        string startMarker,
        string endMarker)
    {
        int start = text.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing marker: {startMarker}");
        int end = text.IndexOf(
            endMarker,
            start + startMarker.Length,
            StringComparison.Ordinal);
        Assert.True(end > start, $"Missing marker after {startMarker}: {endMarker}");
        return text[start..end];
    }

    private static string Source(params string[] parts) =>
        Path.Combine(new[] { DesktopRoot() }.Concat(parts).ToArray());

    private static string DesktopRoot()
    {
        string? current = AppContext.BaseDirectory;
        while (current is not null)
        {
            string candidate = Path.Combine(
                current,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        throw new DirectoryNotFoundException(
            "The media-desktop source root was not found.");
    }
}
