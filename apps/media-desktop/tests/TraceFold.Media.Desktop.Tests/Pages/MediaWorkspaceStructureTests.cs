using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class MediaWorkspaceStructureTests
{
    [Fact]
    public void Inbox_uses_one_responsive_inspector_and_fixed_height_list_rows()
    {
        string xaml = File.ReadAllText(DesktopSource("Pages", "InboxPage.xaml"));
        XDocument document = XDocument.Parse(xaml);
        XElement host = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ResponsiveInspectorHost");
        Assert.Equal("WorkspaceHost", (string?)host.Attributes().FirstOrDefault(attribute =>
            attribute.Name.LocalName == "Name"));
        XElement list = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ListView"
            && (string?)element.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name") == "InboxGrid");
        XElement header = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "InboxListHeader");
        Assert.Equal("32,*,160,110", (string?)header.Attribute("ColumnDefinitions"));
        Assert.Equal("{StaticResource TraceFoldMediaListStyle}", (string?)list.Attribute("Style"));
        Assert.Equal("Disabled", (string?)list.Attribute("ScrollViewer.HorizontalScrollMode"));
        XElement row = Assert.Single(list.Descendants(), element =>
            element.Name.LocalName == "DataTemplate");
        Assert.Contains(row.DescendantsAndSelf(), element =>
            (string?)element.Attribute("ColumnDefinitions") == "32,*,160,110");
        Assert.Contains(row.DescendantsAndSelf(), element =>
            (string?)element.Attribute("Height") == "{StaticResource TraceFoldFileRowHeight}");
        Assert.Contains(row.DescendantsAndSelf(), element =>
            (string?)element.Attribute("AutomationProperties.Name") == "{x:Bind AccessibleName, Mode=OneWay}");
        Assert.DoesNotContain("ItemsWrapGrid", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Width=\"190\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("RowDefinitions=\"120,", xaml, StringComparison.Ordinal);

        foreach (string id in new[]
        {
            "InboxListHeader", "InboxInspectorOpenButton", "InboxInspectorCloseButton", "InboxInspectorHeading"
        })
        {
            AssertElementHasAccessibleName(xaml, id);
        }

        XElement heading = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "InboxInspectorHeading");
        Assert.DoesNotContain(heading.Ancestors(), element =>
            ((string?)element.Attribute("Visibility"))?.Contains(
                "InspectorVisibility", StringComparison.Ordinal) == true);

        Assert.Contains("Key=\"Escape\"", xaml, StringComparison.Ordinal);
        string code = File.ReadAllText(DesktopSource("Pages", "InboxPage.xaml.cs"));
        Assert.Contains("WorkspaceHost.CloseDrawer()", code, StringComparison.Ordinal);
        Assert.Contains("FocusSelectedInboxItem", code, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(args.ItemContainer, card.AccessibleName)",
            code, StringComparison.Ordinal);
        Assert.Contains(
            "ViewModel.StartAutomaticRefresh);",
            code,
            StringComparison.Ordinal);
        Assert.Contains("ViewModel.StopPageSessionAsync()", code, StringComparison.Ordinal);
        Assert.DoesNotContain("GridViewItem", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Taxonomy_uses_one_responsive_inspector_and_compact_buttons()
    {
        string xaml = File.ReadAllText(DesktopSource("Pages", "TaxonomyPage.xaml"));
        XDocument document = XDocument.Parse(xaml);
        XElement host = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ResponsiveInspectorHost");
        Assert.Equal("WorkspaceHost", (string?)host.Attributes().FirstOrDefault(attribute =>
            attribute.Name.LocalName == "Name"));
        Assert.DoesNotContain("ColumnDefinitions=\"176,12,*,12,320\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ColumnDefinitions=\"176,12,*\"", xaml, StringComparison.Ordinal);

        foreach (string id in new[]
        {
            "TaxonomyInspectorOpenButton", "TaxonomyInspectorCloseButton", "TaxonomyInspectorHeading"
        })
        {
            AssertElementHasAccessibleName(xaml, id);
        }

        XElement open = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "TaxonomyInspectorOpenButton");
        Assert.DoesNotContain(open.Ancestors(), element =>
            ((string?)element.Attribute("Visibility"))?.Contains(
                "InspectorVisibility", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(open.Ancestors(), element =>
            ((string?)element.Attribute("Body"))?.Contains(
                "SingleInspectorVisibility", StringComparison.Ordinal) == true);

        XElement heading = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "TaxonomyInspectorHeading");
        Assert.DoesNotContain(heading.Ancestors(), element =>
            ((string?)element.Attribute("Visibility"))?.Contains(
                "InspectorVisibility", StringComparison.Ordinal) == true);

        Assert.Contains("Key=\"Escape\"", xaml, StringComparison.Ordinal);
        string code = File.ReadAllText(DesktopSource("Pages", "TaxonomyPage.xaml.cs"));
        Assert.Contains("WorkspaceHost.CloseDrawer()", code, StringComparison.Ordinal);
        Assert.Contains("FocusSelectedTaxonomyItem", code, StringComparison.Ordinal);
        Assert.Contains("ListViewItem", code, StringComparison.Ordinal);
        Assert.DoesNotContain("GridViewItem", code, StringComparison.Ordinal);
        int loadedStart = code.IndexOf("private async void OnLoaded", StringComparison.Ordinal);
        int unloadedStart = code.IndexOf("private void OnUnloaded", StringComparison.Ordinal);
        Assert.True(loadedStart >= 0 && unloadedStart > loadedStart);
        Assert.Contains("UpdateInspectorButtonVisibility()",
            code[loadedStart..unloadedStart], StringComparison.Ordinal);
    }

    [Fact]
    public void Library_uses_one_responsive_inspector_and_fixed_height_list_rows()
    {
        string xaml = File.ReadAllText(DesktopSource("Pages", "LibraryPage.xaml"));
        XDocument document = XDocument.Parse(xaml);
        XElement host = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ResponsiveInspectorHost");
        Assert.Equal("WorkspaceHost", (string?)host.Attributes().FirstOrDefault(attribute =>
            attribute.Name.LocalName == "Name"));
        XElement list = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ListView"
            && (string?)element.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name") == "LibraryGrid");
        Assert.Equal("Extended", (string?)list.Attribute("SelectionMode"));
        XElement header = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "LibraryListHeader");
        Assert.Equal("32,*,160,150,70", (string?)header.Attribute("ColumnDefinitions"));
        Assert.Equal("{StaticResource TraceFoldMediaListStyle}", (string?)list.Attribute("Style"));
        Assert.Equal("Disabled", (string?)list.Attribute("ScrollViewer.HorizontalScrollMode"));
        XElement row = Assert.Single(list.Descendants(), element =>
            element.Name.LocalName == "DataTemplate");
        Assert.Contains(row.DescendantsAndSelf(), element =>
            (string?)element.Attribute("ColumnDefinitions") == "32,*,160,150,70");
        Assert.Contains(row.DescendantsAndSelf(), element =>
            (string?)element.Attribute("Height") == "{StaticResource TraceFoldFileRowHeight}");
        Assert.Contains(row.DescendantsAndSelf(), element =>
            (string?)element.Attribute("AutomationProperties.Name") == "{x:Bind AccessibleName, Mode=OneWay}");
        Assert.DoesNotContain("ItemsWrapGrid", list.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(document.Root!.DescendantsAndSelf(), element =>
            (string?)element.Attribute("Width") == "190");
        Assert.DoesNotContain("RowDefinitions=\"120,", xaml, StringComparison.Ordinal);

        foreach (string id in new[]
        {
            "LibraryListHeader", "LibraryInspectorOpenButton", "LibraryInspectorCloseButton",
            "LibraryInspectorHeading", "LibraryDisplayNameBox"
        })
        {
            AssertElementHasAccessibleName(xaml, id);
        }

        XElement heading = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "LibraryInspectorHeading");
        Assert.DoesNotContain(heading.Ancestors(), element =>
            ((string?)element.Attribute("Visibility"))?.Contains(
                "SelectionVisibility", StringComparison.Ordinal) == true);
        XElement openButton = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "LibraryInspectorOpenButton");
        Assert.DoesNotContain(openButton.Ancestors(), element =>
            ((string?)element.Attribute("Visibility"))?.Contains(
                "ActiveFiltersVisibility", StringComparison.Ordinal) == true);
        Assert.Equal(
            "*,150,112,Auto,Auto,Auto,Auto,Auto",
            (string?)openButton.Parent?.Attribute("ColumnDefinitions"));
        Assert.Equal("7", (string?)openButton.Attribute("Grid.Column"));
        XElement summary = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "LibrarySelectionSummary");
        Assert.Equal("2", (string?)summary.Attribute("Grid.Row"));
        XElement inspector = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "LibraryInspectorPane");
        Assert.Contains(inspector.Descendants(), element =>
            element.Name.LocalName == "KeyboardAccelerator"
            && (string?)element.Attribute("Key") == "Escape");

        Assert.Contains("Key=\"Escape\"", xaml, StringComparison.Ordinal);
        string code = File.ReadAllText(DesktopSource("Pages", "LibraryPage.xaml.cs"));
        Assert.Contains("WorkspaceHost.CloseDrawer()", code, StringComparison.Ordinal);
        Assert.Contains("FocusSelectedLibraryItem", code, StringComparison.Ordinal);
        Assert.Contains("IsFocusWithinLibraryList", code, StringComparison.Ordinal);
        Assert.Contains(
            "ViewModel.ProgrammaticSelectionPublished +=",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryProgrammaticSelection.SynchronizePublishedSelection(",
            code,
            StringComparison.Ordinal);
        int programmaticPresentationStart = code.IndexOf(
            "private void ScheduleProgrammaticSelectionPresentation",
            StringComparison.Ordinal);
        int programmaticApplyStart = code.IndexOf(
            "private bool TryApplyProgrammaticSelection",
            StringComparison.Ordinal);
        int programmaticInvalidationStart = code.IndexOf(
            "private void InvalidateProgrammaticSelectionPresentation",
            StringComparison.Ordinal);
        Assert.True(
            programmaticApplyStart >= 0
            && programmaticPresentationStart > programmaticApplyStart
            && programmaticInvalidationStart > programmaticPresentationStart);
        string programmaticApply = code[
            programmaticApplyStart..programmaticPresentationStart];
        Assert.Contains(
            "_programmaticSelection.TryConsume(request)",
            programmaticApply,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_activeProgrammaticSelection",
            code,
            StringComparison.Ordinal);
        string programmaticPresentation = code[
            programmaticPresentationStart..programmaticInvalidationStart];
        Assert.Contains(
            "LibraryGrid.ScrollIntoView(",
            programmaticPresentation,
            StringComparison.Ordinal);
        int layoutUpdate = programmaticPresentation.IndexOf(
            "LibraryGrid.UpdateLayout();",
            StringComparison.Ordinal);
        int currentLayoutTarget = programmaticPresentation.IndexOf(
            "CurrentProgrammaticSelectionTarget(request)",
            layoutUpdate,
            StringComparison.Ordinal);
        int secondScroll = programmaticPresentation.IndexOf(
            "LibraryGrid.ScrollIntoView(",
            currentLayoutTarget,
            StringComparison.Ordinal);
        Assert.True(
            layoutUpdate >= 0
            && currentLayoutTarget > layoutUpdate
            && secondScroll > currentLayoutTarget);
        Assert.Contains(
            "ReferenceEquals(layoutTarget, target)",
            programmaticPresentation,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ".Focus(",
            programmaticPresentation,
            StringComparison.Ordinal);
        Assert.Contains(
            "_programmaticSelection.Clear()",
            code[programmaticInvalidationStart..
                code.IndexOf("private void FocusSelectedLibraryItem",
                    programmaticInvalidationStart,
                    StringComparison.Ordinal)],
            StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetName(args.ItemContainer, card.AccessibleName)",
            code, StringComparison.Ordinal);
        Assert.DoesNotContain("GridViewItem", code, StringComparison.Ordinal);
        int layoutStart = code.IndexOf(
            "private void OnWorkspaceLayoutModeChanged", StringComparison.Ordinal);
        Assert.True(layoutStart >= 0, "LibraryPage must react to layout mode changes.");
        Assert.DoesNotContain(
            "ViewModel.LoadAsync",
            code[layoutStart..code.IndexOf("private ", layoutStart + 10, StringComparison.Ordinal)],
            StringComparison.Ordinal);
        int loadedStart = code.IndexOf("private async void OnLoaded", StringComparison.Ordinal);
        int unloadedStart = code.IndexOf("private async void OnUnloaded", StringComparison.Ordinal);
        Assert.True(loadedStart >= 0 && unloadedStart > loadedStart);
        string loadedCode = code[loadedStart..unloadedStart];
        Assert.Contains("await ViewModel.LoadAsync(",
            loadedCode, StringComparison.Ordinal);
        int programmaticLoadProjection = loadedCode.IndexOf(
            "TryApplyProgrammaticSelection(",
            StringComparison.Ordinal);
        int legacyReplay = loadedCode.IndexOf(
            "ViewModel.ReplaceSelectionFromGrid(",
            StringComparison.Ordinal);
        Assert.True(
            programmaticLoadProjection >= 0
            && legacyReplay > programmaticLoadProjection);
        Assert.Contains("isCurrent: () =>",
            loadedCode, StringComparison.Ordinal);
        Assert.Contains("ViewModel.StartAutomaticRefresh()",
            loadedCode, StringComparison.Ordinal);
        Assert.Contains("ViewModel.StopAutomaticRefreshAsync()",
            code[unloadedStart..], StringComparison.Ordinal);
    }

    [Fact]
    public void Library_missing_candidate_result_is_visible_outside_the_flyout()
    {
        XDocument document = XDocument.Parse(
            File.ReadAllText(DesktopSource("Pages", "LibraryPage.xaml")));
        XElement status = Assert.Single(
            document.Descendants(),
            element => (string?)element.Attribute(
                "AutomationProperties.AutomationId")
                == "LibraryMissingCandidateStatus");

        Assert.Equal("TextBox", status.Name.LocalName);
        Assert.DoesNotContain(
            status.Ancestors(),
            element => element.Name.LocalName == "Flyout");
        Assert.Equal(
            "{x:Bind ViewModel.MissingRecords.CandidateComparisonText, Mode=OneWay}",
            (string?)status.Attribute("Text"));
        Assert.Equal(
            "{x:Bind ViewModel.MissingRecords.CandidateComparisonVisibility, Mode=OneWay}",
            (string?)status.Attribute("Visibility"));

        XElement flyout = Assert.Single(
            document.Descendants(),
            element => (string?)element.Attribute(
                "AutomationProperties.AutomationId")
                == "LibraryMissingRecordsFlyout");
        Assert.DoesNotContain(
            flyout.Descendants(),
            element => (string?)element.Attribute(
                "AutomationProperties.AutomationId")
                == "LibraryMissingCandidateStatus");

        XDocument oldShape = new(document);
        XElement oldStatus = Assert.Single(
            oldShape.Descendants(),
            element => (string?)element.Attribute(
                "AutomationProperties.AutomationId")
                == "LibraryMissingCandidateStatus");
        XElement oldFlyout = Assert.Single(
            oldShape.Descendants(),
            element => (string?)element.Attribute(
                "AutomationProperties.AutomationId")
                == "LibraryMissingRecordsFlyout");
        oldStatus.Remove();
        oldFlyout.Add(oldStatus);
        Assert.False(HasPageLevelMissingCandidateStatus(oldShape));
    }

    [Fact]
    public async Task Inbox_page_contains_native_workspace_and_preview_controls()
    {
        string inboxXaml = await File.ReadAllTextAsync(
            DesktopSource("Pages", "InboxPage.xaml"),
            TestContext.Current.CancellationToken);
        string previewXaml = await File.ReadAllTextAsync(
            DesktopSource("Controls", "MediaPreviewControl.xaml"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "AutomationProperties.AutomationId=\"InboxRefreshButton\"",
            inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"InboxGrid\"",
            inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains("SelectionMode=\"Extended\"", inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"InboxBatchBar\"",
            inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"InboxBatchSummary\"",
            inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"InboxCancelSelectionButton\"",
            inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains("Modifiers=\"Control\" Key=\"A\"", inboxXaml,
            StringComparison.Ordinal);
        Assert.Contains("Key=\"Escape\"", inboxXaml, StringComparison.Ordinal);
        string batchDialogXaml = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "BatchMetadataDialog.xaml"),
            TestContext.Current.CancellationToken);
        string confirmationXaml = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "BatchIngestConfirmationDialog.xaml"),
            TestContext.Current.CancellationToken);
        foreach (string id in new[]
        {
            "BatchMetadataDialog",
            "BatchMetadataAddTab",
            "BatchMetadataRemoveTab",
            "BatchMetadataReplaceTab",
            "BatchReplaceAuthorsEnabled",
            "BatchReplaceAuthorsClear",
            "BatchReplaceSeriesEnabled",
            "BatchReplaceSeriesClear",
            "BatchReplaceTagsEnabled",
            "BatchReplaceTagsClear",
            "BatchMetadataSubmitButton",
            "InboxBatchMetadataButton",
            "InboxBatchStartProcessingButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                batchDialogXaml + inboxXaml,
                StringComparison.Ordinal);
        }
        foreach (string id in new[]
        {
            "InboxGrid",
            "InboxBatchBar",
            "InboxBatchSummary",
            "InboxCancelSelectionButton",
            "InboxBatchMetadataButton",
            "InboxBatchStartProcessingButton",
            "InboxBatchIngestButton",
            "InboxBatchIngestProgress",
            "InboxBatchStopAfterCurrentButton",
            "InboxBatchIngestResult",
            "InboxBatchShowIncompleteButton",
            "BatchMetadataDialog",
            "BatchMetadataSubmitButton",
            "BatchIngestConfirmationDialog",
            "BatchIngestConfirmButton"
        })
        {
            AssertElementHasAccessibleName(
                inboxXaml + batchDialogXaml + confirmationXaml,
                id);
        }
        Assert.Contains(
            "AutomationProperties.AutomationId=\"InboxTitle\"",
            inboxXaml,
            StringComparison.Ordinal);
        string inboxCode = await File.ReadAllTextAsync(
            DesktopSource("Pages", "InboxPage.xaml.cs"),
            TestContext.Current.CancellationToken);
        Assert.Contains("OnFocusRequested", inboxCode, StringComparison.Ordinal);
        Assert.Contains("ApplyFocusRequest", inboxCode, StringComparison.Ordinal);
        foreach (string id in new[]
        {
            "InboxBatchIngestButton",
            "BatchIngestConfirmationDialog",
            "BatchIngestConfirmButton",
            "InboxBatchIngestProgress",
            "InboxBatchStopAfterCurrentButton",
            "InboxBatchIngestResult",
            "InboxBatchShowIncompleteButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                inboxXaml + confirmationXaml,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "AutomationProperties.AutomationId=\"InspectorPane\"",
            inboxXaml,
            StringComparison.Ordinal);
        foreach (string id in new[]
        {
            "InboxStartProcessingButton",
            "InboxCancelProcessingButton",
            "InboxStopProcessingButton",
            "InboxRetryProcessingButton",
            "ResolveInboxConflictButton",
            "RecheckIngestRecoveryButton",
            "RetryIngestCleanupButton",
            "OpenRecoveryLocationButton",
            "InboxRecoveryStatus",
            "InboxProcessingProgress",
            "InboxProcessingStep"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                inboxXaml,
                StringComparison.Ordinal);
        }

        Assert.Contains("MediaPlayerElement", previewXaml, StringComparison.Ordinal);

        XDocument document = XDocument.Parse(inboxXaml);
        XElement progress = Assert.Single(document.Descendants(), element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId"
                && attribute.Value == "InboxBatchIngestProgress"));
        Assert.DoesNotContain(progress.Ancestors(), element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId"
                && attribute.Value == "InboxBatchSummary"));
    }

    [Fact]
    public async Task Conflict_dialog_exposes_explicit_decisions_and_comparison_controls()
    {
        string xaml = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "ConflictComparisonDialog.xaml"),
            TestContext.Current.CancellationToken);

        foreach (string id in new[]
        {
            "ConflictComparisonDialog",
            "ConflictIncomingPreview",
            "ConflictMatchList",
            "ConflictSkipButton",
            "ConflictKeepBothButton",
            "ConflictReplaceButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
        }

        Assert.DoesNotContain("CloseButtonText=\"跳过\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shell_owns_navigation_and_one_content_frame_only()
    {
        string shellXaml = await File.ReadAllTextAsync(
            DesktopSource("Shell", "ShellPage.xaml"),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, Count(shellXaml, "<Frame"));
        Assert.DoesNotContain(
            "AutomationProperties.AutomationId=\"InspectorPane\"",
            shellXaml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Shell_navigation_keeps_the_three_column_workspace_compact()
    {
        XDocument shell = XDocument.Load(
            DesktopSource("Shell", "ShellPage.xaml"));
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XElement navigation = Assert.Single(
            shell.Descendants(presentation + "NavigationView"));
        XAttribute? openPaneLength = navigation.Attribute("OpenPaneLength");

        Assert.NotNull(openPaneLength);
        Assert.Equal(
            "{StaticResource TraceFoldNavigationOpenPaneWidth}",
            openPaneLength.Value);
    }

    [Fact]
    public async Task Library_page_contains_id_based_workspace_without_delete_or_rename()
    {
        string xaml = await File.ReadAllTextAsync(
            DesktopSource("Pages", "LibraryPage.xaml"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibrarySearchBox\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibrarySearchScope\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectionChanged=\"OnSearchScopeSelectionChanged\"",
            xaml,
            StringComparison.Ordinal);
        XDocument library = XDocument.Parse(xaml);
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XElement search = Assert.Single(
            library.Descendants(presentation + "AutoSuggestBox"),
            item => (string?)item.Attribute(
                "AutomationProperties.AutomationId")
                == "LibrarySearchBox");
        XElement scope = Assert.Single(
            library.Descendants(presentation + "ComboBox"),
            item => (string?)item.Attribute(
                "AutomationProperties.AutomationId")
                == "LibrarySearchScope");
        XElement toolbar = Assert.Single(
            search.Ancestors(presentation + "Grid"),
            item => (string?)item.Attribute("RowDefinitions")
                == "Auto,Auto");
        Assert.Same(toolbar, Assert.Single(
            scope.AncestorsAndSelf(presentation + "Grid"),
            item => (string?)item.Attribute("RowDefinitions")
                == "Auto,Auto"));
        XElement scopeStack = Assert.IsType<XElement>(scope.Parent);
        XElement scopeRow = Assert.IsType<XElement>(scopeStack.Parent);
        Assert.Equal("1", (string?)scopeRow.Attribute("Grid.Row"));
        Assert.Equal("8", (string?)scopeRow.Attribute("Grid.ColumnSpan"));
        Assert.Equal("Auto,Auto,*", (string?)scopeRow.Attribute("ColumnDefinitions"));
        Assert.NotSame(search.Parent, scopeStack);
        XElement bookmarkToggle = Assert.Single(scopeRow.Descendants(), element =>
            (string?)element.Attribute(
                "AutomationProperties.AutomationId")
            == "LibraryEBookBookmarkSearchToggleButton");
        Assert.Equal("1", (string?)bookmarkToggle.Attribute("Grid.Column"));
        Assert.Contains("Tag=\"Names\"", xaml, StringComparison.Ordinal);
        Assert.Contains(
            "Tag=\"NamesAndMusicTags\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryGrid\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryInspectorPane\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"RevealAssetButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryEmptyResultsReset\"",
            xaml,
            StringComparison.Ordinal);
        AssertElementHasAccessibleName(xaml, "LibraryEmptyResultsReset");
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.ResetLibraryEmptyResultsCommand, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.LibraryEmptyResultsResetVisibility, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        foreach (string id in new[]
        {
            "LibraryRefreshButton",
            "LibraryMissingRecordsButton",
            "LibraryMissingRecordsFlyout",
            "LibraryMissingRecordsGrid",
            "LibraryRemoveMissingRecordButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
        }

        Assert.Contains(
            "仅移除 TraceFold 记录，不删除磁盘文件；该记录的电子书书签和自动阅读进度会一并删除，此操作不可撤销。",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ContentDialog", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("DeleteAsset", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PhysicalFilename", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Library_page_exposes_filter_sort_and_extended_selection_automation_ids()
    {
        string xaml = File.ReadAllText(
            DesktopSource("Pages", "LibraryPage.xaml"));

        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryFilterButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibrarySortField\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibrarySortDirection\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryActiveFilters\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains("SelectionMode=\"Extended\"", xaml,
            StringComparison.Ordinal);
        Assert.Contains("Modifiers=\"Control\" Key=\"A\"", xaml,
            StringComparison.Ordinal);
        Assert.Contains("Key=\"Escape\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Library_batch_dialog_has_two_tabs_rules_preview_and_safe_primary_action()
    {
        string xaml = File.ReadAllText(
            DesktopSource("Dialogs", "LibraryBatchEditDialog.xaml"));

        foreach (string id in new[]
        {
            "LibraryBatchEditDialog",
            "LibraryBatchMetadataTab",
            "LibraryBatchNamingTab",
            "LibraryBatchMetadataModeList",
            "LibraryBatchAddAuthorInput",
            "LibraryBatchAddTagInput",
            "LibraryBatchRemoveAuthorList",
            "LibraryBatchRemoveTagList",
            "LibraryBatchReplaceAuthorsToggle",
            "LibraryBatchClearAuthorsToggle",
            "LibraryBatchReplaceAuthorInput",
            "LibraryBatchReplaceSeriesToggle",
            "LibraryBatchClearSeriesToggle",
            "LibraryBatchReplaceSeriesInput",
            "LibraryBatchReplaceTagsToggle",
            "LibraryBatchClearTagsToggle",
            "LibraryBatchReplaceTagInput",
            "LibraryNamingSourceSelector",
            "LibraryNamingPresetList",
            "LibraryNamingPresetNameInput",
            "LibraryNamingSavePresetButton",
            "LibraryNamingDeletePresetButton",
            "LibraryNamingOverwritePresetButton",
            "LibraryNamingRuleKindSelector",
            "LibraryNamingAddRuleButton",
            "LibraryNamingRuleList",
            "LibraryNamingTextParameter",
            "LibraryNamingSearchParameter",
            "LibraryNamingReplacementParameter",
            "LibraryNamingCaseSensitiveParameter",
            "LibraryNamingBracketPairParameter",
            "LibraryNamingCaseModeParameter",
            "LibraryNamingSequenceStartParameter",
            "LibraryNamingSequenceStepParameter",
            "LibraryNamingSequenceDigitsParameter",
            "LibraryNamingSequencePlacementParameter",
            "LibraryNamingSequenceSeparatorParameter",
            "LibraryNamingTemplateParameter",
            "LibraryNamingMultiValueSeparatorParameter",
            "LibraryNamingTemplateSequenceStartParameter",
            "LibraryNamingTemplateSequenceStepParameter",
            "LibraryNamingTemplateSequenceDigitsParameter",
            "LibraryNamingPreviewList",
            "LibraryBatchDialogStatus",
            "LibraryBatchCancelButton",
            "LibraryBatchApplyButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
            AssertElementHasAccessibleName(xaml, id);
        }

        Assert.Contains(
            "仅修改软件中的资料和显示名称",
            xaml,
            StringComparison.Ordinal);
        foreach (string property in new[]
        {
            "EnabledAutomationId",
            "MoveUpAutomationId",
            "MoveDownAutomationId",
            "DeleteAutomationId"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{{x:Bind {property}}}\"",
                xaml,
                StringComparison.Ordinal);
        }


        Assert.Equal(
            5,
            Count(
                xaml,
                "AutomationProperties.AutomationId=\"{x:Bind RemoveAutomationId}\""));
        Assert.Equal(
            2,
            Count(
                xaml,
                "AutomationProperties.AutomationId=\"{x:Bind SelectionAutomationId}\""));

        XDocument document = XDocument.Parse(xaml);
        string[] staticIds = document.Descendants()
            .SelectMany(element => element.Attributes())
            .Where(attribute =>
                attribute.Name.LocalName
                    == "AutomationProperties.AutomationId"
                && !attribute.Value.StartsWith("{", StringComparison.Ordinal))
            .Select(attribute => attribute.Value)
            .ToArray();
        Assert.Equal(
            staticIds.Length,
            staticIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Library_page_exposes_batch_edit_and_undo_controls()
    {
        string xaml = File.ReadAllText(
            DesktopSource("Pages", "LibraryPage.xaml"));

        foreach (string id in new[]
        {
            "LibraryBatchEditButton",
            "LibraryBatchUndoBanner",
            "LibraryBatchUndoButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
            AssertElementHasAccessibleName(xaml, id);
        }
    }

    [Fact]
    public void Library_page_exposes_batch_audio_append_and_explicit_status()
    {
        string xaml = File.ReadAllText(
            DesktopSource("Pages", "LibraryPage.xaml"));

        foreach (string id in new[]
        {
            "LibraryBatchAppendAudioButton",
            "LibraryBatchAudioAppendStatus"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
            AssertElementHasAccessibleName(xaml, id);
        }
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.AppendSelectedAudioToQueueCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.HelpText=\"只有所选的至少两项均为当前可用且未归档的音频时才能整批追加；混选或包含不可用项时不会改动队列。\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind ViewModel.BatchAudioAppendStatusMessage, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.BatchAudioAppendStatusVisibility, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.LiveSetting=\"Polite\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "TextWrapping=\"Wrap\"",
            xaml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Library_page_exposes_batch_audio_play_next_and_explicit_status()
    {
        string xaml = File.ReadAllText(
            DesktopSource("Pages", "LibraryPage.xaml"));

        foreach (string id in new[]
        {
            "LibraryBatchPlayNextAudioButton",
            "LibraryBatchAudioPlayNextStatus"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
            AssertElementHasAccessibleName(xaml, id);
        }
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.PlaySelectedAudioAfterCurrentCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.HelpText=\"只有所选的至少两项均为当前可用且未归档的音频时才能按列表顺序紧接当前曲目排列；现有条目只移动位置并保留已有信息，不会开始播放；没有当前曲目、随机播放或单曲循环时不会改动队列。\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind ViewModel.BatchAudioPlayNextStatusMessage, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.BatchAudioPlayNextStatusVisibility, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.LiveSetting=\"Polite\"",
            xaml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Library_page_exposes_explicit_comic_folder_preview_and_confirmation()
    {
        string xaml = File.ReadAllText(
            DesktopSource("Pages", "LibraryPage.xaml"));

        foreach (string id in new[]
        {
            "LibraryImportComicFolderButton",
            "LibraryImportComicFolderTargetFilename",
            "LibraryImportComicFolderConfirmButton",
            "LibraryImportComicFolderCancelButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                xaml,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.ChooseComicFolderForImportCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.ConfirmComicFolderImportCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.ComicFolderImportReviewVisibility, Mode=OneWay}\"",
            xaml,
            StringComparison.Ordinal);
        string code = File.ReadAllText(
            DesktopSource("Pages", "LibraryPage.xaml.cs"));
        Assert.Contains(
            "ViewModel.ChooseComicFolderForImportCommand.Cancel();",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "ViewModel.ConfirmComicFolderImportCommand.Cancel();",
            code,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Taxonomy_workspace_and_merge_dialog_expose_stage_five_c_controls()
    {
        string taxonomy = await File.ReadAllTextAsync(
            DesktopSource("Pages", "TaxonomyPage.xaml"),
            TestContext.Current.CancellationToken);
        string mergeDialog = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "TaxonomyMergeDialog.xaml"),
            TestContext.Current.CancellationToken);
        string taxonomyCode = await File.ReadAllTextAsync(
            DesktopSource("Pages", "TaxonomyPage.xaml.cs"),
            TestContext.Current.CancellationToken);

        foreach (string id in new[]
        {
            "TaxonomyKindList",
            "TaxonomySearchBox",
            "TaxonomyReferenceFilter",
            "TaxonomySortField",
            "TaxonomySortDirection",
            "TaxonomyCreateButton",
            "TaxonomyRefreshButton",
            "TaxonomyTermList",
            "TaxonomyInspectorPane",
            "TaxonomyMergeButton",
            "TaxonomyDeleteButton",
            "TaxonomyDeleteBlockers",
            "TaxonomyUndoBanner",
            "TaxonomyUndoButton",
            "TaxonomyRenameConflictMergeButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                taxonomy,
                StringComparison.Ordinal);
            AssertElementHasAccessibleName(taxonomy, id);
        }

        Assert.Contains("SelectionMode=\"Extended\"", taxonomy,
            StringComparison.Ordinal);
        Assert.Contains("Key=\"A\" Modifiers=\"Control\"", taxonomy,
            StringComparison.Ordinal);
        Assert.Contains("Key=\"Escape\"", taxonomy, StringComparison.Ordinal);

        foreach (string id in new[]
        {
            "TaxonomyMergeDialog",
            "TaxonomyMergeSources",
            "TaxonomyMergeTargetSearch",
            "TaxonomyMergeTargetResults",
            "TaxonomyMergeRenameToggle",
            "TaxonomyMergeFinalName",
            "TaxonomyMergeAffectedSummary",
            "TaxonomyMergeAffectedFiles",
            "TaxonomyMergeStatus",
            "TaxonomyMergeApplyButton",
            "TaxonomyMergeCancelButton"
        })
        {
            Assert.Contains(
                $"AutomationProperties.AutomationId=\"{id}\"",
                mergeDialog,
                StringComparison.Ordinal);
            AssertElementHasAccessibleName(mergeDialog, id);
        }

        Assert.Contains("仅修改软件资料，不修改实际文件", mergeDialog,
            StringComparison.Ordinal);
        Assert.Contains("RunGuardedAsync", taxonomyCode, StringComparison.Ordinal);
        Assert.Contains("Unloaded += OnUnloaded", taxonomyCode, StringComparison.Ordinal);
        Assert.Contains(
            "TaxonomyPageOperationFailed",
            taxonomyCode,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Taxonomy_sort_handler_tolerates_xaml_initialization_order()
    {
        string taxonomyCode = await File.ReadAllTextAsync(
            DesktopSource("Pages", "TaxonomyPage.xaml.cs"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "private static bool TryReadTag<T>(ComboBox? selector",
            taxonomyCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (selector is null)",
            taxonomyCode,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Taxonomy_merge_dialog_moves_focus_past_a_prefilled_target()
    {
        string codeBehind = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "TaxonomyMergeDialog.xaml.cs"),
            TestContext.Current.CancellationToken);
        string xaml = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "TaxonomyMergeDialog.xaml"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "ViewModel.HasPreselectedTarget",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "AffectedFilesList.Focus",
            codeBehind,
            StringComparison.Ordinal);
        string affectedMarker =
            "AutomationProperties.AutomationId=\"TaxonomyMergeAffectedFiles\"";
        int markerIndex = xaml.IndexOf(affectedMarker, StringComparison.Ordinal);
        int elementStart = xaml.LastIndexOf("<ListView", markerIndex,
            StringComparison.Ordinal);
        int elementEnd = xaml.IndexOf('>', markerIndex);
        Assert.True(elementStart >= 0 && elementEnd > markerIndex);
        Assert.Contains(
            "x:Name=\"AffectedFilesList\"",
            xaml[elementStart..(elementEnd + 1)],
            StringComparison.Ordinal);
    }

    private static string DesktopSource(
        string folder,
        string filename,
        [CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(testFile)!,
            "..",
            "..",
            "..",
            "src",
            "TraceFold.Media.Desktop",
            folder,
            filename));

    private static bool HasPageLevelMissingCandidateStatus(XDocument document)
    {
        XElement[] statuses = document.Descendants()
            .Where(element => (string?)element.Attribute(
                "AutomationProperties.AutomationId")
                == "LibraryMissingCandidateStatus")
            .ToArray();
        return statuses.Length == 1
            && statuses[0].Ancestors()
                .All(element => element.Name.LocalName != "Flyout");
    }

    private static int Count(string value, string search)
    {
        int count = 0;
        int index = 0;
        while ((index = value.IndexOf(search, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += search.Length;
        }

        return count;
    }

    private static void AssertElementHasAccessibleName(string xaml, string id)
    {
        string marker = $"AutomationProperties.AutomationId=\"{id}\"";
        int markerIndex = xaml.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0, $"Missing {id}.");
        int elementStart = xaml.LastIndexOf('<', markerIndex);
        int elementEnd = xaml.IndexOf('>', markerIndex);
        Assert.True(elementStart >= 0 && elementEnd > markerIndex);
        string element = xaml[elementStart..(elementEnd + 1)];
        Assert.Contains(
            "AutomationProperties.Name=\"",
            element,
            StringComparison.Ordinal);
    }
}
