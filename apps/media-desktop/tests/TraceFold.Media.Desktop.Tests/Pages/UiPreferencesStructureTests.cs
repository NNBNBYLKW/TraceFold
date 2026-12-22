using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class UiPreferencesStructureTests
{
    private const string ProductRoot = "apps/media-desktop/src/TraceFold.Media.Desktop";

    private static readonly string[] LocalizedXamlFiles =
    [
        "MainWindow.xaml",
        "Shell/ShellPage.xaml",
        "Controls/MediaPreviewControl.xaml",
        "Controls/TaxonomyPickerControl.xaml",
        "Controls/NativeComicReaderControl.xaml",
        "Pages/InboxPage.xaml",
        "Pages/LibraryPage.xaml",
        "Pages/TaxonomyPage.xaml",
        "Pages/SettingsPage.xaml",
        "Dialogs/BatchIngestConfirmationDialog.xaml",
        "Dialogs/BatchMetadataDialog.xaml",
        "Dialogs/ConflictComparisonDialog.xaml",
        "Dialogs/LibraryBatchEditDialog.xaml",
        "Dialogs/TaxonomyMergeDialog.xaml"
    ];

    [Fact]
    public void Preference_controls_use_native_elements_and_localized_uids()
    {
        XDocument page = XDocument.Load(
            FindFile(Path.Combine(
                ProductRoot,
                "Pages",
                "SettingsPage.xaml")));

        XElement language = FindById(page, "UiLanguageSelector");
        XElement appearance = FindById(page, "UiAppearanceSelector");
        XElement save = FindById(page, "SaveUiPreferences");

        Assert.Equal("ComboBox", language.Name.LocalName);
        Assert.Equal("ComboBox", appearance.Name.LocalName);
        Assert.Equal("Button", save.Name.LocalName);
        Assert.Equal(
            "UiPreferencesLanguageSelector",
            language.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value);
        Assert.Equal(
            "UiPreferencesAppearanceSelector",
            appearance.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value);
        Assert.Equal(
            "UiPreferencesSaveButton",
            save.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value);
    }

    [Fact]
    public void Both_resource_languages_define_the_same_nonempty_keys()
    {
        Dictionary<string, string> english = LoadResources("en-US");
        Dictionary<string, string> chinese = LoadResources("zh-Hans");

        Assert.Equal(
            english.Keys.OrderBy(
                key => key,
                StringComparer.OrdinalIgnoreCase).ToArray(),
            chinese.Keys.OrderBy(
                key => key,
                StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.All(english.Values, value =>
            Assert.False(string.IsNullOrWhiteSpace(value)));
        Assert.All(chinese.Values, value =>
            Assert.False(string.IsNullOrWhiteSpace(value)));
        Assert.Contains("UiPreferencesLanguageSelector.Header", english);
        Assert.Contains(
            "UiPreferencesLanguageSelector."
            + "[using:Microsoft.UI.Xaml.Automation]"
            + "AutomationProperties.Name",
            english);
        Assert.Contains(
            "UiPreferencesAppearanceSelector."
            + "[using:Microsoft.UI.Xaml.Automation]"
            + "AutomationProperties.Name",
            english);
        Assert.Contains(
            "UiPreferencesSaveButton."
            + "[using:Microsoft.UI.Xaml.Automation]"
            + "AutomationProperties.Name",
            english);
        Assert.Contains("UiPreferencesMissingFallback", english);
        Assert.Contains("UiPreferencesSaveButton.Content", english);
        Assert.Contains("CommonCancelLabel", english);
        Assert.False(english.ContainsKey("CommonCancel"));
        string[] managedSettingsKeys =
        [
            "SettingsManagedScope",
            "SettingsManagedIdentityUnknown",
            "SettingsManagedPathsMismatch",
            "SettingsManagedLeaseMismatch"
        ];
        Assert.All(
            managedSettingsKeys,
            key =>
            {
                Assert.Contains(key, english);
                Assert.Contains(key, chinese);
            });
    }

    [Fact]
    public void Resource_keys_do_not_mix_scalar_leaves_and_subtrees()
    {
        foreach (string language in new[] { "en-US", "zh-Hans" })
        {
            AssertNoScalarSubtreeCollision(LoadResources(language));
        }
    }

    [Fact]
    public void All_localized_xaml_human_properties_have_bilingual_resources()
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        Dictionary<string, string> english = LoadResources("en-US");
        Dictionary<string, string> chinese = LoadResources("zh-Hans");
        var propertySuffixes = new Dictionary<string, string>(
            StringComparer.Ordinal)
        {
            ["Text"] = ".Text",
            ["Header"] = ".Header",
            ["PlaceholderText"] = ".PlaceholderText",
            ["Content"] = ".Content",
            ["OnContent"] = ".OnContent",
            ["OffContent"] = ".OffContent",
            ["Title"] = ".Title",
            ["AutomationProperties.Name"] =
                ".[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name",
            ["AutomationProperties.HelpText"] =
                ".[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.HelpText",
            ["InputAutomationName"] = ".InputAutomationName",
            ["SelectedTermsAutomationName"] =
                ".SelectedTermsAutomationName"
        };
        var repeatedUids = new List<string>();
        var seenUids = new HashSet<string>(StringComparer.Ordinal);

        foreach (string relativePath in LocalizedXamlFiles)
        {
            XDocument document = XDocument.Load(
                FindFile(Path.Combine(ProductRoot, relativePath)));
            foreach (XElement element in document.Descendants())
            {
                string? uid = element.Attribute(xaml + "Uid")?.Value;
                if (!string.IsNullOrWhiteSpace(uid)
                    && !seenUids.Add(uid!))
                {
                    repeatedUids.Add(uid!);
                }

                foreach ((string attribute, string suffix)
                    in propertySuffixes)
                {
                    string? value = element.Attribute(attribute)?.Value;
                    if (!RequiresBilingualResource(value))
                    {
                        continue;
                    }
                    if (relativePath
                            == "Controls/NativeComicReaderControl.xaml"
                        && attribute == "Text"
                        && element.Attribute(
                            xaml + "Name")?.Value
                            == "ComicPointerCheckHud"
                        && element.Attribute(
                            "Visibility")?.Value == "Collapsed")
                    {
                        // This hidden marker is consumed by the comic reader
                        // structure regression and is not user-visible copy.
                        continue;
                    }

                    Assert.False(
                        string.IsNullOrWhiteSpace(uid),
                        $"{relativePath}: {attribute}={value} requires x:Uid.");
                    string key = uid! + suffix;
                    Assert.True(
                        english.ContainsKey(key),
                        $"Missing en-US resource '{key}'.");
                    Assert.True(
                        chinese.ContainsKey(key),
                        $"Missing zh-Hans resource '{key}'.");
                }
            }
        }

        Assert.Empty(repeatedUids);
    }

    [Fact]
    public void Shared_ui_contract_covers_the_new_settings_controls()
    {
        using JsonDocument manifest = JsonDocument.Parse(
            File.ReadAllText(FindFile(
                "apps/media-desktop/tools/ui-acceptance-contract/"
                + "stage5cc-uia-contract.json")));
        string[] ids = manifest.RootElement
            .GetProperty("entries")
            .EnumerateArray()
            .Select(entry => entry.GetProperty("automationId").GetString()!)
            .ToArray();

        Assert.Contains("UiLanguageSelector", ids);
        Assert.Contains("UiAppearanceSelector", ids);
        Assert.Contains("SaveUiPreferences", ids);
        Assert.Contains("UiPreferencesStatusMessage", ids);
    }

    [Fact]
    public void Batch_ingest_confirmation_uses_localized_uids_and_format_keys()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument dialog = XDocument.Load(
            FindFile(Path.Combine(
                ProductRoot,
                "Dialogs",
                "BatchIngestConfirmationDialog.xaml")));
        string[] uids = dialog.Root!.DescendantsAndSelf()
            .Select(element => element.Attribute(x + "Uid")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();

        Assert.Contains("BatchIngestConfirmationDialog", uids);
        Assert.Contains("BatchIngestScrollRoot", uids);
        Assert.Contains("BatchIngestConfirmationIntro", uids);
        Assert.Contains("BatchIngestConfirmationConflictNote", uids);
        Assert.Contains("CommonCancel", uids);
        Assert.Contains("BatchIngestConfirmButton", uids);

        string[] staticKeys =
        [
            "BatchIngestConfirmationDialog.Title",
            "BatchIngestConfirmationDialog."
                + "[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name",
            "BatchIngestScrollRoot."
                + "[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name",
            "BatchIngestConfirmationIntro.Text",
            "BatchIngestConfirmationConflictNote.Text",
            "CommonCancel.Content",
            "BatchIngestConfirmButton.Content",
            "BatchIngestConfirmButton."
                + "[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name"
        ];
        string[] dynamicKeys =
        [
            "BatchIngestReadyCount",
            "BatchIngestRequiresProcessingCount",
            "BatchIngestConflictCount",
            "BatchIngestRecoveryBlockedCount",
            "BatchIngestChangedCount"
        ];
        string[] targetSpaceKeys =
        [
            "BatchIngestTargetSpaceHeading",
            "BatchIngestTargetSpaceNameLabel",
            "BatchIngestTargetSpaceIdLabel",
            "BatchIngestTargetSpaceHelp",
            "BatchIngestConfirmAvailableHelp",
            "BatchIngestConfirmUnavailableHelp"
        ];
        foreach (string language in new[] { "en-US", "zh-Hans" })
        {
            Dictionary<string, string> resources = LoadResources(language);
            Assert.All(staticKeys, key => Assert.Contains(key, resources));
            Assert.All(dynamicKeys, key =>
            {
                Assert.Contains(key, resources);
                Assert.Contains("{0}", resources[key]);
            });
            Assert.All(targetSpaceKeys, key =>
            {
                Assert.Contains(key, resources);
                Assert.False(string.IsNullOrWhiteSpace(resources[key]));
            });
        }
    }

    [Fact]
    public void Shared_shell_and_control_user_text_has_stable_resource_keys()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string[] requiredKeys =
        [
            "TraceFoldMainWindow."
                + "[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name",
            "MediaPreviewEmpty.Text",
            "MediaPreviewUnavailable.Text",
            "TaxonomyPickerSearch.PlaceholderText",
            "TaxonomyPickerRemoveSelection."
                + "[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name",
            "WindowTitle",
            "LibraryMissingRecordsCount",
            "LibraryMissingRecordAccessibleName",
            "SettingsLoadFailed",
            "AutoScanSettingsSaveFailed",
            "PageRefreshSettingsSaveFailed",
            "RefreshIntervalSaveFailed",
            "SettingsNotScanned",
            "SettingsNoScanResult",
            "SettingsChecking",
            "SettingsToolAvailableFormat",
            "SettingsUnknownVersion",
            "SettingsToolUnavailableFormat",
            "SettingsChooseInboxDirectoryTitle",
            "SettingsChooseLibraryDirectoryTitle",
            "SettingsChooseWorkDirectoryTitle",
            "SettingsFixDirectories",
            "SettingsSaved",
            "SettingsAutoScanName",
            "SettingsPageRefreshName",
            "SettingsRefreshIntervalRange",
            "SettingsSaveDirectoriesFirst",
            "SettingsRefreshSaved",
            "SettingsRefreshSaveFailed",
            "SettingsLastScanFormat",
            "SettingsNamedIntervalRangeFormat",
            "SettingsIntervalFiveSeconds",
            "SettingsIntervalTenSeconds",
            "SettingsIntervalThirtySeconds",
            "SettingsIntervalSixtySeconds",
            "SettingsIntervalCustom",
            "DiagnosticsNotChecked",
            "DiagnosticsChecking",
            "DiagnosticsRechecking",
            "DiagnosticsLastCheckedFormat",
            "DiagnosticsRunFailedFormat",
            "DiagnosticsCopySucceeded",
            "DiagnosticsStatusHealthy",
            "DiagnosticsStatusAttention",
            "DiagnosticsStatusUnavailable",
            "DiagnosticsCategoryFolders",
            "DiagnosticsCategoryDatabase",
            "DiagnosticsCategoryTools",
            "DiagnosticsCategoryBackground",
            "DiagnosticsCategoryRuntime",
            "DiagnosticsAccessibleNameFormat",
            "SettingsFieldInbox",
            "SettingsFieldLibrary",
            "SettingsFieldWork",
            "SettingsDirectoryRequiredFormat",
            "SettingsDirectoryNotAbsoluteFormat",
            "SettingsDirectoryNotFoundFormat",
            "SettingsDirectoryNotWritableFormat",
            "SettingsDirectoriesOverlap",
            "SettingsValidationFailed",
            "InboxCardAccessibleNameFormat",
            "InboxStatusQueued",
            "InboxBatchMediaCountFormat",
            "InboxBatchStateSummaryFormat",
            "InboxBatchPreparing",
            "InboxBatchProcessingItemFormat",
            "InboxFilterAll",
            "InboxFilterReady",
            "InboxFilterRequiresProcessing",
            "InboxFilterConflict",
            "InboxStatusProcessing",
            "InboxStatusInterrupted",
            "InboxStatusSourceMissing",
            "InboxStatusFailed"
        ];

        XDocument mainWindow = XDocument.Load(
            FindFile(Path.Combine(ProductRoot, "MainWindow.xaml")));
        XDocument preview = XDocument.Load(
            FindFile(Path.Combine(
                ProductRoot,
                "Controls",
                "MediaPreviewControl.xaml")));
        XDocument taxonomyPicker = XDocument.Load(
            FindFile(Path.Combine(
                ProductRoot,
                "Controls",
                "TaxonomyPickerControl.xaml")));
        string[] uids = mainWindow.Root!.DescendantsAndSelf()
            .Concat(preview.Root!.DescendantsAndSelf())
            .Concat(taxonomyPicker.Root!.DescendantsAndSelf())
            .Select(element => element.Attribute(x + "Uid")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();

        Assert.Contains("TraceFoldMainWindow", uids);
        Assert.Contains("MediaPreviewEmpty", uids);
        Assert.Contains("MediaPreviewUnavailable", uids);
        Assert.Contains("TaxonomyPickerSearch", uids);
        Assert.Contains("TaxonomyPickerRemoveSelection", uids);
        foreach (string language in new[] { "en-US", "zh-Hans" })
        {
            Dictionary<string, string> resources = LoadResources(language);
            Assert.All(requiredKeys, key => Assert.Contains(key, resources));
            foreach (string formatKey in new[]
            {
                "SettingsToolAvailableFormat",
                "SettingsToolUnavailableFormat",
                "SettingsLastScanFormat",
                "SettingsNamedIntervalRangeFormat",
                "DiagnosticsLastCheckedFormat",
                "DiagnosticsRunFailedFormat",
                "DiagnosticsAccessibleNameFormat",
                "SettingsDirectoryRequiredFormat",
                "SettingsDirectoryNotAbsoluteFormat",
                "SettingsDirectoryNotFoundFormat",
                "SettingsDirectoryNotWritableFormat",
                "InboxCardAccessibleNameFormat",
                "InboxBatchMediaCountFormat",
                "InboxBatchStateSummaryFormat",
                "InboxBatchProcessingItemFormat"
            })
            {
                Assert.Contains("{0}", resources[formatKey]);
            }
        }
    }

    [Fact]
    public void Settings_page_literal_human_properties_have_bilingual_resources()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument page = XDocument.Load(
            FindFile(Path.Combine(
                ProductRoot,
                "Pages",
                "SettingsPage.xaml")));
        Dictionary<string, string> english = LoadResources("en-US");
        Dictionary<string, string> chinese = LoadResources("zh-Hans");
        var propertySuffixes = new Dictionary<string, string>(
            StringComparer.Ordinal)
        {
            ["Text"] = ".Text",
            ["Header"] = ".Header",
            ["PlaceholderText"] = ".PlaceholderText",
            ["Content"] = ".Content",
            ["OnContent"] = ".OnContent",
            ["OffContent"] = ".OffContent",
            ["AutomationProperties.Name"] =
                ".[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name"
        };

        foreach (XElement element in page.Descendants())
        {
            string? uid = element.Attribute(x + "Uid")?.Value;
            if (string.IsNullOrWhiteSpace(uid))
            {
                continue;
            }

            foreach ((string attribute, string suffix) in propertySuffixes)
            {
                string? value = element.Attribute(attribute)?.Value;
                if (string.IsNullOrWhiteSpace(value)
                    || value.StartsWith('{'))
                {
                    continue;
                }

                string key = uid + suffix;
                Assert.Contains(key, english);
                Assert.Contains(key, chinese);
            }
        }
    }

    [Fact]
    public void Inbox_page_literal_human_properties_have_bilingual_resources()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument page = XDocument.Load(
            FindFile(Path.Combine(ProductRoot, "Pages", "InboxPage.xaml")));
        Dictionary<string, string> english = LoadResources("en-US");
        Dictionary<string, string> chinese = LoadResources("zh-Hans");
        var propertySuffixes = new Dictionary<string, string>(
            StringComparer.Ordinal)
        {
            ["Text"] = ".Text",
            ["Header"] = ".Header",
            ["PlaceholderText"] = ".PlaceholderText",
            ["Content"] = ".Content",
            ["OnContent"] = ".OnContent",
            ["OffContent"] = ".OffContent",
            ["AutomationProperties.Name"] =
                ".[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.Name",
            ["AutomationProperties.HelpText"] =
                ".[using:Microsoft.UI.Xaml.Automation]"
                + "AutomationProperties.HelpText",
            ["InputAutomationName"] = ".InputAutomationName",
            ["SelectedTermsAutomationName"] =
                ".SelectedTermsAutomationName"
        };

        foreach (XElement element in page.Descendants())
        {
            string? uid = element.Attribute(x + "Uid")?.Value;
            if (string.IsNullOrWhiteSpace(uid))
            {
                continue;
            }

            foreach ((string attribute, string suffix) in propertySuffixes)
            {
                string? value = element.Attribute(attribute)?.Value;
                if (string.IsNullOrWhiteSpace(value)
                    || value.StartsWith('{'))
                {
                    continue;
                }

                string key = uid + suffix;
                Assert.Contains(key, english);
                Assert.Contains(key, chinese);
            }
        }
    }

    [Fact]
    public void System_diagnostics_error_projection_has_bilingual_resources()
    {
        Dictionary<string, string> english = LoadResources("en-US");
        Dictionary<string, string> chinese = LoadResources("zh-Hans");
        string[] errorCodes =
        [
            "diagnostics.background.attention",
            "diagnostics.background.query_failed",
            "diagnostics.database.migration_mismatch",
            "diagnostics.database.quick_check_failed",
            "diagnostics.database.timeout",
            "diagnostics.database.unavailable",
            "diagnostics.folder.invalid_path",
            "diagnostics.folder.missing",
            "diagnostics.folder.not_configured",
            "diagnostics.folder.not_writable",
            "diagnostics.folder.unsafe_relationship",
            "diagnostics.logs.unavailable",
            "diagnostics.probe.failed",
            "diagnostics.probe.timeout",
            "diagnostics.runtime.manifest_invalid",
            "diagnostics.runtime.manifest_missing",
            "diagnostics.storage.query_failed",
            "diagnostics.storage.space_low",
            "diagnostics.tools.ffmpeg_missing",
            "diagnostics.tools.ffprobe_missing",
            "diagnostics.tools.launch_failed",
            "diagnostics.tools.timeout",
            "diagnostics.tools.version_unknown"
        ];
        foreach (string code in errorCodes)
        {
            foreach (string field in new[] { "Conclusion", "Impact", "Guidance" })
            {
                string key = $"DiagnosticsError.{code}.{field}";
                Assert.Contains(key, english);
                Assert.Contains(key, chinese);
            }
        }
        foreach (string key in new[]
        {
            "DiagnosticsUnknownItemTitleFormat",
            "DiagnosticsGenericHealthyConclusion",
            "DiagnosticsGenericIssueConclusion",
            "DiagnosticsGenericIssueImpact",
            "DiagnosticsGenericIssueGuidance",
            "DiagnosticsUnknownFactLabelFormat",
            "DiagnosticsUnknownActionLabelFormat",
            "DiagnosticsAction.NavigateToFolderSettings",
            "DiagnosticsAction.OpenRegisteredLogFolder",
            "DiagnosticsAction.CopyErrorCode"
        })
        {
            Assert.Contains(key, english);
            Assert.Contains(key, chinese);
        }
    }

    [Fact]
    public void Startup_loads_preferences_before_winui_resources_are_initialized()
    {
        string program = File.ReadAllText(FindFile(
            Path.Combine(
                ProductRoot,
                "Program.cs")));

        int preferenceLoad = program.IndexOf(
            "UiPreferencesStartup.Load(",
            StringComparison.Ordinal);
        int applicationStart = program.IndexOf(
            "Microsoft.UI.Xaml.Application.Start(",
            StringComparison.Ordinal);

        Assert.True(preferenceLoad >= 0);
        Assert.True(applicationStart > preferenceLoad);
    }

    private static XElement FindById(XDocument document, string id) =>
        Assert.Single(
            document.Descendants(),
            element => element
                .Attribute("AutomationProperties.AutomationId")?.Value == id);

    private static Dictionary<string, string> LoadResources(string language)
    {
        XDocument document = XDocument.Load(
            FindFile(Path.Combine(
                ProductRoot,
                "Strings",
                language,
                "Resources.resw")));
        return document.Root!
            .Elements("data")
            .ToDictionary(
                element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value,
                StringComparer.OrdinalIgnoreCase);
    }

    private static void AssertNoScalarSubtreeCollision(
        IReadOnlyDictionary<string, string> resources)
    {
        HashSet<string> keys = resources.Keys.ToHashSet(
            StringComparer.OrdinalIgnoreCase);
        foreach (string key in keys)
        {
            string[] segments = ResourcePathSegments(key);
            for (int length = 1; length < segments.Length; length++)
            {
                string prefix = string.Join('.', segments.Take(length));
                Assert.False(
                    keys.Contains(prefix),
                    $"Resource key '{prefix}' is both a scalar and the "
                    + $"subtree prefix of '{key}'.");
            }
        }
    }

    private static bool RequiresBilingualResource(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return !value.StartsWith('{')
            || value.StartsWith("{}", StringComparison.Ordinal);
    }

    private static string[] ResourcePathSegments(string key)
    {
        var segments = new List<string>();
        var segment = new StringBuilder();
        int bracketDepth = 0;
        foreach (char value in key)
        {
            if (value == '[')
            {
                bracketDepth++;
            }
            else if (value == ']' && bracketDepth > 0)
            {
                bracketDepth--;
            }

            if (value == '.' && bracketDepth == 0)
            {
                segments.Add(segment.ToString());
                segment.Clear();
            }
            else
            {
                segment.Append(value);
            }
        }

        segments.Add(segment.ToString());
        return segments.ToArray();
    }

    private static string FindFile(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string path = Path.Combine(
                current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                return path;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            "Repository file is missing: " + relativePath);
    }
}
