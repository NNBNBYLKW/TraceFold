using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class SettingsDiagnosticsStructureTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void Settings_folder_form_is_responsive_and_keeps_its_contract()
    {
        string xaml = File.ReadAllText(DesktopSource("Pages", "SettingsPage.xaml"));
        XDocument document = XDocument.Parse(xaml);

        Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "StackPanel"
            && (string?)element.Attributes().FirstOrDefault(attribute =>
                attribute.Name.LocalName == "Name") == "SettingsFolderForm");
        Assert.Contains("TraceFoldPagePadding", xaml, StringComparison.Ordinal);
        Assert.Contains("VisualStateGroup", xaml, StringComparison.Ordinal);
        Assert.Contains("AdaptiveTrigger", xaml, StringComparison.Ordinal);
        Assert.Contains("MinWindowWidth=\"1280\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("MinWidth=\"420\"", xaml, StringComparison.Ordinal);
        XElement rootGrid = Assert.Single(document.Root!.Elements(), element =>
            element.Name.LocalName == "Grid");
        Assert.Contains(rootGrid.Elements(), element =>
            element.Name.LocalName == "VisualStateManager.VisualStateGroups");
        XElement compact = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "VisualState"
            && (string?)element.Attributes().FirstOrDefault(attribute =>
                attribute.Name.LocalName == "Name") == "CompactFolderRows");
        Assert.Contains(compact.Descendants(), element =>
            element.Name.LocalName == "AdaptiveTrigger"
            && (string?)element.Attribute("MinWindowWidth") == "0");
        XElement form = ElementByAutomationId(document, "SettingsFolderForm");
        Assert.Equal("Stretch", (string?)form.Attribute("HorizontalAlignment"));

        AssertChineseAccessibleName(ElementByAutomationId(document, "SettingsStatusMessage"));
        AssertChineseAccessibleName(form);

        Assert.Single(document.Descendants(), element => element.Name.LocalName == "TabView");
        Assert.Equal(4, document.Descendants()
            .Count(element => element.Name.LocalName == "TabViewItem"));
        Assert.Equal(4, document.Descendants(Presentation + "TabViewItem")
            .Select(item => Assert.Single(
                item.Elements(Presentation + "ScrollViewer")))
            .Count());
        XElement originalsScroll = Assert.Single(
            document.Descendants(Presentation + "ScrollViewer"),
            element => (string?)element.Attribute("MaxHeight") == "280");
        Assert.Equal(
            "Disabled",
            (string?)originalsScroll.Attribute("HorizontalScrollMode"));
        Assert.Single(
            originalsScroll.Descendants(Presentation + "ItemsControl"),
            element => AutomationId(element) == "DataProtectionReviewOriginals");
    }

    [Fact]
    public void Settings_uses_four_fixed_native_tabs_with_folder_settings_first()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        XElement tabs = ElementByAutomationId(document, "SettingsTabs");

        Assert.Equal("TabView", tabs.Name.LocalName);
        Assert.Equal("False", Attribute(tabs, "IsAddTabButtonVisible"));
        Assert.Equal("0", Attribute(tabs, "SelectedIndex"));

        XElement[] items = tabs.Elements(Presentation + "TabViewItem").ToArray();
        Assert.Equal(4, items.Length);
        Assert.Equal("FolderSettingsTab", AutomationId(items[0]));
        Assert.Equal("ReadOnlyIpcTab", Attribute(items[1], "Name"));
        Assert.Equal("SystemDiagnosticsTab", AutomationId(items[2]));
        Assert.Equal("DataSpacesTab", AutomationId(items[3]));
        Assert.All(items, item =>
            Assert.Equal("False", Attribute(item, "IsClosable")));
        Assert.Equal("文件夹与扫描", Attribute(items[0], "Header"));
        Assert.Equal("外部只读连接", Attribute(items[1], "Header"));
        Assert.Equal("系统诊断", Attribute(items[2], "Header"));
        Assert.Equal(
            "{x:Bind DataSpaces.TabTitle}",
            Attribute(items[3], "Header"));
    }

    [Fact]
    public void Settings_preserves_folder_controls_and_exposes_diagnostic_header()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        string[] pageIds =
        [
            "SettingsTabs", "FolderSettingsTab", "SystemDiagnosticsTab",
            "DataSpacesTab",
            "DiagnosticsOverallStatus", "DiagnosticsLastChecked",
            "DiagnosticsRefreshButton", "DiagnosticsCopySummaryButton"
        ];
        string[] existingIds =
        [
            "InboxFolderPath", "PickInboxFolder", "LibraryFolderPath",
            "PickLibraryFolder", "WorkFolderPath", "PickWorkFolder",
            "LastScanStatus", "AutoScanToggle", "AutoScanIntervalSelector",
            "AutoScanCustomInterval", "PageRefreshToggle",
            "PageRefreshIntervalSelector", "PageRefreshCustomInterval",
            "ProcessingToolStatus",
            "SettingsValidationErrors", "SaveFolderSettings"
        ];

        foreach (string id in pageIds.Concat(existingIds))
        {
            _ = Assert.Single(ElementsByAutomationId(document, id));
        }

        AssertChineseAccessibleName(
            ElementByAutomationId(document, "DiagnosticsRefreshButton"));
        AssertChineseAccessibleName(
            ElementByAutomationId(document, "DiagnosticsCopySummaryButton"));
    }

    [Fact]
    public void Diagnostic_templates_bind_stable_ids_and_accessible_status()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        XElement group = ElementByName(document, "DiagnosticGroupRoot");
        XElement item = ElementByName(document, "DiagnosticItemRoot");
        XElement error = ElementByName(document, "DiagnosticErrorCode");
        XElement action = ElementByName(document, "DiagnosticActionButton");

        Assert.Equal("{x:Bind AutomationId}", AutomationId(group));
        Assert.Equal("{x:Bind AccessibleName}", AutomationName(group));
        Assert.Equal("{x:Bind AutomationId}", AutomationId(item));
        Assert.Equal("{x:Bind AccessibleName}", AutomationName(item));
        Assert.Equal("{x:Bind ErrorCodeAutomationId}", AutomationId(error));
        Assert.Equal("{x:Bind AutomationId}", AutomationId(action));
        Assert.Equal("{x:Bind AutomationName}", AutomationName(action));
        AssertChineseAccessibleName(
            ElementByAutomationId(document, "SettingsTabs"));
        AssertChineseAccessibleName(error);

        Assert.NotNull(item.Descendants().SingleOrDefault(element =>
            Attribute(element, "Glyph") == "{x:Bind IconGlyph}"));
        Assert.NotNull(item.Descendants().SingleOrDefault(element =>
            Attribute(element, "Text") == "{x:Bind StatusText}"));
        Assert.NotNull(item.Descendants().SingleOrDefault(element =>
            Attribute(element, "Text") == "{x:Bind Title}"));
    }

    [Fact]
    public void Diagnostic_facts_and_actions_remain_visible_for_healthy_items()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        XElement issueDetails = ElementByName(document, "DiagnosticIssueDetails");
        XElement facts = ElementByName(document, "DiagnosticFacts");
        XElement actions = ElementByName(document, "DiagnosticActions");

        Assert.Equal("{x:Bind DetailsVisibility}",
            Attribute(issueDetails, "Visibility"));
        Assert.DoesNotContain(facts, issueDetails.Descendants());
        Assert.DoesNotContain(actions, issueDetails.Descendants());
        Assert.Equal("{x:Bind Facts}", Attribute(facts, "ItemsSource"));
        Assert.Equal("{x:Bind Actions}", Attribute(actions, "ItemsSource"));
    }

    [Fact]
    public void Backup_request_preview_precedes_creation_and_binds_full_identity()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        XElement preview = ElementByAutomationId(
            document,
            "DataProtectionBackupRequestPreview");
        XElement create = ElementByAutomationId(
            document,
            "CreateDataProtectionBackup");
        XElement space = ElementByAutomationId(
            document,
            "DataProtectionBackupRequestSpace");
        XElement spaceId = ElementByAutomationId(
            document,
            "DataProtectionBackupRequestSpaceId");
        XElement scope = ElementByAutomationId(
            document,
            "DataProtectionBackupRequestScope");
        XElement count = ElementByAutomationId(
            document,
            "DataProtectionBackupRequestOriginalCount");
        XElement[] elements = document.Descendants().ToArray();

        Assert.True(Array.IndexOf(elements, preview)
            < Array.IndexOf(elements, create));
        Assert.Equal(
            "{x:Bind DataProtection.HostIdentityDisplayName}",
            Attribute(space, "Text"));
        Assert.Equal(
            "{x:Bind DataProtection.HostIdentityFullSpaceId}",
            Attribute(spaceId, "Text"));
        Assert.Equal(
            "True",
            Attribute(spaceId, "IsTextSelectionEnabled"));
        Assert.Equal(
            "{x:Bind DataProtection.BackupRequestScopeText, Mode=OneWay}",
            Attribute(scope, "Text"));
        Assert.Equal(
            "{x:Bind DataProtection.BackupRequestOriginalCountText, Mode=OneWay}",
            Attribute(count, "Text"));
    }

    [Fact]
    public void Created_backup_folder_action_is_separate_from_inspection_and_restore()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        XElement inspect = ElementByAutomationId(
            document,
            "InspectCreatedDataProtectionBackup");
        XElement open = ElementByAutomationId(
            document,
            "OpenCreatedDataProtectionBackupFolder");
        XElement status = ElementByAutomationId(
            document,
            "OpenCreatedDataProtectionBackupFolderStatus");
        XElement backupStatus = ElementByAutomationId(
            document,
            "DataProtectionBackupStatus");

        Assert.Equal("Button", open.Name.LocalName);
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderCommand}",
            Attribute(open, "Command"));
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderLabel}",
            Attribute(open, "Content"));
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderHelpText, Mode=OneWay}",
            Attribute(open, "AutomationProperties.HelpText"));
        Assert.Equal(
            "{x:Bind DataProtection.CanOpenCreatedBackupFolder, Mode=OneWay}",
            Attribute(open, "IsEnabled"));
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderVisibility, Mode=OneWay}",
            Attribute(open, "Visibility"));
        Assert.Equal(
            inspect.Parent,
            open.Parent);
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderStatusMessage, Mode=OneWay}",
            Attribute(status, "Text"));
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderStatusVisibility, Mode=OneWay}",
            Attribute(status, "Visibility"));
        Assert.NotSame(backupStatus, status);
        Assert.Equal(
            "TextBlock",
            status.Name.LocalName);
    }

    [Fact]
    public async Task Code_behind_activates_cancels_and_focuses_only_registered_fields()
    {
        string code = await File.ReadAllTextAsync(
            DesktopSource("Pages", "SettingsPage.xaml.cs"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "DiagnosticsViewModel.ActivateAsync",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "DiagnosticsViewModel.CancelCurrentRun",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "SystemDiagnosticActionTarget.InboxDirectory => InboxFolderPath",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "SystemDiagnosticActionTarget.LibraryDirectory => LibraryFolderPath",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "SystemDiagnosticActionTarget.WorkDirectory => WorkFolderPath",
            code,
            StringComparison.Ordinal);
        Assert.Contains("folderField.Focus", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Facts", code, StringComparison.Ordinal);
        Assert.DoesNotContain("explorer.exe", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagnostics_controls_keep_native_keyboard_and_readability_contracts()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        foreach (string id in new[]
        {
            "SystemDiagnosticsTab",
            "DiagnosticsRefreshButton",
            "DiagnosticsCopySummaryButton",
            "InboxFolderPath",
            "LibraryFolderPath",
            "WorkFolderPath"
        })
        {
            XElement control = ElementByAutomationId(document, id);
            Assert.NotEqual("False", Attribute(control, "IsTabStop"));
        }

        XElement action = ElementByName(document, "DiagnosticActionButton");
        Assert.Equal("Button", action.Name.LocalName);
        Assert.Equal("{x:Bind ExecuteCommand}", Attribute(action, "Command"));
        Assert.NotEqual("False", Attribute(action, "IsTabStop"));

        XElement tabs = ElementByAutomationId(document, "SettingsTabs");
        Assert.Equal(
            "OnSettingsTabSelectionChanged",
            Attribute(tabs, "SelectionChanged"));
        Assert.Null(Attribute(tabs, "PointerPressed"));
        Assert.Null(Attribute(tabs, "Tapped"));

        XElement error = ElementByName(document, "DiagnosticErrorCode");
        Assert.Equal("True", Attribute(error, "IsTextSelectionEnabled"));
    }

    [Fact]
    public void Literal_automation_ids_are_unique_and_template_ids_are_bound()
    {
        XDocument document = XDocument.Load(
            DesktopSource("Pages", "SettingsPage.xaml"));
        string[] literalIds = document.Descendants()
            .Select(AutomationId)
            .Where(value => value is not null
                && !value.StartsWith("{x:Bind ", StringComparison.Ordinal))
            .Cast<string>()
            .ToArray();

        Assert.Equal(literalIds.Length, literalIds.Distinct(
            StringComparer.Ordinal).Count());
        foreach (string name in new[]
        {
            "DiagnosticGroupRoot",
            "DiagnosticItemRoot",
            "DiagnosticActionButton"
        })
        {
            Assert.Equal(
                "{x:Bind AutomationId}",
                AutomationId(ElementByName(document, name)));
        }
    }

    private static XElement ElementByAutomationId(
        XDocument document,
        string id) => Assert.Single(ElementsByAutomationId(document, id));

    private static IEnumerable<XElement> ElementsByAutomationId(
        XDocument document,
        string id) => document.Descendants().Where(element =>
            AutomationId(element) == id);

    private static XElement ElementByName(XDocument document, string name) =>
        Assert.Single(document.Descendants(), element =>
            Attribute(element, "Name") == name);

    private static string? AutomationId(XElement element) =>
        Attribute(element, "AutomationProperties.AutomationId");

    private static string? AutomationName(XElement element) =>
        Attribute(element, "AutomationProperties.Name");

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute =>
            attribute.Name.LocalName == localName)?.Value;

    private static void AssertChineseAccessibleName(XElement element)
    {
        string name = Assert.IsType<string>(AutomationName(element));
        Assert.Contains(name, character => character is >= '\u4e00' and <= '\u9fff');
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
}
