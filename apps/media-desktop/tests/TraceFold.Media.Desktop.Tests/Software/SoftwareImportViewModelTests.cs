using Microsoft.UI.Xaml;
using System.Xml.Linq;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Software;

public sealed class SoftwareImportViewModelTests
{
    private const string ToolSha =
        "1111111111111111111111111111111111111111111111111111111111111111";
    private const string ImageSha =
        "2222222222222222222222222222222222222222222222222222222222222222";
    private const string ReadmeSha =
        "3333333333333333333333333333333333333333333333333333333333333333";
    private const string ZipSha =
        "4444444444444444444444444444444444444444444444444444444444444444";
    private const string PayloadSha =
        "5555555555555555555555555555555555555555555555555555555555555555";

    [Fact]
    public void Dialog_exposes_complete_tree_and_no_implicit_submit_default()
    {
        XDocument dialog = XDocument.Load(FindSource(
            "Dialogs/SoftwareImportDialog.xaml"));
        XElement tree = Assert.Single(dialog.Descendants(),
            item =>
                (string?)item.Attribute(
                    "AutomationProperties.AutomationId")
                == "SoftwareImportInventoryTree");
        foreach (string action in new[] { "KeepDraft", "ReplaceDraft" })
        {
            XElement choice = Assert.Single(dialog.Descendants(), item =>
                (string?)item.Attribute("AutomationProperties.AutomationId")
                    == $"SoftwareImport{action}Button");
            Assert.Equal($"{{x:Bind ViewModel.{action}Command}}", (string?)choice.Attribute("Command"));
            Assert.Equal($"{{x:Bind ViewModel.{action}Label}}", (string?)choice.Attribute("Content"));
            Assert.Equal((string?)choice.Attribute("Content"),
                (string?)choice.Attribute("AutomationProperties.Name"));
            Assert.Contains(choice.AncestorsAndSelf(), item =>
                (string?)item.Attribute("Visibility")
                    == $"{{x:Bind ViewModel.{action}Visibility, Mode=OneWay}}");
        }

        Assert.Equal("TreeView", tree.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.InventoryTree, Mode=OneWay}",
            (string?)tree.Attribute("ItemsSource"));
        Assert.Contains(
            tree.Descendants(),
            item => item.Name.LocalName == "TreeViewItem"
                && (string?)item.Attribute("ItemsSource")
                    == "{x:Bind Children}");
        XElement submit = Assert.Single(dialog.Descendants(),
            item =>
                (string?)item.Attribute(
                    "AutomationProperties.AutomationId")
                == "SoftwareImportSubmitButton");
        Assert.Equal(
            "{x:Bind ViewModel.SubmitCommand}",
            (string?)submit.Attribute("Command"));
        Assert.Equal(
            "None",
            (string?)dialog.Root!.Attribute("DefaultButton"));
        Assert.Equal("0", (string?)dialog.Root.Attribute("MinWidth"));
        Assert.Contains(
            dialog.Root.Elements(),
            item => item.Name.LocalName == "ContentDialog.Resources"
                && item.Descendants().Any(value =>
                    value.Name.LocalName == "Double"
                    && value.Attributes().Any(attribute =>
                        attribute.Name.LocalName == "Key"
                        && attribute.Value == "ContentDialogMinWidth")
                    && value.Value == "0"));
        XElement dialogRoot = Assert.Single(dialog.Descendants(),
            item => item.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name"
                && attribute.Value == "DialogRoot"));
        Assert.Equal("0", (string?)dialogRoot.Attribute("MinWidth"));
        Assert.Equal(
            "Auto,*,Auto",
            (string?)dialogRoot.Attribute("RowDefinitions"));
        XElement targetSpace = Assert.Single(dialog.Descendants(),
            item =>
                (string?)item.Attribute(
                    "AutomationProperties.AutomationId")
                == "SoftwareImportTargetSpace");
        Assert.Equal("0", (string?)targetSpace.Attribute("Grid.Row"));
        XElement targetSpaceName = Assert.Single(dialog.Descendants(),
            item =>
                (string?)item.Attribute(
                    "AutomationProperties.AutomationId")
                == "SoftwareImportTargetSpaceName");
        Assert.Equal(
            "{x:Bind SpaceIdentity.DisplayName}",
            (string?)targetSpaceName.Attribute("Text"));
        Assert.Equal(
            "{x:Bind SpaceIdentity.AccessibleName}",
            (string?)targetSpaceName.Attribute(
                "AutomationProperties.Name"));
        Assert.Equal(
            "True",
            (string?)targetSpaceName.Attribute("IsTextSelectionEnabled"));
        Assert.Equal(
            "Wrap",
            (string?)targetSpaceName.Attribute("TextWrapping"));
        Assert.Equal("2", (string?)targetSpaceName.Attribute("MaxLines"));
        Assert.Equal(
            "CharacterEllipsis",
            (string?)targetSpaceName.Attribute("TextTrimming"));
        Assert.Equal(
            "{x:Bind SpaceIdentity.DisplayName}",
            (string?)targetSpaceName.Attribute(
                "ToolTipService.ToolTip"));
        XElement targetSpaceId = Assert.Single(dialog.Descendants(),
            item =>
                (string?)item.Attribute(
                    "AutomationProperties.AutomationId")
                == "SoftwareImportTargetSpaceId");
        Assert.Equal(
            "{x:Bind SpaceIdentity.FullSpaceId}",
            (string?)targetSpaceId.Attribute("Text"));
        Assert.Equal(
            "{x:Bind SpaceIdentity.IdAccessibleName}",
            (string?)targetSpaceId.Attribute(
                "AutomationProperties.Name"));
        Assert.Equal(
            "True",
            (string?)targetSpaceId.Attribute("IsTextSelectionEnabled"));
        Assert.Equal(
            "Wrap",
            (string?)targetSpaceId.Attribute("TextWrapping"));
        XElement scroll = Assert.Single(dialog.Descendants(),
            item => item.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name"
                && attribute.Value == "SoftwareImportScrollRoot"));
        Assert.Equal("1", (string?)scroll.Attribute("Grid.Row"));
        Assert.DoesNotContain(targetSpace, scroll.Descendants());
        Assert.DoesNotContain(scroll.Descendants(), element => element == submit);
    }

    [Fact]
    public void Dialog_exposes_filtered_launch_candidates_with_explicit_selection()
    {
        XDocument dialog = XDocument.Load(FindSource(
            "Dialogs/SoftwareImportDialog.xaml"));
        XElement launchEntries = Assert.Single(dialog.Descendants(),
            item =>
                (string?)item.Attribute(
                    "AutomationProperties.AutomationId")
                == "SoftwareImportLaunchEntries");
        XElement scroll = Assert.Single(dialog.Descendants(),
            item => item.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name"
                && attribute.Value == "SoftwareImportScrollRoot"));
        Assert.Contains(launchEntries, scroll.Descendants());
        Assert.Equal("ItemsControl", launchEntries.Name.LocalName);
        Assert.DoesNotContain(launchEntries.Descendants(),
            item => item.Name.LocalName == "ComboBox");
        Assert.DoesNotContain(
            launchEntries.DescendantsAndSelf(),
            item => item.Attributes().Any(attribute =>
                attribute.Value.Contains(
                    "RelativeFile",
                    StringComparison.Ordinal)));

        XElement query = Assert.Single(launchEntries.Descendants(),
            item => item.Name.LocalName == "TextBox"
                && (string?)item.Attribute("Text")
                    == "{x:Bind CandidateQuery, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}");
        Assert.Equal(
            "{x:Bind CandidateQueryLabel}",
            (string?)query.Attribute("AutomationProperties.Name"));
        Assert.Equal(
            "{x:Bind CandidateQueryPlaceholder}",
            (string?)query.Attribute("PlaceholderText"));

        XElement clear = Assert.Single(launchEntries.Descendants(),
            item => item.Name.LocalName == "Button"
                && (string?)item.Attribute("Command")
                    == "{x:Bind ClearCandidateQueryCommand}");
        Assert.Equal(
            "{x:Bind ClearCandidateQueryLabel}",
            (string?)clear.Attribute("Content"));

        XElement showAll = Assert.Single(launchEntries.Descendants(),
            item => item.Name.LocalName == "CheckBox");
        Assert.Equal(
            "{x:Bind ShowAllFiles, Mode=TwoWay}",
            (string?)showAll.Attribute("IsChecked"));
        Assert.Equal(
            "{x:Bind ShowAllFilesLabel}",
            (string?)showAll.Attribute("Content"));

        XElement candidates = Assert.Single(launchEntries.Descendants(),
            item => item.Name.LocalName == "ListView"
                && (string?)item.Attribute("ItemsSource")
                    == "{x:Bind VisibleCandidates, Mode=OneWay}");
        Assert.Equal(
            "{x:Bind CandidateSelection, Mode=TwoWay}",
            (string?)candidates.Attribute("SelectedItem"));
        Assert.Equal("Single", (string?)candidates.Attribute("SelectionMode"));
        Assert.Equal(
            "Disabled",
            (string?)candidates.Attribute(
                "ScrollViewer.HorizontalScrollBarVisibility"));
        Assert.Contains(candidates.Descendants(),
            item => item.Name.LocalName == "TextBlock"
                && (string?)item.Attribute("Text") == "{Binding}"
                && (string?)item.Attribute("TextWrapping") == "Wrap");

        XElement select = Assert.Single(launchEntries.Descendants(),
            item => item.Name.LocalName == "Button"
                && (string?)item.Attribute("Command")
                    == "{x:Bind SelectCandidateCommand}");
        Assert.Equal(
            "{x:Bind CandidateSelectLabel}",
            (string?)select.Attribute("Content"));
        Assert.Contains(launchEntries.Descendants(),
            item => item.Name.LocalName == "TextBlock"
                && (string?)item.Attribute("Text")
                    == "{x:Bind SelectedFileSummary, Mode=OneWay}");
        Assert.Contains(launchEntries.Descendants(),
            item => item.Name.LocalName == "TextBlock"
                && (string?)item.Attribute("Text")
                    == "{x:Bind SelectedFileHint, Mode=OneWay}"
                && (string?)item.Attribute("Visibility")
                    == "{x:Bind SelectedFileHintVisibility, Mode=OneWay}");
        Assert.Contains(launchEntries.Descendants(),
            item => item.Name.LocalName == "TextBlock"
                && (string?)item.Attribute("Text")
                    == "{x:Bind CandidateEmptyText, Mode=OneWay}"
                && (string?)item.Attribute("Visibility")
                    == "{x:Bind CandidateEmptyVisibility, Mode=OneWay}");
    }

    [Fact]
    public void Construction_has_no_io_and_infers_no_launch_entry()
    {
        Harness harness = new();

        Assert.False(harness.ViewModel.HasPreview);
        Assert.Null(harness.ViewModel.Preview);
        Assert.Equal(Guid.Empty, harness.ViewModel.ImportOperationId);
        Assert.Empty(harness.ViewModel.Inventory);
        Assert.Empty(harness.ViewModel.RelativeFiles);
        Assert.Empty(harness.ViewModel.LaunchEntries);
        Assert.True(harness.ViewModel.CanChooseSource);
        Assert.False(harness.ViewModel.CanAddLaunchEntry);
        Assert.False(harness.ViewModel.SubmitCommand.CanExecute(null));
        Assert.Equal(0, harness.Inspector.Calls);
        Assert.Equal(0, harness.FilePicker.Calls);
        Assert.Equal(0, harness.FolderPicker.Calls);
        Assert.Equal(0, harness.Service.GetCalls);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Zip_preview_exposes_tree_counts_and_explicit_submit_without_launch_default()
    {
        Harness harness = new(ZipPreview());

        await harness.ViewModel.ChooseZipAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, harness.FilePicker.Calls);
        Assert.Equal(new[] { ".zip" }, harness.FilePicker.Extensions);
        Assert.Equal(0, harness.FolderPicker.Calls);
        Assert.Equal(1, harness.Inspector.Calls);
        Assert.Equal(SoftwarePackageSourceKind.ZipArchive,
            harness.Inspector.Requests.Single().SourceKind);
        Assert.Equal(
            new[] { "assets/sample.png", "readme.txt" },
            harness.ViewModel.RelativeFiles);
        Assert.Same(harness.Inspector.Preview, harness.ViewModel.Preview);
        Assert.Equal(3, harness.ViewModel.Inventory.Count);
        Assert.Equal(
            new[] { "assets/", "readme.txt" },
            harness.ViewModel.InventoryTree.Select(node => node.DisplayName));
        SoftwareImportTreeNodeViewModel assets =
            Assert.Single(harness.ViewModel.InventoryTree, node =>
                node.RelativePath == "assets");
        Assert.True(assets.IsDirectory);
        Assert.True(assets.IsExpanded);
        SoftwareImportTreeNodeViewModel image =
            Assert.Single(assets.Children);
        Assert.Equal("assets/sample.png", image.RelativePath);
        Assert.False(image.IsDirectory);
        Assert.Equal("SampleApp", harness.ViewModel.DisplayName);
        Assert.True(harness.ViewModel.HasPreview);
        Assert.Equal(Visibility.Visible, harness.ViewModel.PreviewVisibility);
        Assert.True(harness.ViewModel.CanAddLaunchEntry);
        Assert.Empty(harness.ViewModel.LaunchEntries);
        Assert.True(harness.ViewModel.SubmitCommand.CanExecute(null));
        Assert.NotEmpty(harness.ViewModel.PreviewCountsText);
        Assert.NotEmpty(harness.ViewModel.PreviewBytesText);
        Assert.Contains(
            new string('6', 64),
            harness.ViewModel.PreviewInventoryText,
            StringComparison.Ordinal);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Empty(Assert.Single(harness.Service.ImportRequests)
            .LaunchEntries);
        Assert.True(harness.ViewModel.IsCommitted);
        Assert.Equal(1, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Implicit_parent_directory_is_visible_in_the_tree()
    {
        Harness harness = new(ImplicitParentZipPreview());
        harness.Service.ImportHandler = (request, _) =>
            Task.FromResult(CommittedReceipt(request.ImportOperationId));

        await harness.ViewModel.ChooseZipAsync(
            TestContext.Current.CancellationToken);

        SoftwareImportTreeNodeViewModel parent =
            Assert.Single(harness.ViewModel.InventoryTree);
        Assert.Equal("Bin", parent.RelativePath);
        Assert.Equal("Bin/", parent.DisplayName);
        Assert.True(parent.IsDirectory);
        SoftwareImportTreeNodeViewModel file =
            Assert.Single(parent.Children);
        Assert.Equal("Bin/App.exe", file.RelativePath);
        Assert.Equal("App.exe", file.DisplayName);
        Assert.False(file.IsDirectory);
    }

    [Fact]
    public async Task Folder_preview_and_explicit_launch_entries_are_snapshotted_in_order()
    {
        Harness harness = new(FolderPreview());
        harness.Service.ImportHandler = (request, _) =>
            Task.FromResult(CommittedReceipt(request.ImportOperationId));

        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.DisplayName = "  Sample Folder  ";
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel first =
            Assert.Single(harness.ViewModel.LaunchEntries);
        first.RelativeFile = "bin/tool.exe";
        first.ArgumentsText = "--first\r\nvalue two";
        first.RelativeWorkingDirectory = "bin";
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel second =
            harness.ViewModel.LaunchEntries[1];
        second.RelativeFile = "readme.txt";
        second.ArgumentsText = "";
        second.RelativeWorkingDirectory = "empty";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        SoftwarePackageImportRequest request =
            Assert.Single(harness.Service.ImportRequests);
        Assert.NotEqual(Guid.Empty, request.ImportOperationId);
        Assert.Same(harness.Inspector.Preview, request.Source);
        Assert.Equal("Sample Folder", request.DisplayName);
        Assert.Equal(2, request.LaunchEntries.Count);
        Assert.Equal("bin/tool.exe", request.LaunchEntries[0].RelativeFile);
        Assert.Equal(new[] { "--first", "value two" },
            request.LaunchEntries[0].Arguments);
        Assert.Equal("bin",
            request.LaunchEntries[0].RelativeWorkingDirectory);
        Assert.Equal("readme.txt", request.LaunchEntries[1].RelativeFile);
        Assert.Empty(request.LaunchEntries[1].Arguments);
        Assert.Equal("empty",
            request.LaunchEntries[1].RelativeWorkingDirectory);
        Assert.True(harness.ViewModel.IsCommitted);
        Assert.Equal(request.ImportOperationId,
            harness.ViewModel.ImportOperationId);
        Assert.False(harness.ViewModel.CanEdit);
        Assert.Equal(0, harness.Service.DisposeCalls);
        Assert.Equal(1, harness.WriteGate.BeginCalls);
        Assert.Equal(1, harness.WriteGate.DisposeCalls);
    }

    [Fact]
    public async Task Launch_candidate_search_filters_raw_paths_and_focuses_executables_by_default()
    {
        Harness harness = new(CandidateSearchPreview());
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row =
            Assert.Single(harness.ViewModel.LaunchEntries);
        int changed = 0;
        row.Changed += (_, _) => changed++;

        Assert.Equal(string.Empty, row.CandidateQuery);
        Assert.False(row.ShowAllFiles);
        Assert.Null(row.CandidateSelection);
        Assert.Equal(string.Empty, row.RelativeFile);
        Assert.Equal(
            new[]
            {
                "Alpha/Launcher.EXE",
                "Beta/launcher.exe",
                "Tools/Same [x].file.exe"
            },
            row.VisibleCandidates);
        Assert.Equal(3, row.VisibleCandidateCount);
        Assert.DoesNotContain("Fake.exe", row.VisibleCandidates);
        Assert.DoesNotContain(
            "Alpha/Launcher.exe.bak",
            row.VisibleCandidates);
        Assert.Contains(
            "3 shown of 3",
            row.CandidateCountText,
            StringComparison.Ordinal);
        Assert.Equal(
            "No launch file is selected.",
            row.SelectedFileSummary);
        Assert.Equal(Visibility.Visible, row.CandidateListVisibility);
        Assert.Equal(Visibility.Collapsed, row.CandidateEmptyVisibility);
        Assert.Equal(Visibility.Collapsed, row.SelectedFileHintVisibility);

        row.CandidateQuery = "beta/LAUNCHER.exe";
        Assert.Equal(
            new[] { "Beta/launcher.exe" },
            row.VisibleCandidates);
        Assert.Null(row.CandidateSelection);

        row.CandidateQuery = " Beta/launcher.exe ";
        Assert.Empty(row.VisibleCandidates);

        row.CandidateQuery = "[x]";
        Assert.Equal(
            new[] { "Tools/Same [x].file.exe" },
            row.VisibleCandidates);

        row.CandidateQuery = "*.exe";
        Assert.Empty(row.VisibleCandidates);
        Assert.Equal(0, row.VisibleCandidateCount);
        Assert.Equal(Visibility.Collapsed, row.CandidateListVisibility);
        Assert.Equal(Visibility.Visible, row.CandidateEmptyVisibility);
        Assert.Contains(
            "complete relative path",
            row.CandidateEmptyText,
            StringComparison.Ordinal);

        row.CandidateQuery = "LAUNCHER";
        row.ShowAllFiles = true;
        Assert.Equal(
            new[]
            {
                "Alpha/Launcher.EXE",
                "Alpha/Launcher.exe.bak",
                "Beta/launcher.exe"
            },
            row.VisibleCandidates);

        row.CandidateQuery = "readme";
        Assert.Equal(
            new[] { "Notes/readme.txt" },
            row.VisibleCandidates);
        Assert.Contains(
            "1 shown of 5",
            row.CandidateCountText,
            StringComparison.Ordinal);

        row.CandidateQuery = " ";
        Assert.Equal(
            new[] { "Tools/Same [x].file.exe" },
            row.VisibleCandidates);
        row.CandidateQuery = " \t ";
        Assert.Empty(row.VisibleCandidates);
        row.ClearCandidateQueryCommand.Execute(null);
        Assert.Equal(string.Empty, row.CandidateQuery);
        Assert.Equal(
            new[]
            {
                "Alpha/Launcher.EXE",
                "Alpha/Launcher.exe.bak",
                "Beta/launcher.exe",
                "Notes/readme.txt",
                "Tools/Same [x].file.exe"
            },
            row.VisibleCandidates);
        Assert.Equal(5, row.VisibleCandidateCount);
        row.ShowAllFiles = false;
        Assert.Equal(3, row.VisibleCandidateCount);
        Assert.Equal(0, changed);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Launch_candidate_filtering_preserves_selection_and_drafts_until_explicit_selection()
    {
        Harness harness = new(CandidateSearchPreview());
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row =
            Assert.Single(harness.ViewModel.LaunchEntries);
        int changed = 0;
        row.Changed += (_, _) => changed++;
        row.ArgumentsText = "--draft\nvalue two";
        row.RelativeWorkingDirectory = "Alpha";
        Assert.Equal(2, changed);

        row.CandidateQuery = "launcher";
        row.CandidateSelection = "Alpha/Launcher.EXE";
        Assert.Equal(2, changed);
        Assert.Equal(string.Empty, row.RelativeFile);
        Assert.True(row.SelectCandidateCommand.CanExecute(null));
        row.SelectCandidateCommand.Execute(null);

        Assert.Equal("Alpha/Launcher.EXE", row.RelativeFile);
        Assert.Equal(3, changed);
        Assert.Contains(
            "Alpha/Launcher.EXE",
            row.SelectedFileSummary,
            StringComparison.Ordinal);
        Assert.Equal(Visibility.Visible, row.SelectedFileHintVisibility);
        Assert.Contains(
            ".exe extension",
            row.SelectedFileHint,
            StringComparison.Ordinal);
        Assert.Contains(
            "does not verify",
            row.SelectedFileHint,
            StringComparison.Ordinal);
        Assert.Equal("--draft\nvalue two", row.ArgumentsText);
        Assert.Equal("Alpha", row.RelativeWorkingDirectory);
        Assert.False(row.SelectCandidateCommand.CanExecute(null));

        row.CandidateQuery = "beta";
        Assert.Null(row.CandidateSelection);
        Assert.Equal(
            new[] { "Beta/launcher.exe" },
            row.VisibleCandidates);
        Assert.Equal("Alpha/Launcher.EXE", row.RelativeFile);
        Assert.Equal("--draft\nvalue two", row.ArgumentsText);
        Assert.Equal("Alpha", row.RelativeWorkingDirectory);
        Assert.Equal(3, changed);

        row.CandidateSelection = "Alpha/Launcher.EXE";
        Assert.Null(row.CandidateSelection);
        Assert.False(row.SelectCandidateCommand.CanExecute(null));
        row.SelectCandidateCommand.Execute(null);
        Assert.Equal("Alpha/Launcher.EXE", row.RelativeFile);
        Assert.Equal(3, changed);

        row.CandidateSelection = "Beta/launcher.exe";
        Assert.True(row.SelectCandidateCommand.CanExecute(null));
        row.SelectCandidateCommand.Execute(null);
        Assert.Equal("Beta/launcher.exe", row.RelativeFile);
        Assert.Equal(4, changed);
        Assert.Contains(
            "Beta/launcher.exe",
            row.SelectedFileSummary,
            StringComparison.Ordinal);

        row.ClearCandidateQueryCommand.Execute(null);
        Assert.Equal(string.Empty, row.CandidateQuery);
        Assert.Null(row.CandidateSelection);
        Assert.Equal("Beta/launcher.exe", row.RelativeFile);
        Assert.Equal("--draft\nvalue two", row.ArgumentsText);
        Assert.Equal("Alpha", row.RelativeWorkingDirectory);
        Assert.Equal(4, changed);
        row.ShowAllFiles = true;
        row.CandidateQuery = "readme";
        Assert.Null(row.CandidateSelection);
        Assert.Equal("Beta/launcher.exe", row.RelativeFile);
        Assert.Equal("--draft\nvalue two", row.ArgumentsText);
        Assert.Equal("Alpha", row.RelativeWorkingDirectory);
        Assert.Equal(4, changed);
        row.CandidateSelection = "Notes/readme.txt";
        row.SelectCandidateCommand.Execute(null);
        Assert.Equal("Notes/readme.txt", row.RelativeFile);
        Assert.Equal(5, changed);
        Assert.Contains(
            "cannot start",
            row.SelectedFileHint,
            StringComparison.Ordinal);
        Assert.Contains(
            "does not verify",
            row.SelectedFileHint,
            StringComparison.Ordinal);
        Assert.Equal("--draft\nvalue two", row.ArgumentsText);
        Assert.Equal("Alpha", row.RelativeWorkingDirectory);

        row.ShowAllFiles = false;
        row.CandidateQuery = string.Empty;
        Assert.Equal("Notes/readme.txt", row.RelativeFile);
        Assert.Equal(5, changed);
        Assert.Contains(
            "cannot start",
            row.SelectedFileHint,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zero_executable_preview_has_scope_empty_state_and_show_all_recovers_candidates()
    {
        Harness harness = new(ZipPreview());
        await harness.ViewModel.ChooseZipAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row =
            Assert.Single(harness.ViewModel.LaunchEntries);

        Assert.False(row.ShowAllFiles);
        Assert.Empty(row.VisibleCandidates);
        Assert.Equal(Visibility.Collapsed, row.CandidateListVisibility);
        Assert.Equal(Visibility.Visible, row.CandidateEmptyVisibility);
        Assert.Contains(
            "No .exe files",
            row.CandidateEmptyText,
            StringComparison.Ordinal);

        row.ShowAllFiles = true;
        row.CandidateQuery = "sample";
        Assert.Equal(
            new[] { "assets/sample.png" },
            row.VisibleCandidates);
        Assert.Contains(
            "1 shown of 2",
            row.CandidateCountText,
            StringComparison.Ordinal);
        row.CandidateQuery = "missing";
        Assert.Empty(row.VisibleCandidates);
        Assert.Contains(
            "complete relative path",
            row.CandidateEmptyText,
            StringComparison.Ordinal);
        row.ClearCandidateQueryCommand.Execute(null);
        Assert.Equal(harness.ViewModel.RelativeFiles, row.VisibleCandidates);
        Assert.Equal(string.Empty, row.RelativeFile);
    }

    [Theory]
    [InlineData(
        "en-US",
        "No launch file is selected.",
        "cannot start",
        "Show all files")]
    [InlineData(
        "zh-Hans",
        "尚未选择启动文件。",
        "不能启动",
        "显示全部文件")]
    public async Task Launch_candidate_labels_and_warnings_are_bilingual(
        string language,
        string noSelection,
        string cannotStart,
        string showAll)
    {
        Harness harness = new(CandidateSearchPreview(), language);
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row =
            Assert.Single(harness.ViewModel.LaunchEntries);

        Assert.Equal(noSelection, row.SelectedFileSummary);
        Assert.Contains(
            showAll,
            row.ShowAllFilesLabel,
            StringComparison.Ordinal);
        row.ShowAllFiles = true;
        row.CandidateQuery = "readme";
        row.CandidateSelection = "Notes/readme.txt";
        row.SelectCandidateCommand.Execute(null);
        Assert.Contains(
            cannotStart,
            row.SelectedFileHint,
            StringComparison.Ordinal);
        Assert.Contains(
            ".exe",
            row.SelectedFileHint,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_launch_inputs_block_submit_without_calling_import_service()
    {
        Harness harness = new(FolderPreview());
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel launch =
            Assert.Single(harness.ViewModel.LaunchEntries);

        launch.RelativeFile = "missing.exe";
        Assert.False(harness.ViewModel.SubmitCommand.CanExecute(null));
        Assert.NotEmpty(harness.ViewModel.ValidationMessage);
        Assert.Contains(
            "not present",
            launch.SelectedFileHint,
            StringComparison.Ordinal);

        launch.RelativeFile = "bin/tool.exe";
        Assert.Contains(
            "does not verify",
            launch.SelectedFileHint,
            StringComparison.Ordinal);
        launch.RelativeWorkingDirectory = "missing";
        Assert.False(harness.ViewModel.SubmitCommand.CanExecute(null));

        launch.RelativeWorkingDirectory = "bin";
        launch.ArgumentsText = string.Join(
            '\n', Enumerable.Repeat("argument", 33));
        Assert.False(harness.ViewModel.SubmitCommand.CanExecute(null));

        launch.ArgumentsText = "--placeholder\rA\r\n\r  \n\t\nlast\r";
        Assert.True(launch.TryBuildArguments(out IReadOnlyList<string> arguments));
        Assert.Equal(
            new[] { "--placeholder", "A", "", "  ", "\t", "last", "" },
            arguments);
        launch.ArgumentsText = new string('a', 2049);
        Assert.False(launch.TryBuildArguments(out _));
        launch.ArgumentsText = "nul\0value";
        Assert.False(launch.TryBuildArguments(out _));
        launch.ArgumentsText = string.Join(
            '\n', Enumerable.Repeat(new string('a', 2048), 5));
        Assert.False(launch.TryBuildArguments(out _));
        launch.ArgumentsText = "one\n two ";
        Assert.True(harness.ViewModel.SubmitCommand.CanExecute(null));
        launch.RemoveCommand.Execute(null);
        Assert.Empty(harness.ViewModel.LaunchEntries);
        Assert.True(harness.ViewModel.SubmitCommand.CanExecute(null));
        Assert.Equal(0, harness.Service.GetCalls);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Working_directory_accepts_a_required_implicit_target_parent()
    {
        Harness harness = new(ImplicitParentZipPreview());
        harness.Service.ImportHandler = (request, _) =>
            Task.FromResult(CommittedReceipt(request.ImportOperationId));
        await harness.ViewModel.ChooseZipAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel launch =
            Assert.Single(harness.ViewModel.LaunchEntries);
        launch.RelativeFile = "Bin/App.exe";
        launch.ArgumentsText = "";
        launch.RelativeWorkingDirectory = "Bin";

        Assert.True(harness.ViewModel.SubmitCommand.CanExecute(null));
        Assert.Empty(harness.ViewModel.ValidationMessage);
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        SoftwarePackageImportRequest request =
            Assert.Single(harness.Service.ImportRequests);
        SoftwareLaunchEntry configured = Assert.Single(request.LaunchEntries);
        Assert.Equal("Bin/App.exe", configured.RelativeFile);
        Assert.Equal("Bin", configured.RelativeWorkingDirectory);
        Assert.Empty(configured.Arguments);
        Assert.True(harness.ViewModel.IsCommitted);
    }

    [Fact]
    public async Task Confirmed_retry_reuses_the_same_import_id_when_manifest_is_unchanged()
    {
        Harness harness = new(FolderPreview());
        int imports = 0;
        harness.Service.ImportHandler = (request, _) =>
        {
            imports++;
            if (imports == 1)
            {
                throw new SoftwareImportException(
                    SoftwareImportCode.Failed,
                    SoftwareImportPhase.Publish,
                    SoftwareImportCommitKnowledge.Confirmed);
            }
            return Task.FromResult(CommittedReceipt(
                request.ImportOperationId));
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        Assert.False(harness.ViewModel.CanChooseSource);
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Service.ImportRequests.Count);
        Assert.Equal(
            harness.Service.ImportRequests[0].ImportOperationId,
            harness.Service.ImportRequests[1].ImportOperationId);
        Assert.Equal(
            harness.Service.ImportRequests[0].ImportOperationId,
            Assert.Single(harness.Service.GetIds));
        Assert.True(harness.ViewModel.IsCommitted);
        Assert.False(harness.ViewModel.CleanupPending);
        Assert.Null(harness.ViewModel.ActiveFailure);
        Assert.Null(harness.ViewModel.RetainedResource);
        Assert.Null(harness.ViewModel.LastErrorCode);
        Assert.Equal(3, harness.WriteGate.BeginCalls);
        Assert.Equal(3, harness.WriteGate.DisposeCalls);
    }

    [Fact]
    public async Task Editing_after_a_confirmed_failure_requires_a_new_import_id()
    {
        Harness harness = new(FolderPreview());
        int imports = 0;
        harness.Service.ImportHandler = (request, _) =>
        {
            imports++;
            if (imports == 1)
            {
                throw new SoftwareImportException(
                    SoftwareImportCode.Failed,
                    SoftwareImportPhase.Publish,
                    SoftwareImportCommitKnowledge.Confirmed);
            }
            return Task.FromResult(CommittedReceipt(
                request.ImportOperationId));
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        Guid first = harness.Service.ImportRequests.Single()
            .ImportOperationId;
        Assert.Equal(first, harness.ViewModel.ImportOperationId);

        harness.ViewModel.DisplayName = "Changed manifest";
        Assert.Equal(Guid.Empty, harness.ViewModel.ImportOperationId);
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Service.ImportRequests.Count);
        Assert.NotEqual(
            first,
            harness.Service.ImportRequests[1].ImportOperationId);
        Assert.Empty(harness.Service.GetIds);
    }

    [Fact]
    public async Task Launch_candidate_search_does_not_reissue_import_id_until_file_selection_changes()
    {
        Harness harness = new(CandidateSearchPreview());
        harness.Service.ImportHandler = (_, _) =>
            Task.FromException<SoftwareImportReceipt>(
                new SoftwareImportException(
                    SoftwareImportCode.Failed,
                    SoftwareImportPhase.Publish,
                    SoftwareImportCommitKnowledge.Confirmed));
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row =
            Assert.Single(harness.ViewModel.LaunchEntries);
        row.CandidateQuery = "launcher";
        row.CandidateSelection = "Alpha/Launcher.EXE";
        row.SelectCandidateCommand.Execute(null);
        row.ArgumentsText = "--first\nvalue two";
        row.RelativeWorkingDirectory = "Alpha";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        Guid first = harness.Service.ImportRequests.Single()
            .ImportOperationId;
        Assert.NotEqual(Guid.Empty, first);
        Assert.Equal(first, harness.ViewModel.ImportOperationId);

        row.CandidateQuery = "beta";
        row.CandidateSelection = "Beta/launcher.exe";
        row.ShowAllFiles = true;
        row.ClearCandidateQueryCommand.Execute(null);
        Assert.Equal(first, harness.ViewModel.ImportOperationId);
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        Assert.Equal(2, harness.Service.ImportRequests.Count);
        Assert.Equal(
            first,
            harness.Service.ImportRequests[1].ImportOperationId);
        Assert.Equal(first, harness.ViewModel.ImportOperationId);

        row.ShowAllFiles = false;
        row.CandidateQuery = "beta";
        row.CandidateSelection = "Beta/launcher.exe";
        Assert.True(row.SelectCandidateCommand.CanExecute(null));
        row.SelectCandidateCommand.Execute(null);
        Assert.Equal("Beta/launcher.exe", row.RelativeFile);
        Assert.Equal(Guid.Empty, harness.ViewModel.ImportOperationId);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        Assert.Equal(3, harness.Service.ImportRequests.Count);
        SoftwarePackageImportRequest changed =
            harness.Service.ImportRequests[2];
        Assert.NotEqual(first, changed.ImportOperationId);
        SoftwareLaunchEntry selected = Assert.Single(changed.LaunchEntries);
        Assert.Equal("Beta/launcher.exe", selected.RelativeFile);
        Assert.Equal(
            new[] { "--first", "value two" },
            selected.Arguments);
        Assert.Equal("Alpha", selected.RelativeWorkingDirectory);
        Assert.Equal(1, harness.Inspector.Calls);
    }

    [Fact]
    public async Task Large_preview_shares_candidate_scope_across_32_rows_without_rescanning()
    {
        Harness harness = new(LargePreview(300));
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        for (int index = 0; index < 32; index++)
        {
            harness.ViewModel.AddLaunchEntry();
        }

        Assert.Equal(32, harness.ViewModel.LaunchEntries.Count);
        Assert.False(harness.ViewModel.CanAddLaunchEntry);
        Assert.Equal(1, harness.Inspector.Calls);
        SoftwareLaunchEntryEditorViewModel first =
            harness.ViewModel.LaunchEntries[0];
        SoftwareLaunchEntryEditorViewModel second =
            harness.ViewModel.LaunchEntries[1];
        Assert.All(harness.ViewModel.LaunchEntries,
            row => Assert.Equal(300, row.VisibleCandidateCount));
        Assert.Same(first.VisibleCandidates, second.VisibleCandidates);

        first.CandidateQuery = "file-0299";
        Assert.Equal(1, first.VisibleCandidateCount);
        Assert.Equal(300, second.VisibleCandidateCount);
        first.ClearCandidateQueryCommand.Execute(null);
        Assert.Same(first.VisibleCandidates, second.VisibleCandidates);

        first.ShowAllFiles = true;
        Assert.Same(
            harness.ViewModel.RelativeFiles,
            first.VisibleCandidates);
        Assert.Equal(300, first.VisibleCandidateCount);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Old_launch_row_events_cannot_change_or_reissue_a_new_preview_operation()
    {
        Harness harness = new(CandidateSearchPreview("FirstSource"));
        harness.Service.ImportHandler = (_, _) =>
            Task.FromException<SoftwareImportReceipt>(
                new SoftwareImportException(
                    SoftwareImportCode.Failed,
                    SoftwareImportPhase.Publish,
                    SoftwareImportCommitKnowledge.Confirmed));
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel oldRow =
            Assert.Single(harness.ViewModel.LaunchEntries);
        oldRow.CandidateQuery = "launcher";
        oldRow.CandidateSelection = "Alpha/Launcher.EXE";
        oldRow.SelectCandidateCommand.Execute(null);
        oldRow.ArgumentsText = "--old";
        oldRow.RelativeWorkingDirectory = "Alpha";
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        SoftwarePackagePreview second =
            CandidateSearchPreview("SecondSource");
        harness.FolderPicker.Path = second.SourceFullPath;
        harness.Inspector.Preview = second;
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        Assert.Same(oldRow, Assert.Single(harness.ViewModel.LaunchEntries));
        Assert.True(harness.ViewModel.ReplaceDraftCommand.CanExecute(null));
        harness.ViewModel.ReplaceDraftCommand.Execute(null);
        Assert.Empty(harness.ViewModel.LaunchEntries);
        Assert.Same(second, harness.ViewModel.Preview);

        harness.ViewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel current =
            Assert.Single(harness.ViewModel.LaunchEntries);
        current.CandidateQuery = "launcher";
        current.CandidateSelection = "Alpha/Launcher.EXE";
        current.SelectCandidateCommand.Execute(null);
        current.ArgumentsText = "--new";
        current.RelativeWorkingDirectory = "Alpha";
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        Guid currentOperationId =
            harness.ViewModel.ImportOperationId;
        Assert.NotEqual(Guid.Empty, currentOperationId);
        Assert.Equal(2, harness.Service.ImportRequests.Count);

        oldRow.CandidateQuery = "readme";
        oldRow.ShowAllFiles = true;
        oldRow.CandidateSelection = "Notes/readme.txt";
        oldRow.SelectCandidateCommand.Execute(null);
        oldRow.ArgumentsText = "--late";
        oldRow.RelativeWorkingDirectory = "Notes";
        oldRow.RemoveCommand.Execute(null);

        Assert.Same(current, Assert.Single(harness.ViewModel.LaunchEntries));
        Assert.Equal(currentOperationId,
            harness.ViewModel.ImportOperationId);
        Assert.Equal("Alpha/Launcher.EXE", current.RelativeFile);
        Assert.Equal("--new", current.ArgumentsText);
        Assert.Equal("Alpha", current.RelativeWorkingDirectory);
        Assert.Same(second, harness.ViewModel.Preview);
        Assert.Equal(2, harness.Inspector.Calls);
        Assert.Equal(2, harness.Service.ImportCalls);
        Assert.Same(second, harness.Service.ImportRequests[1].Source);
        SoftwareLaunchEntry requested = Assert.Single(
            harness.Service.ImportRequests[1].LaunchEntries);
        Assert.Equal("Alpha/Launcher.EXE", requested.RelativeFile);
        Assert.Equal(new[] { "--new" }, requested.Arguments);
        Assert.Equal("Alpha", requested.RelativeWorkingDirectory);
    }

    [Fact]
    public async Task Unknown_commit_queries_same_id_and_never_imports_twice()
    {
        Harness harness = new(FolderPreview());
        var retained = new TrackedAsyncDisposable();
        SoftwareImportException unknown = new(
            SoftwareImportCode.Failed,
            SoftwareImportPhase.Publish,
            SoftwareImportCommitKnowledge.Unknown,
            retainedResource: retained);
        harness.Service.ImportHandler = (_, _) =>
            Task.FromException<SoftwareImportReceipt>(unknown);
        harness.Service.GetResponses.Enqueue(null);
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Guid operationId = harness.Service.ImportRequests.Single()
            .ImportOperationId;
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);
        Assert.False(harness.ViewModel.IsCommitted);
        Assert.Same(unknown, harness.ViewModel.ActiveFailure);
        Assert.Same(retained, harness.ViewModel.RetainedResource);
        Assert.Single(harness.Service.GetIds);
        Assert.All(harness.Service.GetIds,
            id => Assert.Equal(operationId, id));
        harness.ViewModel.MarkCancelled();
        Assert.False(harness.ViewModel.WasCancelled);
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);

        harness.Service.GetResponses.Enqueue(CommittedReceipt(operationId));
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.Service.ImportCalls);
        Assert.Equal(2, harness.Service.GetIds.Count);
        Assert.All(harness.Service.GetIds,
            id => Assert.Equal(operationId, id));
        Assert.True(harness.ViewModel.IsCommitted);
        Assert.False(harness.ViewModel.CommitOutcomeUnknown);
        Assert.True(harness.ViewModel.CleanupPending);
        Assert.Same(retained, harness.ViewModel.RetainedResource);
        Assert.Same(unknown, harness.ViewModel.ActiveFailure);
        harness.ViewModel.MarkCancelled();
        Assert.False(harness.ViewModel.WasCancelled);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_commit_shape_is_not_promoted_to_committed(
        bool failFromQuery)
    {
        Harness harness = new(FolderPreview());
        var retained = new TrackedAsyncDisposable();
        SoftwareImportException? unknownFailure = null;
        int getAttempts = 0;
        harness.Service.GetHandler = (operationId, _) =>
        {
            getAttempts++;
            if (failFromQuery && getAttempts == 1)
            {
                unknownFailure = UnknownWithCommittedShape(
                    operationId, retained);
                return Task.FromException<SoftwareImportReceipt?>(
                    unknownFailure);
            }
            return Task.FromResult<SoftwareImportReceipt?>(null);
        };
        int importAttempts = 0;
        harness.Service.ImportHandler = (request, _) =>
        {
            importAttempts++;
            return failFromQuery && importAttempts == 1
                ? Task.FromException<SoftwareImportReceipt>(
                    new SoftwareImportException(
                        SoftwareImportCode.Failed,
                        SoftwareImportPhase.Publish,
                        SoftwareImportCommitKnowledge.Confirmed))
                : Task.FromException<SoftwareImportReceipt>(
                    unknownFailure = UnknownWithCommittedShape(
                        request.ImportOperationId, retained));
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        if (failFromQuery)
        {
            await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        }

        Guid operationId = harness.Service.ImportRequests[0]
            .ImportOperationId;
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);
        Assert.False(harness.ViewModel.IsCommitted);
        Assert.Null(harness.ViewModel.CommittedReceipt);
        Assert.False(harness.ViewModel.CleanupPending);
        Assert.Same(unknownFailure, harness.ViewModel.ActiveFailure);
        Assert.Same(retained, harness.ViewModel.RetainedResource);
        Assert.All(harness.Service.GetIds,
            id => Assert.Equal(operationId, id));
        Assert.Equal(failFromQuery ? 2 : 1,
            harness.Service.GetIds.Count);
        Assert.Equal(1, harness.Service.ImportCalls);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Fact]
    public async Task Recovery_required_with_retained_owner_uses_same_id_unknown_query()
    {
        Harness harness = new(FolderPreview());
        var retained = new TrackedAsyncDisposable();
        var recovery = new SoftwareImportException(
            SoftwareImportCode.RecoveryRequired,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.NotAttempted,
            retainedResource: retained);
        harness.Service.ImportHandler = (_, _) =>
            Task.FromException<SoftwareImportReceipt>(recovery);
        harness.Service.GetResponses.Enqueue(null);
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Guid operationId = harness.Service.ImportRequests.Single()
            .ImportOperationId;
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);
        Assert.False(harness.ViewModel.IsCommitted);
        Assert.Same(recovery, harness.ViewModel.ActiveFailure);
        Assert.Same(retained, harness.ViewModel.RetainedResource);
        Assert.Equal(operationId, Assert.Single(harness.Service.GetIds));
        Assert.Equal(1, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Committed_with_cleanup_warning_is_terminal_and_not_reimported()
    {
        Harness harness = new(FolderPreview());
        var retained = new TrackedAsyncDisposable();
        var cleanupFailure = new IOException("fixture.cleanup_unknown");
        SoftwareImportException? warning = null;
        harness.Service.ImportHandler = (request, _) =>
        {
            warning = new SoftwareImportException(
                SoftwareImportCode.CleanupUnknown,
                SoftwareImportPhase.Cleanup,
                SoftwareImportCommitKnowledge.Confirmed,
                operation: CommittedReceipt(request.ImportOperationId),
                cleanupFailures: [cleanupFailure],
                retainedResource: retained);
            return Task.FromException<SoftwareImportReceipt>(warning);
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsCommitted);
        Assert.True(harness.ViewModel.CleanupPending);
        Assert.False(harness.ViewModel.CommitOutcomeUnknown);
        Assert.NotNull(warning);
        Assert.Same(warning, harness.ViewModel.ActiveFailure);
        Assert.Same(retained, harness.ViewModel.RetainedResource);
        Assert.Equal(1, harness.Service.ImportCalls);
        Assert.Equal(0, harness.Service.GetCalls);
        Assert.False(harness.ViewModel.SubmitCommand.CanExecute(null));
        harness.ViewModel.RequestCancellation();
        harness.ViewModel.MarkCancelled();
        Assert.False(harness.ViewModel.WasCancelled);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Fact]
    public async Task Incomplete_committed_receipt_is_unknown_and_queries_the_same_id()
    {
        Harness harness = new(FolderPreview());
        harness.Service.ImportHandler = (request, _) =>
            Task.FromResult(CommittedReceipt(request.ImportOperationId) with
            {
                Package = null
            });
        harness.Service.GetResponses.Enqueue(null);
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Guid operationId = harness.Service.ImportRequests.Single()
            .ImportOperationId;
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);
        Assert.False(harness.ViewModel.IsCommitted);
        Assert.Equal(operationId, harness.ViewModel.ImportOperationId);
        Assert.Equal(operationId, Assert.Single(harness.Service.GetIds));
        Assert.Equal(1, harness.Service.ImportCalls);
    }

    [Theory]
    [InlineData("import-return")]
    [InlineData("confirmed-exception")]
    [InlineData("get-return")]
    [InlineData("get-exception")]
    public async Task Committed_shaped_receipt_for_another_operation_cannot_commit(
        string source)
    {
        Harness harness = new(FolderPreview());
        Guid wrongOperationId = Guid.NewGuid();
        var retained = new TrackedAsyncDisposable();
        bool queryPath = source is "get-return" or "get-exception";
        int getCalls = 0;
        harness.Service.GetHandler = (operationId, _) =>
        {
            getCalls++;
            if (source == "get-return" && getCalls == 1)
            {
                return Task.FromResult<SoftwareImportReceipt?>(
                    CommittedReceipt(wrongOperationId));
            }
            if (source == "get-exception" && getCalls == 1)
            {
                return Task.FromException<SoftwareImportReceipt?>(
                    new SoftwareImportException(
                        SoftwareImportCode.Failed,
                        SoftwareImportPhase.Commit,
                        SoftwareImportCommitKnowledge.Confirmed,
                        operation: CommittedReceipt(wrongOperationId),
                        retainedResource: retained));
            }
            return Task.FromResult<SoftwareImportReceipt?>(null);
        };
        harness.Service.ImportHandler = (request, _) =>
        {
            if (queryPath)
            {
                return Task.FromException<SoftwareImportReceipt>(
                    new SoftwareImportException(
                        SoftwareImportCode.Failed,
                        SoftwareImportPhase.Publish,
                        SoftwareImportCommitKnowledge.Confirmed));
            }
            return source == "import-return"
                ? Task.FromResult(CommittedReceipt(wrongOperationId))
                : Task.FromException<SoftwareImportReceipt>(
                    new SoftwareImportException(
                        SoftwareImportCode.Failed,
                        SoftwareImportPhase.Commit,
                        SoftwareImportCommitKnowledge.Confirmed,
                        operation: CommittedReceipt(wrongOperationId),
                        retainedResource: retained));
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        if (queryPath)
        {
            await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        }

        Guid currentOperationId = harness.Service.ImportRequests.Single()
            .ImportOperationId;
        Assert.NotEqual(wrongOperationId, currentOperationId);
        Assert.False(harness.ViewModel.IsCommitted);
        Assert.Null(harness.ViewModel.CommittedReceipt);
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);
        Assert.False(harness.ViewModel.CleanupPending);
        Assert.Equal(currentOperationId, harness.ViewModel.ImportOperationId);
        Assert.Equal(1, harness.Service.ImportCalls);
        Assert.All(harness.Service.GetIds,
            id => Assert.Equal(currentOperationId, id));
        Assert.Equal(source == "get-exception" ? 2 : 1,
            harness.Service.GetIds.Count);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Fact]
    public async Task Cancellation_joins_active_operation_without_disposing_shared_service()
    {
        Harness harness = new(FolderPreview());
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Service.ImportHandler = async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("unreachable");
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        Task running = harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(harness.ViewModel.IsBusy);
        Assert.False(harness.ViewModel.SubmitCommand.CanExecute(null));
        Task active = harness.ViewModel.WaitForActiveOperationAsync();
        harness.ViewModel.RequestCancellation();
        await active.WaitAsync(TestContext.Current.CancellationToken);
        await running;

        Assert.True(harness.ViewModel.WasCancelled);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal(1, harness.Service.ImportCalls);
        Assert.Equal(0, harness.Service.DisposeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_joins_an_active_unknown_query_without_escaping_or_marking_cancelled(
        bool cancelInitialQuery)
    {
        Harness harness = new(FolderPreview());
        var retained = new TrackedAsyncDisposable();
        var queryEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseQuery = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Service.ImportHandler = (_, _) =>
            Task.FromException<SoftwareImportReceipt>(
                new SoftwareImportException(
                    SoftwareImportCode.Failed,
                    SoftwareImportPhase.Publish,
                    SoftwareImportCommitKnowledge.Unknown,
                    retainedResource: retained));
        int gets = 0;
        harness.Service.GetHandler = async (_, token) =>
        {
            gets++;
            if (!cancelInitialQuery && gets == 1)
                return null;
            queryEntered.TrySetResult();
            await Task.WhenAny(
                Task.Delay(Timeout.InfiniteTimeSpan, token),
                releaseQuery.Task);
            token.ThrowIfCancellationRequested();
            return null;
        };
        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);
        Task running;
        if (cancelInitialQuery)
        {
            running = harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        }
        else
        {
            await harness.ViewModel.SubmitCommand.ExecuteAsync(null);
            running = harness.ViewModel.SubmitCommand.ExecuteAsync(null);
        }
        await queryEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Guid operationId = harness.ViewModel.ImportOperationId;
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);

        Task active = harness.ViewModel.WaitForActiveOperationAsync();
        harness.ViewModel.RequestCancellation();
        Task joined = Task.WhenAll(running, active);
        try
        {
            await joined.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        }
        catch
        {
            releaseQuery.TrySetResult();
            try { await joined; } catch { }
            throw;
        }

        Assert.True(joined.IsCompletedSuccessfully);
        Assert.True(harness.ViewModel.CommitOutcomeUnknown);
        Assert.False(harness.ViewModel.WasCancelled);
        Assert.False(harness.ViewModel.IsCommitted);
        Assert.Equal(operationId, harness.ViewModel.ImportOperationId);
        Assert.Same(retained, harness.ViewModel.RetainedResource);
        Assert.Equal(1, harness.Service.ImportCalls);
        Assert.Equal(cancelInitialQuery ? 1 : 2,
            harness.Service.GetIds.Count);
        Assert.All(harness.Service.GetIds,
            id => Assert.Equal(operationId, id));
        Assert.Equal(0, harness.Service.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Source_replacement_picker_cancel_keeps_the_complete_edited_draft(bool zip)
    {
        Harness harness = new(CandidateSearchPreview("A"));
        SoftwareImportViewModel viewModel = harness.ViewModel;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        viewModel.DisplayName = "My edited name";
        viewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row = Assert.Single(viewModel.LaunchEntries);
        row.CandidateQuery = "Launcher";
        row.CandidateSelection = "Alpha/Launcher.EXE";
        row.SelectCandidateCommand.Execute(null);
        row.RelativeWorkingDirectory = "Alpha";
        row.ArgumentsText = "--keep";
        var tree = viewModel.InventoryTree;
        harness.FilePicker.Path = null;
        harness.FolderPicker.Path = null;
        if (zip)
            await viewModel.ChooseZipAsync(TestContext.Current.CancellationToken);
        else
            await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);

        Assert.Same(harness.Preview, viewModel.Preview);
        Assert.Same(tree, viewModel.InventoryTree);
        Assert.Same(row, Assert.Single(viewModel.LaunchEntries));
        Assert.Equal("My edited name", viewModel.DisplayName);
        Assert.Equal("Launcher", row.CandidateQuery);
        Assert.Equal("Alpha/Launcher.EXE", row.RelativeFile);
        Assert.Equal("Alpha", row.RelativeWorkingDirectory);
        Assert.Equal("--keep", row.ArgumentsText);
        Assert.True(viewModel.SubmitCommand.CanExecute(null));
        Assert.False(viewModel.WasCancelled);
        Assert.Equal(1, harness.Inspector.Calls);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Source_replacement_inspection_failure_keeps_previous_draft_without_submitting_it()
    {
        Harness harness = new(FolderPreview());
        SoftwareImportViewModel viewModel = harness.ViewModel;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        viewModel.DisplayName = "Keep me";
        string source = viewModel.PreviewSourceText;
        harness.FilePicker.Path = ZipPreview().SourceFullPath;
        harness.Inspector.Failure = new SoftwarePreviewException(
            SoftwarePreviewErrorCode.MemberPathInvalid);

        await viewModel.ChooseZipAsync(TestContext.Current.CancellationToken);

        Assert.Same(harness.Preview, viewModel.Preview);
        Assert.Equal(source, viewModel.PreviewSourceText);
        Assert.Equal("Keep me", viewModel.DisplayName);
        Assert.Contains(SoftwarePreviewErrorCode.MemberPathInvalid,
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.SubmitCommand.CanExecute(null));
        await viewModel.SubmitCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Service.ImportCalls);
        Assert.Equal(Guid.Empty, viewModel.ImportOperationId);
        Assert.True(viewModel.KeepDraftCommand.CanExecute(null));
        Assert.False(viewModel.ReplaceDraftCommand.CanExecute(null));
        Assert.True(viewModel.CanChooseSource);
        harness.FilePicker.Path = null;
        await viewModel.ChooseZipAsync(TestContext.Current.CancellationToken);
        Assert.False(viewModel.SubmitCommand.CanExecute(null));
        viewModel.KeepDraftCommand.Execute(null);
        Assert.True(viewModel.SubmitCommand.CanExecute(null));
        harness.Service.ImportHandler = (request, _) =>
            Task.FromResult(CommittedReceipt(request.ImportOperationId));
        await viewModel.SubmitCommand.ExecuteAsync(null);
        SoftwarePackageImportRequest request = Assert.Single(harness.Service.ImportRequests);
        Assert.Same(harness.Preview, request.Source);
        Assert.Equal("Keep me", request.DisplayName);
    }

    [Theory]
    [InlineData("zh-Hans", "软件导入目标空间", "继续使用原草稿", "改用新来源")]
    [InlineData("en-US", "Import destination space", "Keep current draft", "Switch to new source")]
    public async Task Edited_source_replacement_requires_a_choice_then_a_separate_import(
        string language, string destination, string keep, string replace)
    {
        Harness harness = new(CandidateSearchPreview("first"), language);
        SoftwareImportViewModel viewModel = harness.ViewModel;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        viewModel.DisplayName = "edited";
        SoftwarePackagePreview zip = ZipPreview();
        harness.FilePicker.Path = zip.SourceFullPath;
        harness.Inspector.Preview = zip;
        Assert.Equal(destination, viewModel.TargetSpaceHeading);

        await viewModel.ChooseZipAsync(TestContext.Current.CancellationToken);
        Assert.Equal(keep, viewModel.KeepDraftLabel);
        Assert.Equal(replace, viewModel.ReplaceDraftLabel);
        Assert.Contains(zip.SourceFullPath, viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(harness.Preview.SourceFullPath,
            viewModel.PreviewSourceText, StringComparison.Ordinal);
        Assert.Equal(Visibility.Visible, viewModel.ReplaceDraftVisibility);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanChooseSource);
        Assert.False(viewModel.SubmitCommand.CanExecute(null));
        await viewModel.SubmitCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Service.ImportCalls);
        viewModel.KeepDraftCommand.Execute(null);
        viewModel.ReplaceDraftCommand.Execute(null);
        Assert.Equal("edited", viewModel.DisplayName);
        Assert.Same(harness.Preview, viewModel.Preview);
        Assert.Equal(Visibility.Collapsed, viewModel.KeepDraftVisibility);
        Assert.True(viewModel.CanChooseSource);

        await viewModel.ChooseZipAsync(TestContext.Current.CancellationToken);
        viewModel.ReplaceDraftCommand.Execute(null);
        viewModel.KeepDraftCommand.Execute(null);
        Assert.Equal(Visibility.Collapsed, viewModel.ReplaceDraftVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.KeepDraftVisibility);
        Assert.Same(zip, viewModel.Preview);
        Assert.Equal("SampleApp", viewModel.DisplayName);
        Assert.True(viewModel.CanEdit);
        Assert.Equal(Guid.Empty, viewModel.ImportOperationId);
        Assert.Equal(0, harness.Service.ImportCalls);
        harness.Service.ImportHandler = (request, _) =>
            Task.FromResult(CommittedReceipt(request.ImportOperationId));
        await viewModel.SubmitCommand.ExecuteAsync(null);
        Assert.Same(zip, Assert.Single(harness.Service.ImportRequests).Source);
    }

    [Fact]
    public async Task Replacement_requires_the_selected_identity_and_a_valid_target_tree()
    {
        Harness harness = new(CandidateSearchPreview(Path.Combine("one", "same")));
        SoftwareImportViewModel viewModel = harness.ViewModel;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        var tree = viewModel.InventoryTree;
        SoftwarePackagePreview other = CandidateSearchPreview(Path.Combine("two", "same"));
        harness.FolderPicker.Path = other.SourceFullPath;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        Assert.Contains(SoftwarePreviewErrorCode.SourceChanged, viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Same(harness.Preview, viewModel.Preview);
        Assert.False(viewModel.SubmitCommand.CanExecute(null));

        harness.Inspector.Preview = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory, other.SourceFullPath, null, null,
            [
                new("conflict", SoftwareEntryKind.File, 3, ToolSha),
                new("conflict/child", SoftwareEntryKind.File, 3, ToolSha)
            ], 6, 0, new string('9', 64));
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        Assert.Same(tree, viewModel.InventoryTree);
        Assert.Same(harness.Preview, viewModel.Preview);
        Assert.False(viewModel.ReplaceDraftCommand.CanExecute(null));
        Assert.False(viewModel.SubmitCommand.CanExecute(null));
        Assert.Equal(0, harness.Service.ImportCalls);

        harness.Inspector.Preview = other;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        Assert.Same(other, viewModel.Preview);
        Assert.Equal(Visibility.Collapsed, viewModel.KeepDraftVisibility);
        Assert.True(viewModel.SubmitCommand.CanExecute(null));
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Cancelled_replacement_ignores_a_late_preview_and_keeps_edited_rows()
    {
        Harness harness = new(FolderPreview());
        SoftwareImportViewModel viewModel = harness.ViewModel;
        await viewModel.ChooseFolderAsync(TestContext.Current.CancellationToken);
        viewModel.AddLaunchEntry();
        SoftwareLaunchEntryEditorViewModel row = Assert.Single(viewModel.LaunchEntries);
        row.RelativeFile = "bin/tool.exe";
        row.ArgumentsText = "--keep";
        var next = CandidateSearchPreview();
        harness.Inspector.Preview = next;
        harness.FolderPicker.Path = next.SourceFullPath;
        harness.Inspector.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Inspector.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);

        Task replacement = viewModel.ChooseFolderAsync(cancellation.Token);
        await harness.Inspector.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.SubmitCommand.CanExecute(null));
        Assert.Same(row, Assert.Single(viewModel.LaunchEntries));
        cancellation.Cancel();
        harness.Inspector.Release.SetResult();
        await replacement;

        Assert.True(viewModel.CanEdit);
        Assert.Same(harness.Preview, viewModel.Preview);
        Assert.Same(row, Assert.Single(viewModel.LaunchEntries));
        Assert.Equal("--keep", row.ArgumentsText);
        Assert.Equal(Visibility.Collapsed, viewModel.ReplaceDraftVisibility);
        Assert.Contains("unchanged", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Unsupported_preview_failure_is_reported_without_import()
    {
        Harness harness = new(FolderPreview());
        harness.Inspector.Failure = new SoftwarePreviewException(
            SoftwarePreviewErrorCode.MemberPathInvalid);

        await harness.ViewModel.ChooseFolderAsync(
            TestContext.Current.CancellationToken);

        Assert.False(harness.ViewModel.HasPreview);
        Assert.False(harness.ViewModel.CanAddLaunchEntry);
        Assert.Contains(
            SoftwarePreviewErrorCode.MemberPathInvalid,
            harness.ViewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(0, harness.Service.GetCalls);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Late_preview_result_after_cancellation_is_discarded()
    {
        Harness harness = new(FolderPreview());
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Inspector.Started = entered;
        harness.Inspector.Release = release;
        using var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);

        Task choosing = harness.ViewModel.ChooseFolderAsync(cancellation.Token);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        release.TrySetResult();
        await choosing;

        Assert.Null(harness.ViewModel.Preview);
        Assert.False(harness.ViewModel.HasPreview);
        Assert.Empty(harness.ViewModel.RelativeFiles);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal(0, harness.Service.ImportCalls);
    }

    [Fact]
    public async Task Unmanaged_dialog_service_is_unavailable_without_touching_a_window()
    {
        var dialog = new WindowsSoftwareImportDialogService(
            new EmptyServiceProvider(),
            new WindowContext(),
            new FakeFilePicker(),
            new FakeFolderPicker(),
            SpacePresentation(
                "11111111-2222-4333-8444-555555555555",
                "Unavailable host"));

        SoftwareImportDialogResult result = await dialog.ShowAsync(
            TestContext.Current.CancellationToken);

        Assert.False(dialog.IsAvailable);
        Assert.False(result.Committed);
        Assert.False(result.Cancelled);
        Assert.Null(result.Receipt);
        Assert.Equal(
            WindowsSoftwareImportDialogService.UnavailableCode,
            result.ErrorCode);
    }

    [Fact]
    public async Task Available_dialog_requires_host_lifetime_before_window_access()
    {
        Harness harness = new();
        var services = new FixedServiceProvider(
            new Dictionary<Type, object>
            {
                [typeof(ISoftwarePackageImportService)] = harness.Service,
                [typeof(ISoftwarePackageInspector)] = harness.Inspector,
            });
        var dialog = new WindowsSoftwareImportDialogService(
            services,
            new WindowContext(),
            new FakeFilePicker(),
            new FakeFolderPicker(),
            SpacePresentation(
                "11111111-2222-4333-8444-555555555555",
                "Managed host"));

        Assert.True(dialog.IsAvailable);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => dialog.ShowAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(
            "11111111-2222-4333-8444-555555555555",
            dialog.SpaceIdentity.FullSpaceId);
    }

    [Fact]
    public void Dialog_service_keeps_same_name_and_short_id_hosts_distinct()
    {
        Harness first = new();
        Harness second = new();
        var firstServices = new FixedServiceProvider(
            new Dictionary<Type, object>
            {
                [typeof(ISoftwarePackageImportService)] = first.Service,
                [typeof(ISoftwarePackageInspector)] = first.Inspector,
            });
        var secondServices = new FixedServiceProvider(
            new Dictionary<Type, object>
            {
                [typeof(ISoftwarePackageImportService)] = second.Service,
                [typeof(ISoftwarePackageInspector)] = second.Inspector,
            });
        DesktopSpaceIdentityPresentation firstSpace = SpacePresentation(
            "11111111-2222-4333-8444-aaaa12345678",
            "Duplicate");
        DesktopSpaceIdentityPresentation secondSpace = SpacePresentation(
            "99999999-8888-4777-8666-bbbb12345678",
            "Duplicate");

        var firstDialog = new WindowsSoftwareImportDialogService(
            firstServices,
            new WindowContext(),
            new FakeFilePicker(),
            new FakeFolderPicker(),
            firstSpace);
        var secondDialog = new WindowsSoftwareImportDialogService(
            secondServices,
            new WindowContext(),
            new FakeFilePicker(),
            new FakeFolderPicker(),
            secondSpace);

        Assert.Equal(firstSpace.DisplayName, secondSpace.DisplayName);
        Assert.Equal(firstSpace.ShortSpaceId, secondSpace.ShortSpaceId);
        Assert.NotEqual(
            firstDialog.SpaceIdentity.FullSpaceId,
            secondDialog.SpaceIdentity.FullSpaceId);
        Assert.Contains(
            firstSpace.FullSpaceId,
            firstDialog.SpaceIdentity.IdAccessibleName,
            StringComparison.Ordinal);
        Assert.Contains(
            secondSpace.FullSpaceId,
            secondDialog.SpaceIdentity.IdAccessibleName,
            StringComparison.Ordinal);
    }

    private static DesktopSpaceIdentityPresentation SpacePresentation(
        string id,
        string displayName)
    {
        SpaceId spaceId = SpaceId.Parse(id);
        var context = new SpaceContext(
            new SpaceDescriptor(spaceId, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                @"C:\spaces\" + spaceId.ToString(),
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));
        return new DesktopSpaceIdentityPresentation(
            new DesktopSpaceIdentity(context),
            UiStringTestData.FromResources("en-US"));
    }

    private static SoftwarePackagePreview ZipPreview()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "SampleApp.zip");
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.ZipArchive,
            path,
            512,
            ZipSha,
            [
                new("assets", SoftwareEntryKind.Directory, 0,
                    zipDosLastWrite: 1),
                new("assets/sample.png", SoftwareEntryKind.File, 3, ImageSha,
                    compressedLength: 2, crc32: 1, zipDosLastWrite: 1),
                new("readme.txt", SoftwareEntryKind.File, 4, ReadmeSha,
                    compressedLength: 1, crc32: 2, zipDosLastWrite: 1)
            ],
            totalFileBytes: 7,
            totalCompressedBytes: 3,
            inventorySha256: new string('6', 64));
    }

    private static string FindSource(string relativePath)
    {
        for (DirectoryInfo? current =
                 new(AppContext.BaseDirectory);
             current is not null;
             current = current.Parent)
        {
            string candidate = Path.Combine(
                current.FullName,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop",
                relativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        throw new FileNotFoundException(
            "Desktop source file was not found.",
            relativePath);
    }

    private static SoftwarePackagePreview FolderPreview()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "SampleFolder");
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            path,
            null,
            null,
            [
                new("bin", SoftwareEntryKind.Directory, 0),
                new("bin/tool.exe", SoftwareEntryKind.File, 3, ToolSha),
                new("empty", SoftwareEntryKind.Directory, 0),
                new("readme.txt", SoftwareEntryKind.File, 4, ReadmeSha)
            ],
            totalFileBytes: 7,
            totalCompressedBytes: 0,
            inventorySha256: new string('7', 64));
    }

    private static SoftwarePackagePreview CandidateSearchPreview(
        string sourceName = "CandidateSearchFolder")
    {
        string path = Path.Combine(
            Path.GetTempPath(), sourceName);
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            path,
            null,
            null,
            [
                new("Alpha", SoftwareEntryKind.Directory, 0),
                new("Alpha/Launcher.EXE", SoftwareEntryKind.File, 3, ToolSha),
                new("Alpha/Launcher.exe.bak", SoftwareEntryKind.File, 3, ImageSha),
                new("Beta", SoftwareEntryKind.Directory, 0),
                new("Beta/launcher.exe", SoftwareEntryKind.File, 3, ToolSha),
                new("Fake.exe", SoftwareEntryKind.Directory, 0),
                new("Notes", SoftwareEntryKind.Directory, 0),
                new("Notes/readme.txt", SoftwareEntryKind.File, 4, ReadmeSha),
                new("Tools", SoftwareEntryKind.Directory, 0),
                new("Tools/Same [x].file.exe", SoftwareEntryKind.File, 3, ToolSha)
            ],
            totalFileBytes: 16,
            totalCompressedBytes: 0,
            inventorySha256: new string('9', 64));
    }

    private static SoftwarePackagePreview LargePreview(int fileCount)
    {
        var entries = new List<SoftwarePackageEntry>
        {
            new("payload", SoftwareEntryKind.Directory, 0)
        };
        for (int index = 0; index < fileCount; index++)
        {
            entries.Add(new(
                $"payload/file-{index:D4}.exe",
                SoftwareEntryKind.File,
                1,
                ToolSha));
        }
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(Path.GetTempPath(), "LargeCandidatePreview"),
            null,
            null,
            entries,
            totalFileBytes: fileCount,
            totalCompressedBytes: 0,
            inventorySha256: new string('A', 64));
    }

    private static SoftwarePackagePreview ImplicitParentZipPreview()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "ImplicitParent.zip");
        return new SoftwarePackagePreview(
            SoftwarePackageSourceKind.ZipArchive,
            path,
            128,
            ZipSha,
            [
                new("Bin/App.exe", SoftwareEntryKind.File, 3, ToolSha,
                    compressedLength: 1, crc32: 1, zipDosLastWrite: 1)
            ],
            totalFileBytes: 3,
            totalCompressedBytes: 1,
            inventorySha256: new string('8', 64));
    }

    private static SoftwareImportReceipt CommittedReceipt(
        Guid operationId)
    {
        Guid packageId = Guid.NewGuid();
        Guid publicationId = Guid.NewGuid();
        Guid stageOperationId = Guid.NewGuid();
        var container = new RootIdentity(
            1, new string('1', 32));
        var payload = new RootIdentity(
            1, new string('2', 32));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string relative = ".tracefold-software-publication-"
            + publicationId.ToString("N") + "/payload";
        var target = new SoftwarePublicationTargetBinding(
            stageOperationId,
            publicationId,
            container,
            payload,
            ".tracefold-software-publication-"
                + publicationId.ToString("N"),
            relative,
            PayloadSha,
            now);
        var published = new SoftwarePublishedBinding(
            target, payload, relative, now);
        var snapshot = new SoftwarePackageSnapshot(
            packageId,
            operationId,
            publicationId,
            relative,
            PayloadSha,
            PayloadVersion: 1,
            TotalFileBytes: 7,
            FileCount: 2,
            DirectoryCount: 2,
            MetadataVersion: 1,
            LifecycleVersion: 1);
        return new SoftwareImportReceipt(
            operationId,
            packageId,
            "fixture-intent",
            SoftwareImportState.Committed,
            Published: published,
            Package: snapshot);
    }

    private static SoftwareImportException UnknownWithCommittedShape(
        Guid operationId,
        IAsyncDisposable retained) =>
        new(
            SoftwareImportCode.Failed,
            SoftwareImportPhase.Publish,
            SoftwareImportCommitKnowledge.Unknown,
            operation: CommittedReceipt(operationId),
            retainedResource: retained);

    private sealed class Harness
    {
        public Harness(
            SoftwarePackagePreview? preview = null,
            string language = "en-US")
        {
            Preview = preview ?? FolderPreview();
            Inspector = new FakeInspector(Preview);
            FilePicker = new FakeFilePicker
            {
                Path = Preview.SourceFullPath
            };
            FolderPicker = new FakeFolderPicker
            {
                Path = Preview.SourceFullPath
            };
            Service = new FakeImportService();
            WriteGate = new FakeWriteGate();
            ViewModel = new SoftwareImportViewModel(
                Service,
                Inspector,
                FilePicker,
                FolderPicker,
                UiStringTestData.FromResources(language),
                WriteGate);
        }

        public SoftwarePackagePreview Preview { get; }
        public FakeInspector Inspector { get; }
        public FakeFilePicker FilePicker { get; }
        public FakeFolderPicker FolderPicker { get; }
        public FakeImportService Service { get; }
        public FakeWriteGate WriteGate { get; }
        public SoftwareImportViewModel ViewModel { get; }
    }

    private sealed class FakeInspector(
        SoftwarePackagePreview preview) : ISoftwarePackageInspector
    {
        public SoftwarePackagePreview Preview { get; set; } = preview;
        public Exception? Failure { get; set; }
        public TaskCompletionSource? Started { get; set; }
        public TaskCompletionSource? Release { get; set; }
        public int Calls { get; private set; }
        public List<SoftwarePreviewRequest> Requests { get; } = [];

        public async Task<SoftwarePackagePreview> InspectAsync(
            SoftwarePreviewRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Requests.Add(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (Started is not null && Release is not null)
            {
                Started.TrySetResult();
                await Release.Task;
            }
            if (Failure is not null)
                throw Failure;
            return Preview;
        }
    }

    private sealed class FakeFilePicker : IFilePathPicker
    {
        public string? Path { get; set; }
        public int Calls { get; private set; }
        public List<string> Extensions { get; } = [];

        public Task<string?> PickFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken)
        {
            _ = title;
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            Extensions.Clear();
            Extensions.AddRange(extensions);
            return Task.FromResult(Path);
        }
    }

    private sealed class FakeFolderPicker : IFolderPicker
    {
        public string? Path { get; set; }
        public int Calls { get; private set; }

        public Task<string?> PickFolderAsync(
            string title,
            CancellationToken cancellationToken)
        {
            _ = title;
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Path);
        }
    }

    private sealed class FakeImportService
        : ISoftwarePackageImportService, IAsyncDisposable
    {
        public Queue<SoftwareImportReceipt?> GetResponses { get; } = [];
        public List<Guid> GetIds { get; } = [];
        public List<SoftwarePackageImportRequest> ImportRequests { get; } = [];
        public Func<SoftwarePackageImportRequest, CancellationToken,
            Task<SoftwareImportReceipt>>? ImportHandler { get; set; }
        public Func<Guid, CancellationToken,
            Task<SoftwareImportReceipt?>>? GetHandler { get; set; }
        public int GetCalls => GetIds.Count;
        public int ImportCalls => ImportRequests.Count;
        public int DisposeCalls { get; private set; }

        public Task<SoftwareImportReceipt?> GetImportAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            GetIds.Add(importOperationId);
            cancellationToken.ThrowIfCancellationRequested();
            if (GetHandler is not null)
            {
                return GetHandler(importOperationId, cancellationToken);
            }
            return Task.FromResult(
                GetResponses.Count == 0
                    ? null
                    : GetResponses.Dequeue());
        }

        public Task<SoftwareImportReceipt> ImportAsync(
            SoftwarePackageImportRequest request,
            CancellationToken cancellationToken)
        {
            ImportRequests.Add(request);
            cancellationToken.ThrowIfCancellationRequested();
            return ImportHandler is null
                ? Task.FromResult(CommittedReceipt(request.ImportOperationId))
                : ImportHandler(request, cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeWriteGate : IUiWriteGate
    {
        public int BeginCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public bool Accepting { get; private set; } = true;

        public IMediaOperationLease Begin(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Accepting) throw new MediaOperationRejectedException();
            BeginCalls++;
            return new Lease(cancellationToken, () => DisposeCalls++);
        }

        public void StopAccepting() => Accepting = false;

        private sealed class Lease(
            CancellationToken cancellationToken,
            Action release) : IMediaOperationLease
        {
            public CancellationToken CancellationToken { get; } =
                cancellationToken;

            public ValueTask DisposeAsync()
            {
                release();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class TrackedAsyncDisposable : IAsyncDisposable
    {
        public int DisposeCalls { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            _ = serviceType;
            return null;
        }
    }

    private sealed class FixedServiceProvider(
        IReadOnlyDictionary<Type, object> services) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            services.TryGetValue(serviceType, out object? service)
                ? service
                : null;
    }
}
