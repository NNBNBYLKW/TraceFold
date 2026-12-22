using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Localization;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

/// <summary>
/// Locks the static UI Automation contract before any visual migration: every logical
/// control that the acceptance toolkit drives has one language-independent static
/// AutomationId, a concise Chinese accessible name, and keeps its native WinUI control
/// type so the expected UIA pattern stays available.
/// </summary>
public sealed class UiAutomationContractTests
{
    private const string ProductRoot =
        "apps/media-desktop/src/TraceFold.Media.Desktop";
    private const string ManifestPath =
        "apps/media-desktop/tools/ui-acceptance-contract/stage5cc-uia-contract.json";
    private const string CurrentCoveragePath =
        "apps/media-desktop/tools/ui-acceptance-contract/stage5cc-uia-current-coverage.json";

    private static readonly string[] ManifestFiles =
    [
        "MainWindow.xaml", "Shell/ShellPage.xaml",
        "Pages/InboxPage.xaml", "Pages/LibraryPage.xaml",
        "Pages/SearchPage.xaml",
        "Pages/ActivityPage.xaml",
        "Controls/NativeComicReaderControl.xaml",
        "Controls/MiniPlayerControl.xaml",
        "Pages/TaxonomyPage.xaml", "Pages/SettingsPage.xaml",
        "Dialogs/BatchMetadataDialog.xaml",
        "Dialogs/BatchIngestConfirmationDialog.xaml",
        "Dialogs/ConflictComparisonDialog.xaml",
        "Dialogs/LibraryBatchEditDialog.xaml",
        "Dialogs/TaxonomyMergeDialog.xaml",
        "Dialogs/SoftwareImportDialog.xaml",
    ];

    private static readonly string[] LocalizedXamlFiles =
    [
        .. ManifestFiles,
        "Controls/MediaPreviewControl.xaml",
        "Controls/TaxonomyPickerControl.xaml",
    ];

    private static readonly string[] HumanTextAttributes =
    [
        "Text", "Content", "Header", "PlaceholderText", "Description",
        "Title", "PrimaryButtonText", "CloseButtonText", "OffContent",
        "OnContent", "InputAutomationName",
        "SelectedTermsAutomationName", "AutomationProperties.Name",
        "AutomationProperties.HelpText",
    ];

    private static readonly string[] RequiredAfterMigration =
    [
        "TraceFoldMainWindow", "TraceFoldShell", "NavInbox", "NavLibrary",
        "NavSearch", "NavActivity", "NavTaxonomy", "NavSettings", "InboxPageRoot",
        "LibraryPageRoot", "SearchPageRoot", "SearchPageHeading",
        "SearchPageSubmittedQuery", "SearchPageStatus", "SearchPageResults",
        "SearchPageRetry",
        "ActivityPageRoot", "ActivityPageHeading", "ActivityRefreshButton",
        "ActivityStatus", "ActivitySummary", "ActivityCoverage",
        "ActivityIssues", "ActivityRows",
        "ShellSearchBox", "ShellSearchSubmit",
        "TaxonomyPageRoot", "SettingsPageRoot", "InboxSelectedCount",
        "LibrarySelectedCount", "TaxonomySelectedCount",
        "InboxInspectorOpenButton", "InboxInspectorCloseButton", "InspectorPane",
        "LibraryInspectorOpenButton", "LibraryInspectorCloseButton",
        "LibraryInspectorPane", "TaxonomyInspectorOpenButton",
        "TaxonomyInspectorCloseButton", "TaxonomyInspectorPane",
        "InboxListHeader", "LibraryListHeader", "BatchMetadataScrollRoot",
        "BatchIngestScrollRoot", "ConflictScrollRoot",
        "LibraryBatchEditScrollRoot", "TaxonomyMergeScrollRoot",
        "LibraryImportComicFolderButton", "LibraryImportComicFolderTargetFilename",
        "LibraryImportComicFolderConfirmButton", "LibraryImportComicFolderCancelButton",
        "LibrarySavedViewsButton", "LibrarySavedViewsFlyout",
        "LibrarySavedViewsStatus", "LibrarySavedViewsName",
        "LibrarySavedViewsSaveCurrentButton",
        "LibrarySavedViewsRefreshButton", "LibrarySavedViewsList",
        "LibrarySavedViewsOnlyInapplicableToggle",
        "LibrarySavedViewsInapplicableCount",
        "LibrarySavedViewsNameFilter",
        "LibrarySavedViewsClearNameFilterButton",
        "LibrarySavedViewsVisibleCount", "LibrarySavedViewsNameFilterEmpty",
        "LibrarySavedViewsApplyButton", "LibrarySavedViewsUpdateButton",
        "LibrarySavedViewsRenameButton", "LibrarySavedViewsDeleteButton",
        "LibraryRefreshButton", "LibraryMissingRecordsButton",
        "LibraryMissingRecordsFlyout", "LibraryMissingRecordsCount",
        "LibraryMissingRecordsGrid", "LibraryMissingRecordsEmpty",
        "LibraryRemoveMissingRecordButton",
        "LibraryMissingReassociationProposal",
        "LibraryConfirmMissingReassociationButton",
        "ConflictSkipButton", "ConflictKeepBothButton", "ConflictReplaceButton",
        "InboxBatchMetadataButton", "InboxBatchIngestButton",
        "LibraryBatchApplyButton", "LibraryBatchUndoButton",
        "LibraryNamingPreviewList", "TaxonomyMergeApplyButton",
        "TaxonomyDeleteButton", "SettingsTabs", "SystemDiagnosticsTab",
        "DataSpacesTab", "RefreshDataSpaces", "NewSpaceDisplayName",
        "CreateBlankSpace", "OpenCreatedSpace", "DataSpacesStatusMessage",
        "ManagedSpaceMigrationSection", "ManagedSpaceMigrationHeading",
        "ManagedSpaceMigrationParentDirectory",
        "ChooseManagedSpaceMigrationParent",
        "ManagedSpaceMigrationDirectoryName",
        "StartManagedSpaceMigration", "ManagedSpaceMigrationStatus",
        "ManagedSpaceMigrationResult",
        "StorageUsageSection", "StorageUsageHeading",
        "StorageUsageRefreshButton", "StorageUsageStatus",
        "StorageUsageRows", "StorageUsageVolumes",
        "StorageUsageOverlaps", "StorageUsageIssues",
        "DataProtectionBackupIntent", "DataProtectionBackupDestinationParent",
        "DataProtectionBackupRequestPreview",
        "DataProtectionBackupRequestSpace",
        "DataProtectionBackupRequestSpaceId",
        "DataProtectionBackupRequestScope",
        "DataProtectionBackupRequestOriginalCount",
        "ChooseDataProtectionBackupDestination",
        "DataProtectionBackupDirectoryName", "DataProtectionBackupSearch",
        "RefreshDataProtectionBackupCandidates",
        "DataProtectionBackupOriginalCandidates",
        "LoadMoreDataProtectionBackupCandidates",
        "CreateDataProtectionBackup", "CancelDataProtectionBackup",
        "InspectCreatedDataProtectionBackup",
        "OpenCreatedDataProtectionBackupFolder",
        "OpenCreatedDataProtectionBackupFolderStatus",
        "DataProtectionBackupManifestPath",
        "ChooseDataProtectionBackupManifest",
        "DataProtectionRestoreTargetParent",
        "ChooseDataProtectionRestoreTarget",
        "DataProtectionRestoreTargetDirectoryName",
        "DataProtectionRestoreNewSpaceName",
        "DataProtectionRestoreCreationMode", "PrepareDataProtectionRestore",
        "DataProtectionRestoreReview", "DataProtectionRestoreWarnings",
        "DataProtectionReviewOriginalsSummary",
        "DataProtectionReviewOriginalsOmittedOnly",
        "DataProtectionReviewOriginalsPage",
        "DataProtectionReviewOriginals",
        "DataProtectionReviewOriginalsPrevious",
        "DataProtectionReviewOriginalsNext",
        "CancelDataProtectionRestoreReview",
        "ConfirmDataProtectionRestore", "ApplyDataProtectionRestore",
        "DataProtectionRestoreApplied", "DataProtectionBackupStatus",
        "DataProtectionRestoreStatus",
        "ComicReaderPageImage", "ComicReaderPreviousPageButton",
        "ComicReaderNextPageButton", "ComicReaderStatus",
        "AudioMiniPlayer", "AudioMiniPlayerPrevious",
        "AudioMiniPlayerPlayPause", "AudioMiniPlayerNext",
        "AudioMiniPlayerSeekBackward10",
        "AudioMiniPlayerSeekForward10",
        "AudioMiniPlayerDurationMode",
        "AudioMiniPlayerPlaybackRate",
        "AudioMiniPlayerPosition", "AudioMiniPlayerQueue",
        "AudioMiniPlayerQueueList",
        "AudioMiniPlayerRepeat", "AudioMiniPlayerShuffle",
        "LibraryAudioInspector", "LibraryPlaySelectedAudio",
        "DiagnosticsOverallStatus", "DiagnosticsLastChecked",
        "InboxOperationStatus", "InboxRecoveryStatus", "LibraryStatusMessage",
        "LastScanStatus", "ProcessingToolStatus", "SettingsStatusMessage",
        "TaxonomyMergeStatus", "LibraryBatchDialogStatus",
    ];

    private static readonly (
        string File,
        string AutomationId,
        string Binding,
        string ResourceKey)[] DynamicHelpTextContracts =
    [
        (
            "Pages/LibraryPage.xaml",
            "LibraryEBookReaderPreviousButton",
            "EBookReader.PreviousNavigationHelpText",
            UiTextKey.EBookReaderPreviousNavigationHelpText),
        (
            "Pages/LibraryPage.xaml",
            "LibraryEBookReaderNextButton",
            "EBookReader.NextNavigationHelpText",
            UiTextKey.EBookReaderNextNavigationHelpText),
        (
            "Pages/LibraryPage.xaml",
            "LibraryEBookReaderPdfRotateLeft",
            "EBookReader.PdfRotationHelpText",
            UiTextKey.EBookReaderPdfRotationHelpText),
        (
            "Pages/LibraryPage.xaml",
            "LibraryEBookReaderPdfRotateRight",
            "EBookReader.PdfRotationHelpText",
            UiTextKey.EBookReaderPdfRotationHelpText),
        (
            "Pages/LibraryPage.xaml",
            "LibraryEBookReaderPdfRotationReset",
            "EBookReader.PdfRotationResetHelpText",
            UiTextKey.EBookReaderPdfRotationResetHelpText),
        (
            "Controls/MiniPlayerControl.xaml",
            "AudioMiniPlayerSeekBackward10",
            "ViewModel.SeekBackwardHelpText",
            UiTextKey.AudioSeekBackward10Help),
        (
            "Controls/MiniPlayerControl.xaml",
            "AudioMiniPlayerSeekForward10",
            "ViewModel.SeekForwardHelpText",
            UiTextKey.AudioSeekForward10Help),
        (
            "Controls/MiniPlayerControl.xaml",
            "AudioMiniPlayerPlaybackRate",
            "ViewModel.PlaybackRateHelpText",
            UiTextKey.AudioPlaybackRateHelpFormat),
    ];

    [Fact]
    public void Shared_manifest_entries_match_current_controls_and_required_ids()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        using JsonDocument coverage = JsonDocument.Parse(
            File.ReadAllText(FindFile(CurrentCoveragePath)));
        IReadOnlyDictionary<string, JsonElement> dynamicContracts =
            DynamicNameContractIndex(coverage.RootElement);
        var supplementalIds = new HashSet<string>(
            coverage.RootElement
                .GetProperty("uncontractedStaticIds")
                .EnumerateArray()
                .Select(row => row
                    .GetProperty("automationId")
                    .GetString()!),
            StringComparer.Ordinal);
        var seenDynamicContracts = new HashSet<string>(StringComparer.Ordinal);
        JsonElement entries = manifest.RootElement.GetProperty("entries");
        Assert.Equal(JsonValueKind.Array, entries.ValueKind);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string file = entry.GetProperty("file").GetString()!;
            string id = entry.GetProperty("automationId").GetString()!;
            string name = entry.GetProperty("name").GetString()!;
            string type = entry.GetProperty("controlType").GetString()!;
            string scope = entry.GetProperty("scope").GetString()!;
            string policy = entry.GetProperty("dynamicSelectorPolicy").GetString()!;
            Assert.Contains(file, ManifestFiles);
            Assert.True(seen.Add(id), "Duplicate manifest AutomationId: " + id);
            Assert.Matches("[\u4e00-\u9fff]", name);
            Assert.False(string.IsNullOrWhiteSpace(scope));
            Assert.Equal("static_id", policy);
            JsonElement patterns = entry.GetProperty("requiredPatterns");
            Assert.Equal(JsonValueKind.Array, patterns.ValueKind);
            foreach (JsonElement pattern in patterns.EnumerateArray())
            {
                Assert.Contains(pattern.GetString(), new[]
                {
                    "Invoke", "Toggle", "Value", "Selection", "SelectionItem",
                    "ExpandCollapse", "Scroll", "Window",
                });
            }
            if (type == "Button")
            {
                Assert.Contains(patterns.EnumerateArray(), pattern =>
                    pattern.GetString() == "Invoke");
            }
            if (id is "InspectorPane" or "LibraryInspectorPane" or "TaxonomyInspectorPane")
            {
                Assert.StartsWith("page_host:", scope);
            }

            XDocument page = LoadProductXaml(file);
            int occurrences = page.Root!.DescendantsAndSelf().Count(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value == id)
                + page.Root!.DescendantsAndSelf().Count(element =>
                    element.Attribute("InputAutomationId")?.Value == id
                    || element.Attribute("SelectedTermsAutomationId")?.Value == id);
            Assert.Equal(1, occurrences);
            (XElement element, string actualName) =
                ResolveControl(file, id, "zh-Hans");
            Assert.True(
                type == element.Name.LocalName,
                $"AutomationId '{id}' expected {type}, actual {element.Name.LocalName}.");
            if (actualName.StartsWith(
                "{x:Bind ",
                StringComparison.Ordinal))
            {
                string key = DynamicNameKey(file, id);
                Assert.True(
                    dynamicContracts.TryGetValue(
                        key,
                        out JsonElement contract),
                    "Missing current dynamic-name contract for "
                        + key);
                seenDynamicContracts.Add(key);
                AssertDynamicNameContract(
                    contract,
                    entry,
                    actualName);
            }
            else
            {
                Assert.Equal(name, actualName);
            }
        }

        Assert.All(RequiredAfterMigration, id => Assert.True(
            seen.Contains(id) || supplementalIds.Contains(id),
            "Required AutomationId is absent from both the historical "
                + "manifest and current supplemental inventory: " + id));
        Assert.All(
            dynamicContracts.Keys,
            key => Assert.Contains(key, seenDynamicContracts));
    }

    [Fact]
    public void Missing_record_reassociation_controls_are_static_and_localized()
    {
        using JsonDocument manifest =
            JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement[] entries = manifest.RootElement
            .GetProperty("entries")
            .EnumerateArray()
            .Where(entry =>
                entry.GetProperty("automationId").GetString()
                    is "LibraryMissingReassociationProposal"
                    or "LibraryConfirmMissingReassociationButton")
            .ToArray();
        Assert.Equal(2, entries.Length);
        JsonElement proposal = Assert.Single(entries, entry =>
            entry.GetProperty("automationId").GetString()
                == "LibraryMissingReassociationProposal");
        JsonElement button = Assert.Single(entries, entry =>
            entry.GetProperty("automationId").GetString()
                == "LibraryConfirmMissingReassociationButton");
        Assert.Equal("TextBlock",
            proposal.GetProperty("controlType").GetString());
        Assert.Equal("Button",
            button.GetProperty("controlType").GetString());
        Assert.Equal(
            "确认将所选失效记录重新关联到已核对文件",
            button.GetProperty("nameByLanguage")
                .GetProperty("zh-Hans")
                .GetString());

        XDocument page = LoadProductXaml("Pages/LibraryPage.xaml");
        Assert.Single(page.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")
                ?.Value == "LibraryMissingReassociationProposal");
        Assert.Single(page.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")
                ?.Value == "LibraryConfirmMissingReassociationButton");
        Assert.Equal(
            "确认重新关联",
            ResourceValue(
                "zh-Hans",
                "LibraryPageLibraryConfirmMissingReassociationButton.Content"));
        Assert.Equal(
            "Confirm reassociation",
            ResourceValue(
                "en-US",
                "LibraryPageLibraryConfirmMissingReassociationButton.Content"));
    }

    [Fact]
    public void Manifest_names_are_static_localized_or_viewmodel_bound()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        using JsonDocument coverage = JsonDocument.Parse(
            File.ReadAllText(FindFile(CurrentCoveragePath)));
        IReadOnlyDictionary<string, JsonElement> dynamicContracts =
            DynamicNameContractIndex(coverage.RootElement);
        var seenDynamicContracts = new HashSet<string>(StringComparer.Ordinal);
        int localizedEntryCount = 0;
        int dynamicNameCount = 0;
        foreach (JsonElement entry in manifest.RootElement
            .GetProperty("entries")
            .EnumerateArray())
        {
            string file = entry.GetProperty("file").GetString()!;
            string id = entry.GetProperty("automationId").GetString()!;
            bool hasManifestNames = entry.TryGetProperty(
                "nameByLanguage",
                out JsonElement names);
            if (!hasManifestNames)
            {
                Assert.True(
                    dynamicContracts.ContainsKey(
                        DynamicNameKey(file, id)),
                    "Manifest entry has neither static nor declared dynamic names: "
                        + id);
            }
            else
            {
                Assert.All(
                    new[] { "zh-Hans", "en-US" },
                    language => Assert.False(
                        string.IsNullOrWhiteSpace(
                            names.GetProperty(language).GetString())));
            }
            string resolvedZh = ResolveControl(
                file,
                id,
                "zh-Hans").Name;
            Assert.False(string.IsNullOrWhiteSpace(resolvedZh));
            if (resolvedZh.StartsWith("{x:Bind ", StringComparison.Ordinal))
            {
                dynamicNameCount++;
                string key = DynamicNameKey(file, id);
                Assert.True(
                    dynamicContracts.TryGetValue(
                        key,
                        out JsonElement contract),
                    "Missing current dynamic-name contract for "
                        + key);
                seenDynamicContracts.Add(key);
                AssertDynamicNameContract(
                    contract,
                    entry,
                    resolvedZh);
                foreach (string language in new[] { "zh-Hans", "en-US" })
                {
                    Assert.Equal(
                        resolvedZh,
                        ResolveControl(file, id, language).Name);
                }
                continue;
            }

            Assert.True(
                hasManifestNames,
                "A static manifest name requires bilingual values: "
                    + id);
            localizedEntryCount++;
            foreach (string language in new[] { "zh-Hans", "en-US" })
            {
                Assert.Equal(
                    names.GetProperty(language).GetString(),
                    ResolveControl(file, id, language).Name);
            }
        }

        Assert.Equal(
            manifest.RootElement.GetProperty("entries").GetArrayLength(),
            localizedEntryCount + dynamicNameCount);
        Assert.All(
            dynamicContracts.Keys,
            key => Assert.Contains(key, seenDynamicContracts));
    }

    [Fact]
    public void Mini_player_queue_has_one_dynamic_heading_source()
    {
        XDocument page = LoadProductXaml("Controls/MiniPlayerControl.xaml");
        XElement button = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueue");
        const string dynamicBinding =
            "{x:Bind ViewModel.QueueHeading, Mode=OneWay}";
        Assert.Null(button.Attribute(XName.Get(
            "Uid",
            "http://schemas.microsoft.com/winfx/2006/xaml")));
        Assert.Equal(
            dynamicBinding,
            button.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(dynamicBinding, button.Attribute("Content")?.Value);
        XElement flyout = page.Descendants().Single(element =>
            element.Name.LocalName == "Flyout"
            && element.Attribute(XName.Get(
                "Name",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value
                == "QueueFlyout");
        Assert.Contains(flyout.Descendants(), element =>
            element.Name.LocalName == "TextBlock"
            && element.Attribute("Text")?.Value == dynamicBinding);

        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            XDocument resources = XDocument.Load(FindFile(
                Path.Combine(
                    ProductRoot,
                    "Strings",
                    language,
                    "Resources.resw")));
            Assert.DoesNotContain(
                resources.Root!.Elements("data"),
                element => element.Attribute("name")?.Value
                    == "AudioMiniPlayerQueue."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name");
        }
    }

    [Fact]
    public void Mini_player_relative_seek_buttons_bind_real_boundaries_and_handlers()
    {
        XDocument page = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement progressGrid = page.Descendants()
            .Single(element =>
                element.Name.LocalName == "Grid"
                && element.Attribute("Grid.Row")?.Value == "1"
                && element.Descendants().Any(candidate =>
                    candidate.Attribute(
                        "AutomationProperties.AutomationId")?.Value
                        == "AudioMiniPlayerPosition"));
        XElement backward = progressGrid.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerSeekBackward10");
        XElement forward = progressGrid.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerSeekForward10");

        Assert.Equal(
            "OnSeekBackward10Click",
            backward.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CanSeekBackward, Mode=OneWay}",
            backward.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SeekBackwardHelpText, Mode=OneWay}",
            backward.Attribute("AutomationProperties.HelpText")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SeekBackwardAccessibleName, Mode=OneWay}",
            backward.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "OnSeekForward10Click",
            forward.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CanSeekForward, Mode=OneWay}",
            forward.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SeekForwardHelpText, Mode=OneWay}",
            forward.Attribute("AutomationProperties.HelpText")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SeekForwardAccessibleName, Mode=OneWay}",
            forward.Attribute("AutomationProperties.Name")?.Value);
        XElement slider = progressGrid.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerPosition");
        Assert.Null(slider.Attribute("PointerPressed"));
        Assert.Equal(
            "OnPositionSliderPointerReleased",
            slider.Attribute("PointerReleased")?.Value);
        Assert.Null(slider.Attribute("PointerCaptureLost"));
        Assert.Equal(
            "OnPositionSliderLostFocus",
            slider.Attribute("LostFocus")?.Value);

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        Assert.Contains(
            "SeekBackward10Async(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "SeekForward10Async(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "BeginPositionScrub();",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "EndPositionScrub();",
            source,
            StringComparison.Ordinal);
        foreach (string pointerEvent in new[]
                 {
                     "UIElement.PointerPressedEvent",
                     "UIElement.PointerReleasedEvent",
                     "UIElement.PointerCanceledEvent",
                     "UIElement.PointerCaptureLostEvent"
                 })
        {
            Assert.Contains(
                pointerEvent,
                source,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "handledEventsToo: true",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnPositionSliderTrackedPointerReleased",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Mini_player_playback_rate_menu_exposes_only_confirmed_rate_options()
    {
        XDocument page = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement rateButton = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerPlaybackRate");
        Assert.Equal("Button", rateButton.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.PlaybackRateButtonLabel, Mode=OneWay}",
            rateButton.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.PlaybackRateAccessibleName, Mode=OneWay}",
            rateButton.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.PlaybackRateHelpText, Mode=OneWay}",
            rateButton.Attribute("AutomationProperties.HelpText")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CanAdjustPlaybackRate, Mode=OneWay}",
            rateButton.Attribute("IsEnabled")?.Value);

        string[] optionValues = [.. page.Descendants()
            .Where(element =>
                element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value
                    == "OnPlaybackRateOptionClick")
            .Select(element =>
                element.Attribute("Tag")?.Value
                ?? throw new InvalidOperationException(
                    "Playback-rate option has no value."))];
        Assert.Equal(
            ["0.75", "1", "1.25", "1.5", "2"],
            optionValues);
        Assert.Equal(
            optionValues.Length,
            optionValues.Distinct(StringComparer.Ordinal).Count());

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        Assert.Contains(
            "SetPlaybackRateAsync(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "PlaybackRateFlyout.Hide();",
            source,
            StringComparison.Ordinal);
        string chinese = ResourceValue(
            "zh-Hans",
            UiTextKey.AudioPlaybackRateHelpFormat);
        string english = ResourceValue(
            "en-US",
            UiTextKey.AudioPlaybackRateHelpFormat);
        Assert.Contains("播放速度", chinese, StringComparison.Ordinal);
        Assert.Contains(
            "playback speed",
            english,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mini_player_duration_mode_is_an_in_place_keyboard_toggle()
    {
        XDocument page = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement progressGrid = page.Descendants()
            .Single(element =>
                element.Name.LocalName == "Grid"
                && element.Attribute("Grid.Row")?.Value == "1"
                && element.Descendants().Any(candidate =>
                    candidate.Attribute(
                        "AutomationProperties.AutomationId")?.Value
                        == "AudioMiniPlayerPosition"));
        XElement durationMode = progressGrid.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerDurationMode");
        Assert.Equal("Button", durationMode.Name.LocalName);
        Assert.Equal(
            "OnDurationModeClick",
            durationMode.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.DurationDisplayText, Mode=OneWay}",
            durationMode.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.DurationModeAccessibleName, Mode=OneWay}",
            durationMode.Attribute(
                "AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.DurationModeHelpText, Mode=OneWay}",
            durationMode.Attribute(
                "AutomationProperties.HelpText")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.DurationModeHelpText, Mode=OneWay}",
            durationMode.Attribute(
                "ToolTipService.ToolTip")?.Value);
        Assert.Equal(
            "True",
            durationMode.Attribute("IsTabStop")?.Value);

        XElement slider = progressGrid.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerPosition");
        Assert.Equal(
            "{x:Bind ViewModel.DurationSeconds, Mode=OneWay}",
            slider.Attribute("Maximum")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.PositionSeconds, Mode=OneWay}",
            slider.Attribute("Value")?.Value);

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        Assert.Contains(
            "ToggleDurationDisplayMode();",
            source,
            StringComparison.Ordinal);
        foreach (string language in new[]
                 {
                     "zh-Hans",
                     "en-US"
                 })
        {
            foreach (string key in new[]
                     {
                         UiTextKey.AudioMiniPlayerDurationModeName,
                         UiTextKey.AudioMiniPlayerDurationModeTotalFormat,
                         UiTextKey.AudioMiniPlayerDurationModeRemainingFormat,
                         UiTextKey.AudioMiniPlayerRemainingFormat
                     })
            {
                Assert.False(string.IsNullOrWhiteSpace(
                    ResourceValue(language, key)));
            }
        }
    }

    [Fact]
    public void Saved_view_only_inapplicable_toggle_and_count_are_localized()
    {
        XDocument page = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement toggle = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsOnlyInapplicableToggle");
        Assert.Equal("ToggleButton", toggle.Name.LocalName);
        Assert.Equal(
            "OnSavedViewOnlyInapplicableClick",
            toggle.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.ShowOnlyInapplicable, Mode=OneWay}",
            toggle.Attribute("IsChecked")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.CanToggleOnlyInapplicable, Mode=OneWay}",
            toggle.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "LibrarySavedViewsOnlyInapplicableToggle",
            toggle.Attribute(
                "AutomationProperties.AutomationId")?.Value);
        XElement count = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsInapplicableCount");
        Assert.Equal("TextBlock", count.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.InapplicableCountText, Mode=OneWay}",
            count.Attribute("Text")?.Value);
        Assert.Contains(
            "只显示当前已加载且不能应用的已保存筛选",
            ResourceValue(
                "zh-Hans",
                "LibrarySavedViewsOnlyInapplicable."
                + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"),
            StringComparison.Ordinal);
        Assert.Contains(
            "currently loaded",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsOnlyInapplicable."
                + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            "Inapplicable {0} · Total {1}",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsInapplicableCountFormat"));
    }

    [Fact]
    public void Batch_confirmation_review_controls_cannot_submit_or_change_the_selection()
    {
        var dialog = LoadProductXaml("Dialogs/BatchIngestConfirmationDialog.xaml");
        XElement Find(string id) => dialog.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        Assert.Equal("None", dialog.Root?.Attribute("DefaultButton")?.Value);
        var scroll = Find("BatchIngestScrollRoot");
        var confirm = Find("BatchIngestConfirmButton");
        XElement targetSpace = Find("BatchIngestTargetSpace");
        XElement targetSpaceName = Find("BatchIngestTargetSpaceName");
        XElement targetSpaceId = Find("BatchIngestTargetSpaceId");
        XElement cancel = dialog.Descendants().Single(element =>
            element.Name.LocalName == "Button"
            && element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name"
                && attribute.Value == "CancelButton"));
        Assert.DoesNotContain(confirm, scroll.Descendants());
        Assert.DoesNotContain(cancel, scroll.Descendants());
        Assert.DoesNotContain(targetSpace, scroll.Descendants());
        Assert.Equal("0", targetSpace.Attribute("Grid.Row")?.Value);
        Assert.Equal("1", scroll.Attribute("Grid.Row")?.Value);
        Assert.Equal("2", confirm.Parent?.Attribute("Grid.Row")?.Value);
        Assert.Equal("2", cancel.Parent?.Attribute("Grid.Row")?.Value);
        Assert.Same(confirm.Parent, cancel.Parent);
        Assert.Contains(
            targetSpace.Descendants(),
            element => element.Attribute("Text")?.Value
                == "{x:Bind ViewModel.TargetSpaceHeading}");
        Assert.Equal(
            "{x:Bind ViewModel.TargetSpaceNameLabel}",
            Find("BatchIngestTargetSpaceNameLabel").Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.TargetSpaceIdLabel}",
            Find("BatchIngestTargetSpaceIdLabel").Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SpaceIdentity.DisplayName}",
            targetSpaceName.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SpaceIdentity.AccessibleName}",
            targetSpaceName.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SpaceIdentity.FullSpaceId}",
            targetSpaceId.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SpaceIdentity.IdAccessibleName}",
            targetSpaceId.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("Wrap", targetSpaceId.Attribute("TextWrapping")?.Value);
        Assert.DoesNotContain(
            targetSpace.Descendants(),
            element => element.Attribute("Click") is not null
                || element.Attribute("Command") is not null);
        Assert.Equal("{x:Bind ViewModel.CanConfirm}", confirm.Attribute("IsEnabled")?.Value);
        Assert.Equal("OnConfirmClicked", confirm.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.ConfirmHelpText, Mode=OneWay}",
            confirm.Attribute("AutomationProperties.HelpText")?.Value);
        foreach (string key in new[] { "ReadyOnly", "Range", "Items", "Previous", "Next" })
        {
            var control = Find("BatchIngestReview" + key);
            Assert.Contains(control, scroll.Descendants());
            Assert.Null(control.Attribute("Click"));
        }
        Assert.Equal("{x:Bind ViewModel.OnlyReady, Mode=TwoWay}",
            Find("BatchIngestReviewReadyOnly").Attribute("IsChecked")?.Value);
        Assert.Equal("{x:Bind ViewModel.PreviousPageCommand}",
            Find("BatchIngestReviewPrevious").Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.NextPageCommand}",
            Find("BatchIngestReviewNext").Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.ReviewRows, Mode=OneWay}",
            Find("BatchIngestReviewItems").Attribute("ItemsSource")?.Value);
        Assert.Equal("{x:Bind ViewModel.ReviewRange, Mode=OneWay}",
            Find("BatchIngestReviewRange").Attribute("Text")?.Value);
    }

    [Fact]
    public void Inbox_startup_retry_is_available_while_the_stale_workspace_is_hidden()
    {
        XDocument page = LoadProductXaml("Pages/InboxPage.xaml");
        XElement Find(string id) => page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        var host = page.Descendants().Single(element => element.Name.LocalName == "ResponsiveInspectorHost");
        var opening = Find("InboxOpening");
        var failed = Find("InboxOpenFailed");
        var retry = Find("InboxOpenRetryButton");
        Assert.Equal("Collapsed", host.Attribute("Visibility")?.Value);
        Assert.Same(host.Parent, opening.Parent?.Parent);
        Assert.Same(opening.Parent, failed.Parent);
        Assert.Same(failed.Parent, retry.Parent);
        Assert.Equal("Polite", failed.Attribute("AutomationProperties.LiveSetting")?.Value);
        Assert.Equal("Collapsed", failed.Attribute("Visibility")?.Value);
        Assert.Equal("Collapsed", retry.Attribute("Visibility")?.Value);
        Assert.Equal("OnRetryInboxOpen", retry.Attribute("Click")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(retry.Attribute("AutomationProperties.Name")?.Value));
    }

    [Fact]
    public void Missing_inbox_record_review_is_distinct_from_confirm_and_has_a_page_receipt()
    {
        XDocument page = LoadProductXaml("Pages/InboxPage.xaml");
        XElement Find(string id) => page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        var review = Find("InboxMissingRecordReview");
        var cancel = Find("InboxCancelClearMissingButton");
        var confirm = Find("InboxConfirmClearMissingButton");
        var space = Find("InboxMissingReviewSpace");
        var spaceName = Find("InboxMissingReviewSpaceName");
        var spaceId = Find("InboxMissingReviewSpaceId");
        var receipt = Find("InboxItemActionStatus");
        Assert.Equal("{x:Bind ViewModel.ClearMissingCommand}",
            Find("ClearMissingItemButton").Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewText, Mode=OneWay}",
            review.Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewVisibility, Mode=OneWay}",
            review.Parent?.Attribute("Visibility")?.Value);
        Assert.Same(review.Parent, space.Parent);
        Assert.True(review.Parent!.Elements().ToList().IndexOf(space)
            < review.Parent.Elements().ToList().IndexOf(review));
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceAccessibleName, Mode=OneWay}",
            space.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceHeading}",
            Find("InboxMissingReviewSpaceHeading").Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceNameLabel}",
            Find("InboxMissingReviewSpaceNameLabel").Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceName, Mode=OneWay}",
            spaceName.Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceAccessibleName, Mode=OneWay}",
            spaceName.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceIdLabel}",
            Find("InboxMissingReviewSpaceIdLabel").Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceId, Mode=OneWay}",
            spaceId.Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceIdAccessibleName, Mode=OneWay}",
            spaceId.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("{x:Bind ViewModel.MissingReviewSpaceHelp}",
            Find("InboxMissingReviewSpaceHelp").Attribute("Text")?.Value);
        Assert.Equal("Wrap", spaceName.Attribute("TextWrapping")?.Value);
        Assert.Equal("Wrap", spaceId.Attribute("TextWrapping")?.Value);
        Assert.Equal("True", spaceName.Attribute("IsTextSelectionEnabled")?.Value);
        Assert.Equal("True", spaceId.Attribute("IsTextSelectionEnabled")?.Value);
        Assert.Null(spaceName.Attribute("TextTrimming"));
        Assert.Null(spaceName.Attribute("MaxLines"));
        Assert.Null(spaceId.Attribute("TextTrimming"));
        Assert.Null(spaceId.Attribute("MaxLines"));
        Assert.DoesNotContain(space.Descendants(),
            element => element.Attribute("Click") is not null
                || element.Attribute("Command") is not null);
        Assert.Same(review.Parent, cancel.Parent);
        Assert.Same(review.Parent, confirm.Parent);
        Assert.Equal("{x:Bind ViewModel.CancelClearMissingCommand}", cancel.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.ConfirmClearMissingCommand}", confirm.Attribute("Command")?.Value);
        Assert.Same(Find("InboxPageRoot"), receipt.Parent);
        Assert.Equal("{x:Bind ViewModel.InboxItemStatus, Mode=OneWay}", receipt.Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.InboxItemStatusVisibility, Mode=OneWay}",
            receipt.Attribute("Visibility")?.Value);
        Assert.Equal("{x:Bind ViewModel.Inspector.CanEditMetadata, Mode=OneWay}",
            Find("DisplayNameBox").Attribute("IsEnabled")?.Value);
        var source = File.ReadAllText(FindFile(ProductRoot + "/Pages/InboxPage.xaml.cs"));
        int updateIndex = source.IndexOf(
            "InboxCancelClearMissingButton.UpdateLayout();", StringComparison.Ordinal);
        Assert.Contains("InboxCancelClearMissingButton.Focus(FocusState.Programmatic)", source,
            StringComparison.Ordinal);
        Assert.Contains("InboxCancelClearMissingButton.StartBringIntoView()", source, StringComparison.Ordinal);
        Assert.True(updateIndex >= 0);
        Assert.True(updateIndex < source.IndexOf(
            "InboxCancelClearMissingButton.Focus(FocusState.Programmatic)",
            StringComparison.Ordinal));
        Assert.Contains("ViewModel.CancelClearMissingCommand.Execute(null);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("InboxConfirmClearMissingButton.Focus(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Inbox_filters_have_page_level_recovery_and_keep_stale_rows_disabled()
    {
        XDocument page = LoadProductXaml("Pages/InboxPage.xaml");
        XElement Find(string id) => page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        var retry = Find("InboxRetryFilterButton");
        var clear = Find("InboxClearFiltersButton");
        Assert.Equal("{x:Bind ViewModel.IsInboxListCurrent, Mode=OneWay}",
            Find("InboxGrid").Attribute("IsEnabled")?.Value);
        Assert.Same(Find("InboxListReadStatus").Parent, retry.Parent);
        Assert.Same(retry.Parent, clear.Parent);
        Assert.Equal("{x:Bind ViewModel.RetryInboxFilterCommand}", retry.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.ClearInboxFiltersCommand}", clear.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.RetryInboxFilterVisibility, Mode=OneWay}",
            retry.Attribute("Visibility")?.Value);
        Assert.Equal("{x:Bind ViewModel.ClearInboxFiltersVisibility, Mode=OneWay}",
            clear.Attribute("Visibility")?.Value);
    }

    [Fact]
    public void Inbox_list_read_status_and_retry_remain_available_without_the_inspector()
    {
        XDocument page = LoadProductXaml("Pages/InboxPage.xaml");
        XElement Find(string id) => page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        var status = Find("InboxListReadStatus");
        var retry = Find("InboxRetryListButton");
        Assert.Same(Find("InboxPageRoot"), status.Parent?.Parent);
        Assert.Same(status.Parent, retry.Parent);
        Assert.Equal("{x:Bind ViewModel.InboxListStatusVisibility, Mode=OneWay}",
            status.Parent?.Attribute("Visibility")?.Value);
        Assert.Equal("{x:Bind ViewModel.InboxListStatus, Mode=OneWay}",
            status.Attribute("Text")?.Value);
        Assert.Equal("Polite", status.Attribute("AutomationProperties.LiveSetting")?.Value);
        Assert.Equal("{x:Bind ViewModel.RetryInboxListCommand}", retry.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.RetryInboxListVisibility, Mode=OneWay}",
            retry.Attribute("Visibility")?.Value);
        Assert.Equal("{x:Bind ViewModel.RefreshCommand}", Find("InboxRefreshButton").Attribute("Command")?.Value);
    }

    [Fact]
    public void Inbox_unfinished_batch_filter_and_exit_are_in_the_list_even_without_a_selection()
    {
        XDocument page = LoadProductXaml("Pages/InboxPage.xaml");
        XElement Find(string id) => page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        var receipt = Find("InboxBatchIngestStatus");
        Assert.Same(Find("InboxPageRoot"), receipt.Parent);
        Assert.Equal("{x:Bind ViewModel.BatchIngestStatus, Mode=OneWay}",
            receipt.Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.BatchIngestStatusVisibility, Mode=OneWay}",
            receipt.Attribute("Visibility")?.Value);
        var status = Find("InboxBatchFilterStatus");
        var show = Find("InboxBatchShowIncompleteButton");
        var clear = Find("InboxBatchClearIncompleteButton");
        Assert.Same(Find("InboxPageRoot"), status.Parent?.Parent);
        Assert.Same(status.Parent, show.Parent);
        Assert.Same(status.Parent, clear.Parent);
        Assert.Equal("{x:Bind ViewModel.BatchFilterVisibility, Mode=OneWay}",
            status.Parent?.Attribute("Visibility")?.Value);
        Assert.Equal("{x:Bind ViewModel.BatchFilterStatus, Mode=OneWay}",
            status.Attribute("Text")?.Value);
        Assert.Equal("{x:Bind ViewModel.ShowBatchIncompleteOnlyCommand}",
            show.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.ClearBatchIncompleteFilterCommand}",
            clear.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.ShowBatchIncompleteVisibility, Mode=OneWay}",
            show.Attribute("Visibility")?.Value);
        Assert.Equal("{x:Bind ViewModel.ClearBatchIncompleteVisibility, Mode=OneWay}",
            clear.Attribute("Visibility")?.Value);
    }

    [Fact]
    public void Saved_view_name_filter_clear_count_and_empty_state_are_wired_and_localized()
    {
        XDocument page = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement filter = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsNameFilter");
        Assert.Equal("TextBox", filter.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.NameFilterText, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            filter.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.NameFilterLabel}",
            filter.Attribute("Header")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.NameFilterPlaceholder}",
            filter.Attribute("PlaceholderText")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.CanEditNameFilter, Mode=OneWay}",
            filter.Attribute("IsEnabled")?.Value);
        Assert.Null(filter.Attribute("MaxLength"));

        XElement clear = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsClearNameFilterButton");
        Assert.Equal("Button", clear.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.ClearNameFilterCommand}",
            clear.Attribute("Command")?.Value);

        XElement count = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsVisibleCount");
        Assert.Equal("TextBlock", count.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.VisibleCountText, Mode=OneWay}",
            count.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.CountsVisibility, Mode=OneWay}",
            count.Attribute("Visibility")?.Value);

        XElement empty = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsNameFilterEmpty");
        Assert.Equal("TextBlock", empty.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.SavedViews.NameFilterEmptyVisibility, Mode=OneWay}",
            empty.Attribute("Visibility")?.Value);

        Assert.Equal(
            "按名称查找已保存筛选",
            ResourceValue("zh-Hans", "LibrarySavedViewsNameFilterLabel"));
        Assert.Equal(
            "Find saved views by name",
            ResourceValue("en-US", "LibrarySavedViewsNameFilterLabel"));
        Assert.Equal(
            "输入已保存筛选名称中的一部分",
            ResourceValue(
                "zh-Hans",
                "LibrarySavedViewsNameFilterPlaceholder"));
        Assert.Equal(
            "Enter part of a saved view name",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsNameFilterPlaceholder"));
        Assert.Equal(
            "清除名称查找",
            ResourceValue(
                "zh-Hans",
                "LibrarySavedViewsClearNameFilter.Content"));
        Assert.Equal(
            "Clear name search",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsClearNameFilter.Content"));
        Assert.Equal(
            "当前显示 {0} · 共 {1}",
            ResourceValue(
                "zh-Hans",
                "LibrarySavedViewsVisibleCountFormat"));
        Assert.Equal(
            "Showing {0} of {1}",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsVisibleCountFormat"));
        Assert.Equal(
            "当前名称查找与显示范围没有匹配。",
            ResourceValue(
                "zh-Hans",
                "LibrarySavedViewsNameFilterEmpty.Text"));
        Assert.Equal(
            "No saved views in the current display scope match the name search.",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsNameFilterEmpty.Text"));
        Assert.Contains(
            "不会搜索已保存条件或草稿",
            ResourceValue(
                "zh-Hans",
                "LibrarySavedViewsNameFilter."
                + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"),
            StringComparison.Ordinal);
        Assert.Contains(
            "does not search saved conditions or drafts",
            ResourceValue(
                "en-US",
                "LibrarySavedViewsNameFilter."
                + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"),
            StringComparison.OrdinalIgnoreCase);
        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            foreach (string key in new[]
                     {
                         "LibrarySavedViewsNameFilter."
                         + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                         "LibrarySavedViewsClearNameFilter."
                         + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                         "LibrarySavedViewsVisibleCount."
                         + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                         "LibrarySavedViewsNameFilterEmpty."
                         + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"
                     })
            {
                Assert.False(string.IsNullOrWhiteSpace(
                    ResourceValue(language, key)));
            }
        }
    }

    [Fact]
    public void Saved_view_flyout_uses_a_fixed_scrolling_viewport()
    {
        XDocument page = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement flyout = page.Descendants().Single(element =>
            element.Name.LocalName == "Flyout"
            && element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibrarySavedViewsFlyout");
        Assert.Equal(
            "True",
            flyout.Attribute("ShouldConstrainToRootBounds")?.Value);
        XElement presenterStyle = flyout.Descendants().Single(element =>
            element.Name.LocalName == "Style"
            && element.Attribute("TargetType")?.Value == "FlyoutPresenter");
        var setters = presenterStyle.Elements()
            .Where(setter => setter.Name.LocalName == "Setter")
            .ToDictionary(
                setter => setter.Attribute("Property")!.Value,
                setter => setter.Attribute("Value")!.Value,
                StringComparer.Ordinal);
        // FlyoutBase resets presenter Width/Height to auto before opening and
        // re-runs placement whenever presenter size changes. The fixed footprint
        // must therefore live on the content viewport, not on FlyoutPresenter.
        Assert.False(setters.ContainsKey("Width"));
        Assert.False(setters.ContainsKey("Height"));
        Assert.Equal("480", setters["MinWidth"]);
        Assert.Equal("580", setters["MaxWidth"]);
        Assert.Equal("Disabled", setters["ScrollViewer.HorizontalScrollMode"]);
        Assert.Equal(
            "Disabled",
            setters["ScrollViewer.HorizontalScrollBarVisibility"]);
        Assert.Equal("Disabled", setters["ScrollViewer.VerticalScrollMode"]);
        Assert.Equal(
            "Disabled",
            setters["ScrollViewer.VerticalScrollBarVisibility"]);
        Assert.Equal("Disabled", setters["ScrollViewer.ZoomMode"]);

        XElement content = Assert.Single(
            flyout.Elements(),
            element => element.Name.LocalName
                != "Flyout.FlyoutPresenterStyle");
        Assert.Equal("ScrollViewer", content.Name.LocalName);
        Assert.Equal("460", content.Attribute("Width")?.Value);
        Assert.Equal("520", content.Attribute("Height")?.Value);
        Assert.Equal("Stretch", content.Attribute("HorizontalContentAlignment")?.Value);
        Assert.Equal("Top", content.Attribute("VerticalContentAlignment")?.Value);
        Assert.Equal("Disabled", content.Attribute("HorizontalScrollMode")?.Value);
        Assert.Equal(
            "Disabled",
            content.Attribute("HorizontalScrollBarVisibility")?.Value);
        Assert.Equal("Enabled", content.Attribute("VerticalScrollMode")?.Value);
        Assert.Equal("Auto", content.Attribute("VerticalScrollBarVisibility")?.Value);
        Assert.Equal("Disabled", content.Attribute("ZoomMode")?.Value);
        Assert.Equal("False", content.Attribute("IsTabStop")?.Value);
        Assert.Single(
            flyout.Descendants(),
            element => element.Name.LocalName == "ScrollViewer");
        XElement stack = Assert.Single(content.Elements());
        Assert.Equal("StackPanel", stack.Name.LocalName);
        Assert.Equal("Vertical", stack.Attribute("Orientation")?.Value);
        Assert.Null(stack.Attribute("Width"));
        XDocument tokens = LoadProductXaml("Styles/VisualTokens.xaml");
        double Token(string key) => double.Parse(
            tokens.Root!.Elements().Single(element =>
                    element.Attribute(XName.Get(
                        "Key",
                        "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value
                        == key)
                .Value,
            System.Globalization.CultureInfo.InvariantCulture);
        double minimumViewportWidth =
            Token("TraceFoldMinViewportWidth");
        double minimumViewportHeight =
            Token("TraceFoldMinViewportHeight");
        Assert.Equal(1024, minimumViewportWidth);
        Assert.Equal(720, minimumViewportHeight);
        // Default FlyoutPresenter padding (32 DIP) plus at most 2 DIP border on
        // each side still fits the approved minimum client viewport.
        Assert.True(460 + 36 <= minimumViewportWidth);
        Assert.True(520 + 36 <= minimumViewportHeight);
        string[] ids =
        [
            .. stack.Descendants()
                .Select(element => element.Attribute(
                    "AutomationProperties.AutomationId")?.Value)
                .Where(value => value is not null)!
        ];
        foreach (string required in new[]
                 {
                     "LibrarySavedViewsOnlyInapplicableToggle",
                     "LibrarySavedViewsNameFilter",
                     "LibrarySavedViewsVisibleCount",
                     "LibrarySavedViewsNameFilterEmpty",
                     "LibrarySavedViewsApplyButton",
                     "LibrarySavedViewsUpdateButton",
                     "LibrarySavedViewsRenameButton",
                     "LibrarySavedViewsDeleteButton"
                 })
        {
            Assert.Contains(required, ids);
        }
    }

    [Fact]
    public void Restore_originals_belong_to_the_review_and_never_to_the_inspection_controls()
    {
        XDocument settings = LoadProductXaml("Pages/SettingsPage.xaml");
        XElement panel = settings.Descendants().Single(element =>
            element.Attribute("Visibility")?.Value
                == "{x:Bind DataProtection.RestoreReviewVisibility, Mode=OneWay}");
        XElement Control(string suffix) => panel.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "DataProtectionReviewOriginals" + suffix);

        Assert.Equal("{x:Bind DataProtection.ReviewOriginalsSummary, Mode=OneWay}",
            Control("Summary").Attribute("Text")?.Value);
        Assert.Equal("{x:Bind DataProtection.ReviewOriginals, Mode=OneWay}",
            Control("").Attribute("ItemsSource")?.Value);
        Assert.Equal("{x:Bind DataProtection.ReviewOriginalsPageText, Mode=OneWay}",
            Control("Page").Attribute("Text")?.Value);
        Assert.Equal("{x:Bind DataProtection.ReviewOmittedOnly, Mode=TwoWay}",
            Control("OmittedOnly").Attribute("IsChecked")?.Value);
        Assert.Equal("{x:Bind DataProtection.ReviewPreviousOriginalsCommand}",
            Control("Previous").Attribute("Command")?.Value);
        Assert.Equal("{x:Bind DataProtection.ReviewNextOriginalsCommand}",
            Control("Next").Attribute("Command")?.Value);
        Assert.Contains(Control("").Descendants(),
            row => row.Attribute("Text")?.Value == "{x:Bind AccessibleName}");
    }

    [Fact]
    public void Cancel_restore_review_is_bound_to_release_and_not_to_apply()
    {
        XDocument settings = LoadProductXaml("Pages/SettingsPage.xaml");
        XElement button = settings.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "CancelDataProtectionRestoreReview");
        Assert.Equal("Button", button.Name.LocalName);
        Assert.Equal("{x:Bind DataProtection.CancelRestoreReviewCommand}",
            button.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind DataProtection.CanCancelRestoreReview, Mode=OneWay}",
            button.Attribute("IsEnabled")?.Value);
        Assert.Equal("{x:Bind DataProtection.CancelRestoreReviewLabel}",
            button.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(button.Attribute("AutomationProperties.Name")?.Value,
            button.Attribute("Content")?.Value);
        Assert.Contains(button.Ancestors(), ancestor =>
            ancestor.Attribute("Visibility")?.Value
                == "{x:Bind DataProtection.RestoreReviewVisibility, Mode=OneWay}");
        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            Assert.Equal(ResourceValue(language, "DataProtectionCancelRestoreReview"),
                ResourceValue(language, "CancelDataProtectionRestoreReview."
                    + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"));
        }
    }

    [Fact]
    public void Created_backup_folder_action_and_status_are_localized_and_accessible()
    {
        XDocument settings = LoadProductXaml("Pages/SettingsPage.xaml");
        XElement open = settings.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "OpenCreatedDataProtectionBackupFolder");
        XElement status = settings.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "OpenCreatedDataProtectionBackupFolderStatus");
        Assert.Equal("Button", open.Name.LocalName);
        Assert.Equal(
            "OpenCreatedDataProtectionBackup",
            open.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value);
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderLabel}",
            open.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderHelpText, Mode=OneWay}",
            open.Attribute("AutomationProperties.HelpText")?.Value);
        Assert.Equal(
            "TextBlock",
            status.Name.LocalName);
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderStatusMessage, Mode=OneWay}",
            status.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind DataProtection.OpenCreatedBackupFolderStatusVisibility, Mode=OneWay}",
            status.Attribute("Visibility")?.Value);
        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "OpenCreatedDataProtectionBackup.Content")));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "OpenCreatedDataProtectionBackup."
                    + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name")));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "DataProtectionBackupFolderOpenStatus."
                    + "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name")));
            foreach (string key in new[]
                     {
                         "DataProtectionOpenCreatedBackupFolder",
                         "DataProtectionOpenCreatedBackupFolderAccessibleNameFormat",
                         "DataProtectionOpenCreatedBackupFolderInProgress",
                         "DataProtectionOpenCreatedBackupFolderRequestedFormat",
                         "DataProtectionOpenCreatedBackupFolderUnavailableFormat",
                         "DataProtectionOpenCreatedBackupFolderRejectedFormat",
                         "DataProtectionOpenCreatedBackupFolderFailedFormat"
                     })
            {
                Assert.False(string.IsNullOrWhiteSpace(
                    ResourceValue(language, key)));
            }
        }

        Assert.Contains(
            "不代表已经观察到打开的窗口",
            ResourceValue(
                "zh-Hans",
                "DataProtectionOpenCreatedBackupFolderRequestedFormat"),
            StringComparison.Ordinal);
        Assert.Contains(
            "does not confirm",
            ResourceValue(
                "en-US",
                "DataProtectionOpenCreatedBackupFolderRequestedFormat"),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "未打开其他位置",
            ResourceValue(
                "zh-Hans",
                "DataProtectionOpenCreatedBackupFolderUnavailableFormat"),
            StringComparison.Ordinal);
        Assert.Contains(
            "No other location was opened",
            ResourceValue(
                "en-US",
                "DataProtectionOpenCreatedBackupFolderUnavailableFormat"),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mini_player_queue_exposes_entry_scoped_boundary_moves()
    {
        XDocument page = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement moveToStart = page.Descendants().Single(element =>
            element.Name.LocalName == "Button"
            && element.Attribute("Click")?.Value
                == "OnMoveQueueItemToStart");
        XElement moveToEnd = page.Descendants().Single(element =>
            element.Name.LocalName == "Button"
            && element.Attribute("Click")?.Value
                == "OnMoveQueueItemToEnd");

        Assert.Equal(
            "{x:Bind MoveToStartName}",
            moveToStart.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind MoveToStartVisibility}",
            moveToStart.Attribute("Visibility")?.Value);
        Assert.Equal("⤒", moveToStart.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind MoveToEndName}",
            moveToEnd.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind MoveToEndVisibility}",
            moveToEnd.Attribute("Visibility")?.Value);
        Assert.Equal("⤓", moveToEnd.Attribute("Content")?.Value);

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        Assert.Contains("row, -1, CancellationToken.None)", source, StringComparison.Ordinal);
        Assert.Contains("row, 1, CancellationToken.None)", source, StringComparison.Ordinal);
        Assert.Contains("RemoveQueueEntryAsync(row, CancellationToken.None)", source, StringComparison.Ordinal);
        Assert.Contains("SelectQueueEntryAsync(row, CancellationToken.None)", source, StringComparison.Ordinal);
        Assert.Contains(
            "MoveQueueEntryToBoundaryAsync(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "AudioQueueBoundary.Start",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "AudioQueueBoundary.End",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Mini_player_queue_exposes_localized_row_and_total_durations()
    {
        XDocument page = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement summary = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueDurationSummary");
        Assert.Equal("TextBlock", summary.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.QueueDurationSummary, Mode=OneWay}",
            summary.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.QueueDurationSummary, Mode=OneWay}",
            summary.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.QueueDurationSummaryVisibility, Mode=OneWay}",
            summary.Attribute("Visibility")?.Value);

        XElement rowDuration = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueEntryDuration");
        Assert.Equal("TextBlock", rowDuration.Name.LocalName);
        Assert.Equal(
            "{x:Bind DurationText}",
            rowDuration.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind DurationAccessibleText}",
            rowDuration.Attribute(
                "AutomationProperties.Name")?.Value);
        Assert.Equal(
            "CharacterEllipsis",
            rowDuration.Attribute("TextTrimming")?.Value);

        foreach (string language in new[]
                 {
                     "zh-Hans",
                     "en-US"
                 })
        {
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    UiTextKey.AudioQueueItemDurationAccessibleFormat)));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    UiTextKey.AudioQueueItemDurationUnknownAccessible)));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    UiTextKey.AudioQueueKnownDurationFormat)));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    UiTextKey.AudioQueueKnownDurationPartialFormat)));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    UiTextKey.AudioQueueDurationAllUnknownFormat)));
        }
    }

    [Fact]
    public void Mini_player_queue_flyout_closes_only_after_control_hides()
    {
        Assert.True(MiniPlayerControl.ShouldCloseQueueFlyout(
            Microsoft.UI.Xaml.Visibility.Collapsed));
        Assert.False(MiniPlayerControl.ShouldCloseQueueFlyout(
            Microsoft.UI.Xaml.Visibility.Visible));

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        Assert.Contains(
            "RegisterPropertyChangedCallback(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "VisibilityProperty",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "QueueFlyout.IsOpen",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "QueueFlyout.Hide()",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "UnregisterPropertyChangedCallback(VisibilityProperty, token)",
            source,
            StringComparison.Ordinal);
        Assert.Contains("Loaded += OnLoaded", source, StringComparison.Ordinal);
        Assert.Contains(
            "Unloaded += OnUnloaded",
            source,
            StringComparison.Ordinal);

        XDocument xaml = LoadProductXaml("Controls/MiniPlayerControl.xaml");
        XElement clear = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerClearQueue");
        Assert.Equal(
            "{x:Bind ViewModel.ClearQueueCommand, Mode=OneWay}",
            clear.Attribute("Command")?.Value);
        Assert.Null(clear.Attribute("Click"));
        XElement locate = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerLocateCurrent");
        Assert.Equal(
            "OnLocateCurrentQueueItemClick",
            locate.Attribute("Click")?.Value);
        Assert.Null(locate.Attribute("Command"));
        XElement showInLibrary = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerShowInLibrary");
        Assert.Equal(
            "OnShowCurrentTrackInLibraryClick",
            showInLibrary.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CanShowCurrentTrackInLibrary, Mode=OneWay}",
            showInLibrary.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.ShowCurrentTrackInLibraryAccessibleName, Mode=OneWay}",
            showInLibrary.Attribute("AutomationProperties.Name")?.Value);
        XElement undo = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerUndoClearQueue");
        Assert.Equal(
            "{x:Bind ViewModel.UndoClearQueueCommand, Mode=OneWay}",
            undo.Attribute("Command")?.Value);
        Assert.Null(undo.Attribute("Click"));
        XElement undoRemove = xaml.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerUndoRemoveQueueEntry");
        Assert.Equal(
            "{x:Bind ViewModel.UndoQueueEntryRemovalCommand, Mode=OneWay}",
            undoRemove.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.UndoQueueEntryRemovalVisibility, Mode=OneWay}",
            undoRemove.Attribute("Visibility")?.Value);
        Assert.Null(undoRemove.Attribute("Click"));
        Assert.Contains(
            "QueueList.ScrollIntoView(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "DispatcherQueue.TryEnqueue(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "CurrentEntryId != entryId",
            source,
            StringComparison.Ordinal);
        string shellSource = File.ReadAllText(FindFile(
            ProductRoot + "/Shell/ShellPage.xaml.cs"));
        Assert.Contains(
            "MiniPlayer.QueueEntryLibraryNavigationRequested +=",
            shellSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "_audioLibraryNavigation.OpenAsync(",
            shellSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "PageNavigationStarted",
            File.ReadAllText(FindFile(
                ProductRoot + "/Shell/ShellViewModel.cs")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Library_play_next_uses_the_audio_command_and_explicit_availability()
    {
        XDocument xaml = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement button = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibraryPlayNextSelectedAudio");
        Assert.Equal(
            "{x:Bind ViewModel.Audio.PlayNextSelectedCommand}",
            button.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Audio.CanPlayNextSelected, Mode=OneWay}",
            button.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Audio.PlayNextSelectedLabel, Mode=OneWay}",
            button.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Audio.PlayNextSelectedLabel, Mode=OneWay}",
            button.Attribute("AutomationProperties.Name")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "zh-Hans",
                "LibraryPlayNextSelectedAudio."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.HelpText")));
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "en-US",
                "LibraryPlayNextSelectedAudio."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.HelpText")));
    }

    [Fact]
    public void Software_library_inspector_binds_the_registered_catalog()
    {
        XDocument xaml = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement catalog = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareCatalog");
        Assert.Equal("Expander", catalog.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareCatalogVisibility, Mode=OneWay}",
            catalog.Attribute("Visibility")?.Value);
        XElement list = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareCatalogList");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareInventoryRows, Mode=OneWay}",
            list.Attribute("ItemsSource")?.Value);
        XElement loadMore = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareCatalogLoadMore");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.LoadMoreSoftwareInventoryCommand}",
            loadMore.Attribute("Command")?.Value);
        XElement launches = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchEntriesList");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchEntryRows, Mode=OneWay}",
            launches.Attribute("ItemsSource")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SelectedSoftwareLaunchEntry, Mode=TwoWay}",
            launches.Attribute("SelectedItem")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.HasSoftwareLaunchEntries, Mode=OneWay}",
            launches.Attribute("IsEnabled")?.Value);
        Assert.Equal("Single", launches.Attribute("SelectionMode")?.Value);
        XElement reviewSelected = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchReviewSelectedButton");
        Assert.Equal("Button", reviewSelected.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.ReviewSelectedSoftwareLaunchEntryCommand}",
            reviewSelected.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SoftwareLaunchReviewButtonLabel}",
            reviewSelected.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SoftwareLaunchReviewButtonLabel}",
            reviewSelected.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SoftwareLaunchReviewHelpText}",
            reviewSelected.Attribute("AutomationProperties.HelpText")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchReviewVisibility, Mode=OneWay}",
            reviewSelected.Parent?.Attribute("Visibility")?.Value);
        XElement reviewStatus = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchReviewStatus");
        Assert.Equal(
            "{x:Bind ViewModel.SoftwareLaunchReviewStatusMessage, Mode=OneWay}",
            reviewStatus.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SoftwareLaunchReviewStatusMessage, Mode=OneWay}",
            reviewStatus.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SoftwareLaunchReviewStatusVisibility, Mode=OneWay}",
            reviewStatus.Attribute("Visibility")?.Value);
        Assert.Equal(
            "核对所选启动入口",
            ResourceValue("zh-Hans", "LibrarySoftwareLaunchReviewButton"));
        Assert.Equal(
            "Check selected launch entry",
            ResourceValue("en-US", "LibrarySoftwareLaunchReviewButton"));
        Assert.Contains(
            "{0}",
            ResourceValue(
                "zh-Hans",
                "LibrarySoftwareLaunchReviewConfirmedFormat"),
            StringComparison.Ordinal);
        Assert.Contains(
            "{0}",
            ResourceValue(
                "en-US",
                "LibrarySoftwareLaunchReviewConfirmedFormat"),
            StringComparison.Ordinal);
        XElement filterSelectedEntry = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryFilterSelectedEntryButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.FilterSoftwareLaunchHistoryBySelectedEntryCommand, Mode=OneWay}",
            filterSelectedEntry.Attribute("Command")?.Value);
        XElement showWholePackage = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryShowAllEntriesButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.ClearSoftwareLaunchHistoryEntryFilterCommand, Mode=OneWay}",
            showWholePackage.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryClearEntryFilterVisibility, Mode=OneWay}",
            showWholePackage.Attribute("Visibility")?.Value);
        XElement filterStatus = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryEntryFilterStatus");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryFilterText, Mode=OneWay}",
            filterStatus.Attribute("Text")?.Value);
        XElement statusSelector = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryStatusSelector");
        Assert.Equal("ComboBox", statusSelector.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryStatusOptions, Mode=OneWay}",
            statusSelector.Attribute("ItemsSource")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SelectedSoftwareLaunchHistoryStatus, Mode=TwoWay}",
            statusSelector.Attribute("SelectedItem")?.Value);
        Assert.Equal("Label", statusSelector.Attribute("DisplayMemberPath")?.Value);
        XElement applyStatus = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryApplyStatusButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.ApplySoftwareLaunchHistoryStatusFilterCommand, Mode=OneWay}",
            applyStatus.Attribute("Command")?.Value);
        XElement showAllStatuses = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryShowAllStatusesButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.ClearSoftwareLaunchHistoryStatusFilterCommand, Mode=OneWay}",
            showAllStatuses.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryClearStatusFilterVisibility, Mode=OneWay}",
            showAllStatuses.Attribute("Visibility")?.Value);
        XElement history = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryList");
        Assert.Equal("ListView", history.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryRows, Mode=OneWay}",
            history.Attribute("ItemsSource")?.Value);
        XElement historyStatus = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryStatus");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryStatusMessage, Mode=OneWay}",
            historyStatus.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryStatusVisibility, Mode=OneWay}",
            historyStatus.Attribute("Visibility")?.Value);
        XElement historyRefresh = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryRefreshButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.RefreshSoftwareLaunchHistoryCommand, Mode=OneWay}",
            historyRefresh.Attribute("Command")?.Value);
        XElement historyLoadMore = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareLaunchHistoryLoadMoreButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.LoadMoreSoftwareLaunchHistoryCommand, Mode=OneWay}",
            historyLoadMore.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareLaunchHistoryLoadMoreVisibility, Mode=OneWay}",
            historyLoadMore.Attribute("Visibility")?.Value);
        XElement importRecord = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibrarySoftwareImportRecord");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareImportRecordVisibility, Mode=OneWay}",
            importRecord.Attribute("Visibility")?.Value);
        XElement importRecordButton =
            xaml.Descendants().Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                    == "LibrarySoftwareImportRecordButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.LoadSoftwareImportRecordCommand, Mode=OneWay}",
            importRecordButton.Attribute("Command")?.Value);
        XElement importRecordDetails =
            xaml.Descendants().Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                    == "LibrarySoftwareImportRecordDetails");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareImportRecordDetailsVisibility, Mode=OneWay}",
            importRecordDetails.Attribute("Visibility")?.Value);
        XElement importRecordStatus =
            xaml.Descendants().Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                    == "LibrarySoftwareImportRecordStatus");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.SoftwareImportRecordStatusMessage, Mode=OneWay}",
            importRecordStatus.Attribute("Text")?.Value);
    }

    [Fact]
    public void Reading_progress_window_exposes_bounded_kind_selection_and_dynamic_empty_text()
    {
        XDocument xaml = LoadProductXaml(
            "Controls/ReadingProgressWindow.xaml");
        XElement selector = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ReadingProgressKindSelector");
        Assert.Equal("ComboBox", selector.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.KindOptions}",
            selector.Attribute("ItemsSource")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SelectedKind, Mode=TwoWay}",
            selector.Attribute("SelectedItem")?.Value);
        Assert.Equal("Label", selector.Attribute("DisplayMemberPath")?.Value);

        XElement empty = xaml.Descendants().Single(element =>
            element.Attribute(XName.Get(
                "Uid",
                "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value
                == "ReadingProgressEmpty");
        Assert.Equal(
            "{x:Bind ViewModel.EmptyText, Mode=OneWay}",
            empty.Attribute("Text")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "zh-Hans",
                "ReadingProgressKindSelector."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name")));
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "en-US",
                "ReadingProgressKindSelector."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name")));

        XElement searchBox = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ReadingProgressSearchBox");
        Assert.Equal("TextBox", searchBox.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.SearchText, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            searchBox.Attribute("Text")?.Value);
        XElement searchButton = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ReadingProgressSearchButton");
        Assert.Equal(
            "{x:Bind ViewModel.SearchCommand, Mode=OneWay}",
            searchButton.Attribute("Command")?.Value);
        XElement clearButton = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ReadingProgressClearSearchButton");
        Assert.Equal(
            "{x:Bind ViewModel.ClearSearchCommand, Mode=OneWay}",
            clearButton.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.SearchClearVisibility, Mode=OneWay}",
            clearButton.Attribute("Visibility")?.Value);

        XElement retryPage = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ReadingProgressRetryPageButton");
        Assert.Equal("Button", retryPage.Name.LocalName);
        Assert.Equal("{x:Bind ViewModel.RetryPageCommand, Mode=OneWay}", retryPage.Attribute("Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.RetryPageText, Mode=OneWay}", retryPage.Attribute("Content")?.Value);
        Assert.Equal(retryPage.Attribute("Content")?.Value, retryPage.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("{x:Bind ViewModel.RetryPageVisibility, Mode=OneWay}", retryPage.Attribute("Visibility")?.Value);

        XElement showInLibrary = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ReadingProgressShowInLibraryButton");
        Assert.Equal("Button", showInLibrary.Name.LocalName);
        Assert.Equal(
            "{x:Bind ViewModel.ShowInLibraryCommand, Mode=OneWay}",
            showInLibrary.Attribute("Command")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "zh-Hans",
                "ReadingProgressShowInLibrary." +
                "[using:Microsoft.UI.Xaml.Automation]" +
                "AutomationProperties.Name")));
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "en-US",
                "ReadingProgressShowInLibrary." +
                "[using:Microsoft.UI.Xaml.Automation]" +
                "AutomationProperties.Name")));
    }

    [Fact]
    public void Ebook_bookmark_filter_uses_visible_items_and_localized_state()
    {
        XDocument page = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement filter = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibraryEBookReaderBookmarkFilter");
        Assert.Equal("TextBox", filter.Name.LocalName);
        Assert.Equal("128", filter.Attribute("MaxLength")?.Value);
        Assert.Equal(
            "{x:Bind EBookReader.BookmarkFilterText, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            filter.Attribute("Text")?.Value);

        XElement clear = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibraryEBookReaderBookmarkFilterClear");
        Assert.Equal(
            "{x:Bind EBookReader.ClearBookmarkFilterCommand, Mode=OneWay}",
            clear.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind EBookReader.BookmarkFilterClearVisibility, Mode=OneWay}",
            clear.Attribute("Visibility")?.Value);

        XElement summary = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibraryEBookReaderBookmarkFilterSummary");
        Assert.Equal(
            "{x:Bind EBookReader.BookmarkMatchSummary, Mode=OneWay}",
            summary.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind EBookReader.BookmarkMatchSummaryVisibility, Mode=OneWay}",
            summary.Attribute("Visibility")?.Value);
        XElement noMatches = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibraryEBookReaderBookmarkFilterNoMatches");
        Assert.Equal(
            "{x:Bind EBookReader.BookmarkFilterNoMatchesText, Mode=OneWay}",
            noMatches.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind EBookReader.BookmarkNoMatchesVisibility, Mode=OneWay}",
            noMatches.Attribute("Visibility")?.Value);

        XElement picker = page.Descendants().Single(element =>
            element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibraryEBookReaderBookmarkPicker");
        Assert.Equal(
            "{x:Bind EBookReader.VisibleBookmarks, Mode=OneWay}",
            picker.Attribute("ItemsSource")?.Value);
        Assert.Equal(
            "{x:Bind EBookReader.SelectedVisibleBookmark, Mode=TwoWay}",
            picker.Attribute("SelectedItem")?.Value);

        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "LibraryPageEBookReaderBookmarkFilter."
                        + "[using:Microsoft.UI.Xaml.Automation]"
                        + "AutomationProperties.Name")));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "LibraryPageEBookReaderBookmarkFilterClear."
                        + "[using:Microsoft.UI.Xaml.Automation]"
                        + "AutomationProperties.Name")));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "EBookReaderBookmarkFilterSummaryFormat")));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "EBookReaderBookmarkFilterNoMatches")));
            Assert.False(string.IsNullOrWhiteSpace(
                ResourceValue(
                    language,
                    "EBookReaderBookmarkFilterTooLongFormat")));
        }
    }

    [Fact]
    public void Ebook_bookmark_space_search_uses_one_shared_keyboard_panel()
    {
        XDocument page = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement[] panels = page.Descendants()
            .Where(element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "LibraryEBookBookmarkSearchPanel")
            .ToArray();
        XElement panel = Assert.Single(panels);
        Assert.Equal(
            "{x:Bind EBookBookmarkSearch.PanelVisibility, Mode=OneWay}",
            panel.Attribute("Visibility")?.Value);
        Assert.DoesNotContain(
            panel.Ancestors(),
            ancestor => ancestor.Attribute("Visibility")?.Value
                == "{x:Bind ViewModel.SingleSelectionVisibility, Mode=OneWay}");

        XElement globalToggle = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibraryEBookBookmarkSearchToggleButton");
        Assert.Equal("ToggleButton", globalToggle.Name.LocalName);
        Assert.Equal(
            "OnEBookBookmarkSearchToggleClick",
            globalToggle.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind EBookBookmarkSearch.IsExpanded, Mode=OneWay}",
            globalToggle.Attribute("IsChecked")?.Value);

        XElement inspectorToggle = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibraryEBookBookmarkSearchInspectorToggleButton");
        Assert.Equal("ToggleButton", inspectorToggle.Name.LocalName);
        Assert.Equal(
            "OnEBookBookmarkSearchToggleClick",
            inspectorToggle.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind EBookBookmarkSearch.IsExpanded, Mode=OneWay}",
            inspectorToggle.Attribute("IsChecked")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.EBookBookmarkSearchVisibility, Mode=OneWay}",
            inspectorToggle.Attribute("Visibility")?.Value);

        XElement close = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibraryEBookBookmarkSearchCloseButton");
        Assert.Equal("Button", close.Name.LocalName);
        Assert.Equal(
            "OnEBookBookmarkSearchCloseClick",
            close.Attribute("Click")?.Value);
        XElement notice = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibraryEBookBookmarkSearchNotice");
        Assert.Equal("TextBlock", notice.Name.LocalName);
        Assert.Equal(
            "Polite",
            notice.Attribute("AutomationProperties.LiveSetting")?.Value);
        Assert.Equal("Collapsed", notice.Attribute("Visibility")?.Value);

        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            foreach (string key in new[]
                     {
                         "EBookBookmarkSearchBatchSelectionUnsupported",
                         "LibraryPageEBookBookmarkSearchToggleButton.Content",
                         "LibraryPageEBookBookmarkSearchToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                         "LibraryPageEBookBookmarkSearchToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText",
                         "LibraryPageEBookBookmarkSearchInspectorToggleButton.Content",
                         "LibraryPageEBookBookmarkSearchInspectorToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                         "LibraryPageEBookBookmarkSearchInspectorToggleButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText",
                         "LibraryPageEBookBookmarkSearchCloseButton.Content",
                         "LibraryPageEBookBookmarkSearchCloseButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"
                     })
            {
                Assert.False(string.IsNullOrWhiteSpace(
                    ResourceValue(language, key)));
            }
        }
    }

    [Fact]
    public void Lifecycle_history_exposes_a_localized_load_more_command()
    {
        XDocument xaml = LoadProductXaml("Pages/LibraryPage.xaml");
        XElement button = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "LibraryLifecycleHistoryLoadMoreButton");
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.LoadMoreLifecycleHistoryCommand, Mode=OneWay}",
            button.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.LifecycleHistoryLoadMoreLabel, Mode=OneWay}",
            button.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.Inspector.LifecycleHistoryLoadMoreVisibility, Mode=OneWay}",
            button.Attribute("Visibility")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "zh-Hans",
                "LibraryPageLibraryLifecycleHistoryLoadMoreButton."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name")));
        Assert.False(string.IsNullOrWhiteSpace(
            ResourceValue(
                "en-US",
                "LibraryPageLibraryLifecycleHistoryLoadMoreButton."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name")));
    }

    [Fact]
    public void Queue_title_and_artist_location_uses_only_the_current_queue_snapshot()
    {
        XDocument xaml = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement input = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueLocateInput");
        Assert.Equal(
            "{x:Bind ViewModel.QueueLocateQuery, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            input.Attribute("Text")?.Value);
        Assert.Equal(
            "OnQueueLocateQueryKeyDown",
            input.Attribute("KeyDown")?.Value);
        Assert.Contains(
            "display name",
            ResourceValue(
                "en-US",
                "AudioMiniPlayerQueueLocateInput."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name"),
            StringComparison.OrdinalIgnoreCase);
        XElement search = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueLocateSearch");
        Assert.Equal(
            "{x:Bind ViewModel.SearchQueueLocateCommand, Mode=OneWay}",
            search.Attribute("Command")?.Value);
        XElement results = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueLocateResults");
        Assert.Equal(
            "{x:Bind ViewModel.QueueLocateResults, Mode=OneWay}",
            results.Attribute("ItemsSource")?.Value);
        XElement showMore = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueLocateShowMore");
        Assert.Equal(
            "OnShowMoreQueueLocateClick",
            showMore.Attribute("Click")?.Value);
        Assert.Null(showMore.Attribute("Command"));
        Assert.Equal(
            "{x:Bind ViewModel.CanShowMoreQueueLocate, Mode=OneWay}",
            showMore.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.QueueLocateShowMoreVisibility, Mode=OneWay}",
            showMore.Attribute("Visibility")?.Value);
        Assert.Equal(
            "OnQueueLocateResultClick",
            results.Attribute("ItemClick")?.Value);
        Assert.NotEqual(
            "OnQueueItemClick",
            results.Attribute("ItemClick")?.Value);
        foreach ((string automationId, string textBinding) in new[]
                 {
                     (
                         "AudioMiniPlayerQueueLocateSongTitle",
                         "{x:Bind SongTitleText}"),
                     (
                         "AudioMiniPlayerQueueSongTitle",
                         "{x:Bind SongTitleText}")
                 })
        {
            XElement songTitle = xaml.Descendants().Single(element =>
                element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == automationId);
            Assert.Equal(
                textBinding,
                songTitle.Attribute("Text")?.Value);
            Assert.Equal(
                "{x:Bind SongTitleVisibility}",
                songTitle.Attribute("Visibility")?.Value);
            Assert.Equal(
                "{x:Bind SongTitleText}",
                songTitle.Attribute(
                    "AutomationProperties.Name")?.Value);
        }

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        foreach (string required in new[]
        {
            "expectedViewModel.TryResolveQueueLocateTarget(",
            "QueueLocateResultsList.ItemsSource",
            "OnShowMoreQueueLocateClick",
            "previousCount",
            "firstNew",
            "QueueLocateResultsList.ScrollIntoView(",
            "QueueList.ScrollIntoView(",
            "FocusQueueRowWithRetries(",
            "QueueList.UpdateLayout();",
            "container.Focus(FocusState.Programmatic)",
            "ReportQueueLocateResultFocusing(result)",
            "ReportQueueLocateResultFocusFailed(result)",
            "ReportQueueLocateResultLocated(result)"
        })
        {
            Assert.Contains(required, source, StringComparison.Ordinal);
        }
        int start = source.IndexOf(
            "private void OnQueueLocateResultClick(",
            StringComparison.Ordinal);
        int end = source.IndexOf(
            "private void OnLocateCurrentQueueItemClick(",
            start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        Assert.DoesNotContain(
            "SelectQueueEntryAsync",
            source[start..end],
            StringComparison.Ordinal);
    }

    [Fact]
    public void Queue_locate_switch_button_is_independent_current_disabled_and_accessible()
    {
        XDocument xaml = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement button = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerQueueLocateSwitch");
        Assert.Equal("Button", button.Name.LocalName);
        Assert.Equal(
            "{x:Bind SwitchToTrackAccessibleName, Mode=OneTime}",
            button.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind CanSwitchToTrack, Mode=OneTime}",
            button.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "OnQueueLocateResultSwitchToTrackClick",
            button.Attribute("Click")?.Value);
        Assert.Equal(
            "OnQueueEntryActionTapped",
            button.Attribute("Tapped")?.Value);
        Assert.Equal(
            "切到此曲",
            ResourceValue(
                "zh-Hans",
                "AudioMiniPlayerQueueLocateSwitch.Content"));
        Assert.Equal(
            "Switch to this track",
            ResourceValue(
                "en-US",
                "AudioMiniPlayerQueueLocateSwitch.Content"));
        Assert.Contains(
            "已是当前曲目",
            ResourceValue(
                "zh-Hans",
                "AudioMiniPlayerQueueLocateSwitch."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.HelpText"),
            StringComparison.Ordinal);
        Assert.Contains(
            "already current",
            ResourceValue(
                "en-US",
                "AudioMiniPlayerQueueLocateSwitch."
                    + "[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.HelpText"),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            "切到此曲：{0}，{1}",
            ResourceValue(
                "zh-Hans",
                "AudioQueueLocateSwitchToTrackAccessibleFormat"));
        Assert.Equal(
            "Switch to this track: {0}, {1}",
            ResourceValue(
                "en-US",
                "AudioQueueLocateSwitchToTrackAccessibleFormat"));

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        int clickStart = source.IndexOf(
            "private void OnQueueLocateResultClick(",
            StringComparison.Ordinal);
        int locateCurrent = source.IndexOf(
            "private void OnLocateCurrentQueueItemClick(",
            clickStart,
            StringComparison.Ordinal);
        Assert.True(clickStart >= 0 && locateCurrent > clickStart);
        string locateHandler = source[clickStart..locateCurrent];
        Assert.Contains(
            "_suppressedQueueLocateItemClickResult",
            locateHandler,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReferenceEquals(",
            locateHandler,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "SelectQueueEntryAsync",
            locateHandler,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "SwitchToQueueLocateResultAsync",
            locateHandler,
            StringComparison.Ordinal);

        int switchStart = source.IndexOf(
            "private async void OnQueueLocateResultSwitchToTrackClick(",
            StringComparison.Ordinal);
        int switchEnd = source.IndexOf(
            "private void OnShowCurrentTrackInLibraryClick(",
            switchStart,
            StringComparison.Ordinal);
        Assert.True(switchStart >= 0 && switchEnd > switchStart);
        string switchHandler = source[switchStart..switchEnd];
        Assert.Contains(
            "DataContext: AudioQueueLocateResult result",
            switchHandler,
            StringComparison.Ordinal);
        Assert.Contains(
            "_suppressedQueueLocateItemClickResult = result;",
            switchHandler,
            StringComparison.Ordinal);
        Assert.Contains(
            "DispatcherQueue.TryEnqueue(",
            switchHandler,
            StringComparison.Ordinal);
        Assert.Contains(
            "SwitchToQueueLocateResultAsync(",
            switchHandler,
            StringComparison.Ordinal);
        foreach (string forbidden in new[]
                 {
                     "Focus(",
                     "ScrollIntoView(",
                     "ReportQueueLocateResult",
                     "OnQueueLocateResultClick(",
                     "SelectQueueEntryAsync("
                 })
        {
            Assert.DoesNotContain(
                forbidden,
                switchHandler,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Current_track_song_title_is_separate_ellipsized_and_uia_named()
    {
        XDocument xaml = LoadProductXaml(
            "Controls/MiniPlayerControl.xaml");
        XElement title = xaml.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "AudioMiniPlayerCurrentSongTitle");
        Assert.Equal(
            "{x:Bind ViewModel.CurrentSongTitleText, Mode=OneWay}",
            title.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CurrentSongTitle, Mode=OneWay}",
            title.Attribute(
                "AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CurrentSongTitleVisibility, Mode=OneWay}",
            title.Attribute("Visibility")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.CurrentSongTitleText, Mode=OneWay}",
            title.Attribute("ToolTipService.ToolTip")?.Value);
        Assert.Equal(
            "CharacterEllipsis",
            title.Attribute("TextTrimming")?.Value);
        Assert.Equal("NoWrap", title.Attribute("TextWrapping")?.Value);
        Assert.Equal("1", title.Attribute("MaxLines")?.Value);
        Assert.Equal(
            "Song title: {0}",
            ResourceValue("en-US", "AudioQueueSongTitleFormat"));
        Assert.Equal(
            "歌曲标题：{0}",
            ResourceValue("zh-Hans", "AudioQueueSongTitleFormat"));
    }

    [Fact]
    public void Queue_search_result_focus_retries_until_the_virtualized_row_exists()
    {
        Assert.Equal(
            QueueRowFocusDecision.Complete,
            MiniPlayerControl.DecideQueueRowFocus(
                interactionCurrent: true,
                hasContainer: true,
                focusSucceeded: true,
                remainingAttempts: 0));
        Assert.Equal(
            QueueRowFocusDecision.Retry,
            MiniPlayerControl.DecideQueueRowFocus(
                interactionCurrent: true,
                hasContainer: false,
                focusSucceeded: false,
                remainingAttempts: 3));
        Assert.Equal(
            QueueRowFocusDecision.Retry,
            MiniPlayerControl.DecideQueueRowFocus(
                interactionCurrent: true,
                hasContainer: true,
                focusSucceeded: false,
                remainingAttempts: 1));
        Assert.Equal(
            QueueRowFocusDecision.Failed,
            MiniPlayerControl.DecideQueueRowFocus(
                interactionCurrent: true,
                hasContainer: false,
                focusSucceeded: false,
                remainingAttempts: 0));
        Assert.Equal(
            QueueRowFocusDecision.Abandon,
            MiniPlayerControl.DecideQueueRowFocus(
                interactionCurrent: false,
                hasContainer: true,
                focusSucceeded: true,
                remainingAttempts: 3));

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        int start = source.IndexOf(
            "private void OnQueueLocateResultClick(",
            StringComparison.Ordinal);
        int end = source.IndexOf(
            "private void OnLocateCurrentQueueItemClick(",
            start,
            StringComparison.Ordinal);
        string handler = source[start..end];
        int updateLayout = handler.IndexOf(
            "QueueList.UpdateLayout();",
            StringComparison.Ordinal);
        int container = handler.IndexOf(
            "QueueList.ContainerFromItem(displayed)",
            StringComparison.Ordinal);
        Assert.True(
            updateLayout >= 0 && container > updateLayout,
            "A far-away result must request layout before checking whether "
            + "the virtualized queue row container exists.");
        Assert.Contains(
            "DispatcherQueue.TryEnqueue(",
            handler,
            StringComparison.Ordinal);
        Assert.Contains(
            "focusVersion == Volatile.Read(",
            handler,
            StringComparison.Ordinal);
        int showMoreStart = source.IndexOf(
            "private void OnShowMoreQueueLocateClick(",
            StringComparison.Ordinal);
        int showMoreEnd = source.IndexOf(
            "private void OnQueueLocateResultClick(",
            showMoreStart,
            StringComparison.Ordinal);
        Assert.True(showMoreStart >= 0 && showMoreEnd > showMoreStart);
        string showMoreHandler = source[showMoreStart..showMoreEnd];
        Assert.Contains(
            "QueueLocateResultsList.ScrollIntoView(",
            showMoreHandler,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "QueueList.ScrollIntoView(",
            showMoreHandler,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "SelectQueueEntryAsync",
            showMoreHandler,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Current_queue_location_requires_the_same_live_flyout_row_and_focus()
    {
        Assert.True(MiniPlayerControl.CanPublishQueueLocation(
            sameViewModel: true,
            controlLoaded: true,
            flyoutOpen: true,
            sameItemsSource: true,
            sameCurrentEntry: true,
            canLocate: true,
            sameDisplayedRow: true,
            hasContainer: true,
            focusSucceeded: true));
        foreach (int changed in Enumerable.Range(0, 9))
        {
            bool[] flags =
            [
                true, true, true, true, true, true, true, true, true
            ];
            flags[changed] = false;
            Assert.False(MiniPlayerControl.CanPublishQueueLocation(
                flags[0],
                flags[1],
                flags[2],
                flags[3],
                flags[4],
                flags[5],
                flags[6],
                flags[7],
                flags[8]));
        }

        string source = File.ReadAllText(FindFile(
            ProductRoot + "/Controls/MiniPlayerControl.xaml.cs"));
        foreach (string required in new[]
        {
            "ReferenceEquals(ViewModel, expectedViewModel)",
            "QueueFlyout.IsOpen",
            "ReferenceEquals(",
            "QueueList.ItemsSource",
            "ReferenceEquals(current, expectedRow)",
            "container.Focus(FocusState.Programmatic)",
            "CanPublishQueueLocation("
        })
        {
            Assert.Contains(required, source, StringComparison.Ordinal);
        }
        int report = source.IndexOf(
            "ReportCurrentQueueItemLocated()",
            StringComparison.Ordinal);
        int focus = source.LastIndexOf(
            "container.Focus(FocusState.Programmatic)",
            report,
            StringComparison.Ordinal);
        Assert.True(focus >= 0 && focus < report);
    }

    [Fact]
    public void Unified_search_uses_explicit_submit_and_result_open_events()
    {
        XDocument shell = LoadProductXaml("Shell/ShellPage.xaml");
        XElement searchBox = shell.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ShellSearchBox");
        XElement submit = shell.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ShellSearchSubmit");
        XElement navigation = shell.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "NavSearch");
        XElement results = LoadProductXaml("Pages/SearchPage.xaml")
            .Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "SearchPageResults");
        XElement resultButton = results.Descendants()
            .Single(element =>
                element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value
                    == "OnOpenResultClick");
        XElement relatedFilesButton = results.Descendants()
            .Single(element =>
                element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value
                    == "OnOpenRelatedFilesClick");
        XElement actualName = resultButton.Descendants()
            .Single(element =>
                element.Name.LocalName == "TextBlock"
                && element.Attribute("Text")?.Value
                    == "{x:Bind ActualNameText}");
        XElement actionText = resultButton.Descendants()
            .Single(element =>
                element.Name.LocalName == "TextBlock"
                && element.Attribute("Text")?.Value
                    == "{x:Bind ActionText}");
        XElement moreButton = results.Descendants()
            .Single(element =>
                element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value
                    == "OnOpenGroupMoreClick");
        XDocument page = LoadProductXaml("Pages/SearchPage.xaml");
        XElement retry = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == "SearchPageRetry");
        Assert.Equal("OnRetrySearchClick", retry.Attribute("Click")?.Value);
        Assert.Equal("{x:Bind ViewModel.CanRetry, Mode=OneWay}",
            retry.Attribute("IsEnabled")?.Value);
        Assert.Equal("{x:Bind ViewModel.RetryVisibility, Mode=OneWay}",
            retry.Attribute("Visibility")?.Value);
        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            Assert.False(string.IsNullOrWhiteSpace(ResourceValue(language, "SearchPageRetry.Content")));
            Assert.False(string.IsNullOrWhiteSpace(ResourceValue(language,
                "SearchPageRetry.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name")));
        }
        XElement includeMusicTags = page.Descendants()
            .Single(element =>
                element.Attribute(XName.Get(
                    "Name",
                    "http://schemas.microsoft.com/winfx/2006/xaml"))
                    ?.Value == "IncludeMusicTagsToggle");
        XElement submittedScope = page.Descendants()
            .Single(element =>
                element.Attribute(XName.Get(
                    "Name",
                    "http://schemas.microsoft.com/winfx/2006/xaml"))
                    ?.Value == "SubmittedLibrarySearchScope");

        Assert.Equal("OnGlobalSearchKeyDown",
            searchBox.Attribute("KeyDown")?.Value);
        Assert.Equal("OnGlobalSearchClick",
            submit.Attribute("Click")?.Value);
        Assert.Equal("search", navigation.Attribute("Tag")?.Value);
        Assert.Equal("OnOpenResultClick",
            resultButton.Attribute("Click")?.Value);
        Assert.Equal("OnOpenRelatedFilesClick",
            relatedFilesButton.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind RelatedFilesActionText}",
            relatedFilesButton.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind RelatedFilesAccessibleName}",
            relatedFilesButton.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind RelatedFilesVisibility}",
            relatedFilesButton.Attribute("Visibility")?.Value);
        Assert.Equal("Wrap", actualName.Attribute("TextWrapping")?.Value);
        Assert.Equal(
            "{x:Bind ActualNameVisibility}",
            actualName.Attribute("Visibility")?.Value);
        Assert.Equal("Wrap", actionText.Attribute("TextWrapping")?.Value);
        Assert.Equal("OnOpenGroupMoreClick",
            moreButton.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.IncludeMusicTags, Mode=TwoWay}",
            includeMusicTags.Attribute("IsChecked")?.Value);
        Assert.Null(includeMusicTags.Attribute("Click"));
        Assert.Null(includeMusicTags.Attribute("Command"));
        Assert.Equal(
            "{x:Bind ViewModel.SubmittedLibrarySearchScopeText, Mode=OneWay}",
            submittedScope.Attribute("Text")?.Value);
        Assert.DoesNotContain(
            shell.Descendants(),
            element =>
                element.Name.LocalName == "TextBox"
                && element.Attribute("TextChanged") is not null);
        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            Assert.False(string.IsNullOrWhiteSpace(ResourceValue(
                language,
                "SearchPageIncludeMusicTags.Content")));
            Assert.False(string.IsNullOrWhiteSpace(ResourceValue(
                language,
                "SearchPageIncludeMusicTagsHelp.Text")));
            foreach (string key in new[]
            {
                "SearchLibraryActualFileFormat",
                "SearchLibraryActualNameFormat",
                "SearchLibraryActualFolderFormat",
                "SearchLibrarySoftwarePackageFormat",
                "SearchInboxActualNameFormat",
                "SearchResultActionLibrary",
                "SearchResultActionInbox",
                "SearchResultActionTaxonomy",
                "SearchResultActionViewLibraryFiles",
                "SearchResultRelatedFilesAccessibleNameFormat",
                "SearchResultAccessibleNameSeparator"
            })
            {
                Assert.False(string.IsNullOrWhiteSpace(ResourceValue(
                    language,
                    key)));
            }
        }
    }

    [Fact]
    public void Activity_page_uses_explicit_refresh_and_accessible_row_actions()
    {
        XDocument shell = LoadProductXaml("Shell/ShellPage.xaml");
        XElement navigation = shell.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "NavActivity");
        XDocument page = LoadProductXaml("Pages/ActivityPage.xaml");
        XElement refresh = page.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityRefreshButton");
        XElement rowButton = page.Descendants()
            .Single(element =>
                element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value == "OnOpenInboxClick");

        Assert.Equal("activity", navigation.Attribute("Tag")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.RefreshCommand}",
            refresh.Attribute("Command")?.Value);
        Assert.Null(refresh.Attribute("Click"));
        Assert.Null(rowButton.Attribute("AutomationProperties.AutomationId"));
        Assert.Equal(
            "{x:Bind AccessibleName}",
            rowButton.Attribute("AutomationProperties.Name")?.Value);
        Assert.DoesNotContain(
            page.Descendants(),
            element => element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value is
                    "OnRetryClick" or "OnCancelClick" or "OnRecoverClick");
    }

    [Fact]
    public void Processing_history_job_lookup_result_precedes_history_rows_and_controls()
    {
        XDocument page = LoadProductXaml("Pages/ActivityPage.xaml");
        XElement section = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistorySection");
        XElement status = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryJobLookupStatus");
        XElement result = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryJobLookupResult");
        XElement historyRows = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryRows");
        XElement refresh = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryRefreshButton");

        Assert.Same(status.Parent, result.Parent);
        Assert.Contains(result, status.ElementsAfterSelf());
        Assert.Equal(
            "{x:Bind ViewModel.HistoryJobLookupRows, Mode=OneWay}",
            result.Attribute("ItemsSource")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.HistoryRows, Mode=OneWay}",
            historyRows.Attribute("ItemsSource")?.Value);
        Assert.Contains(
            result.Descendants(),
            element => element.Name.LocalName == "TextBlock"
                && element.Attribute("Text")?.Value == "{x:Bind JobText}");
        XElement openInbox = Assert.Single(
            result.Descendants(),
            element => element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value
                    == "OnOpenHistoryLookupInboxClick");
        Assert.Equal(
            "{x:Bind OpenInboxVisibility}",
            openInbox.Attribute("Visibility")?.Value);
        Assert.Equal(
            "{x:Bind OpenInboxLabel}",
            openInbox.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind OpenInboxAccessibleName}",
            openInbox.Attribute("AutomationProperties.Name")?.Value);
        XElement openOutput = Assert.Single(
            result.Descendants(),
            element => element.Name.LocalName == "Button"
                && element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == "ActivityHistoryJobLookupOpenOutputButton");
        Assert.Equal(
            "OnOpenHistoryLookupOutputClick",
            openOutput.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind OpenOutputVisibility}",
            openOutput.Attribute("Visibility")?.Value);
        Assert.Equal(
            "{x:Bind OpenOutputLabel}",
            openOutput.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind OpenOutputAccessibleName}",
            openOutput.Attribute("AutomationProperties.Name")?.Value);
        XElement retry = Assert.Single(
            result.Descendants(),
            element => element.Name.LocalName == "Button"
                && element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == "ActivityHistoryJobLookupRetryButton");
        Assert.Equal(
            "OnRetryHistoryLookupClick",
            retry.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind RetryVisibility}",
            retry.Attribute("Visibility")?.Value);
        Assert.Equal(
            "{x:Bind RetryLabel}",
            retry.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind RetryAccessibleName}",
            retry.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind CanRetry}",
            retry.Attribute("IsEnabled")?.Value);
        XElement openNewRetryJob = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryLookupNewRetryJobButton");
        Assert.Same(result.Parent, openNewRetryJob.Parent);
        Assert.Contains(result, openNewRetryJob.ElementsBeforeSelf());
        Assert.Equal(
            "{x:Bind ViewModel.OpenHistoryLookupNewJobCommand, Mode=OneWay}",
            openNewRetryJob.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.HistoryJobLookupNewJobActionLabel, Mode=OneWay}",
            openNewRetryJob.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.HistoryJobLookupNewJobVisibility, Mode=OneWay}",
            openNewRetryJob.Attribute("Visibility")?.Value);
        XElement viewInboxHistory = Assert.Single(
            result.Descendants(),
            element => element.Name.LocalName == "Button"
                && element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == "ActivityHistoryJobLookupInboxHistoryButton");
        Assert.Equal(
            "OnViewHistoryLookupInboxAttemptsClick",
            viewInboxHistory.Attribute("Click")?.Value);
        Assert.Equal(
            "{x:Bind ViewInboxHistoryVisibility}",
            viewInboxHistory.Attribute("Visibility")?.Value);
        Assert.Equal(
            "{x:Bind ViewInboxHistoryLabel}",
            viewInboxHistory.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewInboxHistoryAccessibleName}",
            viewInboxHistory.Attribute(
                "AutomationProperties.Name")?.Value);
        XElement inboxAttempts = page.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryInboxItemAttemptsSection");
        Assert.Same(result.Parent, inboxAttempts.Parent);
        Assert.Contains(inboxAttempts, result.ElementsAfterSelf());
        XElement inboxAttemptRows = inboxAttempts.Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "ActivityHistoryInboxItemAttempts");
        Assert.Equal(
            "{x:Bind ViewModel.HistoryInboxItemAttempts, Mode=OneWay}",
            inboxAttemptRows.Attribute("ItemsSource")?.Value);
        XElement loadEarlierInboxAttempts = inboxAttempts.Descendants()
            .Single(element =>
                element.Name.LocalName == "Button"
                && element.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == "ActivityHistoryInboxItemLoadMoreButton");
        Assert.Equal(
            "{x:Bind ViewModel.LoadMoreHistoryInboxItemAttemptsCommand, Mode=OneWay}",
            loadEarlierInboxAttempts.Attribute("Command")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.HistoryInboxItemLoadMoreLabel, Mode=OneWay}",
            loadEarlierInboxAttempts.Attribute("Content")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel.HistoryInboxItemMoreVisibility, Mode=OneWay}",
            loadEarlierInboxAttempts.Attribute("Visibility")?.Value);
        Assert.Equal(
            "Load earlier processing history for this Inbox item",
            loadEarlierInboxAttempts.Attribute(
                "AutomationProperties.Name")?.Value);
        Assert.DoesNotContain(
            historyRows.Descendants(),
            element => ReferenceEquals(element, result));

        XElement lookupGroup = status.Ancestors().First(element =>
            element.Parent == section);
        XElement controlsGroup = refresh.Ancestors().First(element =>
            element.Parent == section);
        List<XElement> sectionChildren = section.Elements().ToList();
        int lookupIndex = sectionChildren.IndexOf(lookupGroup);
        int controlsIndex = sectionChildren.IndexOf(controlsGroup);
        XElement pageRoot = section.Parent
            ?? throw new InvalidOperationException("Activity history section has no parent.");
        List<XElement> pageChildren = pageRoot.Elements().ToList();
        int historyIndex = pageChildren.IndexOf(historyRows);
        int historySectionIndex = pageChildren.IndexOf(section);

        Assert.InRange(lookupIndex, 0, sectionChildren.Count - 1);
        Assert.InRange(controlsIndex, 0, sectionChildren.Count - 1);
        Assert.InRange(historyIndex, 0, pageChildren.Count - 1);
        Assert.InRange(historySectionIndex, 0, pageChildren.Count - 1);
        Assert.True(lookupIndex < controlsIndex);
        Assert.True(historySectionIndex < historyIndex);
    }

    [Fact]
    public void Storage_usage_uses_explicit_refresh_and_non_identity_dynamic_rows()
    {
        XDocument page = LoadProductXaml("Pages/SettingsPage.xaml");
        XElement refresh = page.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "StorageUsageRefreshButton");
        XElement rows = page.Descendants()
            .Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value
                == "StorageUsageRows");

        Assert.Equal(
            "{x:Bind StorageUsage.RefreshCommand}",
            refresh.Attribute("Command")?.Value);
        Assert.Null(refresh.Attribute("Click"));
        Assert.DoesNotContain(
            rows.Descendants(),
            element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value is not null);
        Assert.Contains(
            rows.Descendants(),
            element => element.Name.LocalName == "Border"
                && element.Attribute("AutomationProperties.Name")?.Value
                    == "{x:Bind AccessibleName}");
        Assert.DoesNotContain(
            page.Descendants(),
            element => element.Name.LocalName == "Button"
                && element.Attribute("Click")?.Value is
                    "OnDeleteStorageClick" or "OnCleanupStorageClick");
    }

    [Fact]
    public void Every_human_xaml_text_attribute_has_bilingual_resources()
    {
        Dictionary<string, string> zhHans = ResourceValues("zh-Hans");
        Dictionary<string, string> enUs = ResourceValues("en-US");

        foreach (string file in LocalizedXamlFiles)
        {
            XDocument page = LoadProductXaml(file);
            foreach (XElement element in page.Root!.DescendantsAndSelf())
            {
                string? uid = element.Attribute(XName.Get(
                    "Uid",
                    "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
                foreach (XAttribute attribute in element.Attributes())
                {
                    if (!HumanTextAttributes.Contains(
                            attribute.Name.LocalName,
                            StringComparer.Ordinal)
                        || !attribute.Value.Any(IsCjk)
                        || attribute.Value.StartsWith('{'))
                    {
                        continue;
                    }

                    Assert.False(
                        string.IsNullOrWhiteSpace(uid),
                        $"Missing x:Uid in {file} on {element.Name.LocalName}.");
                    string suffix =
                        attribute.Name.LocalName.StartsWith(
                            "AutomationProperties.",
                            StringComparison.Ordinal)
                            ? ".[using:Microsoft.UI.Xaml.Automation]"
                                + attribute.Name.LocalName
                            : "." + attribute.Name.LocalName;
                    string key = uid + suffix;
                    Assert.True(
                        zhHans.TryGetValue(key, out string? chinese),
                        $"Missing zh-Hans resource '{key}'.");
                    Assert.Equal(attribute.Value, chinese!);
                    Assert.True(
                        enUs.TryGetValue(key, out string? english),
                        $"Missing en-US resource '{key}'.");
                    Assert.False(string.IsNullOrWhiteSpace(english));
                    Assert.DoesNotContain(english!, IsCjk);
                }
            }
        }
    }

    [Fact]
    public void Localized_saved_status_has_explicit_chinese_and_english_values()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement preparation = manifest.RootElement.GetProperty("sessionPreparation");
        JsonElement names = preparation.GetProperty("savedStatusTextByLanguage");

        Assert.Equal("设置已保存。", names.GetProperty("zh-Hans").GetString());
        Assert.Equal("Settings saved.", names.GetProperty("en-US").GetString());
        Assert.Equal(2, names.EnumerateObject().Count());
    }

    [Fact]
    public void Scenario_text_exposes_bilingual_ready_translations()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement scenarioText = manifest.RootElement.GetProperty("scenarioText");
        Assert.True(scenarioText.EnumerateObject().Count() >= 20);

        foreach (JsonProperty item in scenarioText.EnumerateObject())
        {
            JsonElement value = item.Value;
            Assert.False(string.IsNullOrWhiteSpace(
                value.GetProperty("text").GetString()));
            JsonElement languages = value.GetProperty("textByLanguage");
            Assert.False(string.IsNullOrWhiteSpace(
                languages.GetProperty("zh-Hans").GetString()));

            string state = value.GetProperty("localizationState").GetString()!;
            Assert.Equal("Ready", state);
            Assert.False(string.IsNullOrWhiteSpace(
                languages.GetProperty("en-US").GetString()));
        }

        Assert.Equal("Not checked",
            scenarioText.GetProperty("diagnostics.notChecked")
                .GetProperty("textByLanguage")
                .GetProperty("en-US")
                .GetString());
        Assert.Equal("Ready",
            scenarioText.GetProperty("library.filter.searchPlaceholder")
                .GetProperty("localizationState")
                .GetString());
        foreach (string key in new[]
        {
            "library.displayNameFilter.customized",
            "library.metadataMode.replaceOrClear",
            "taxonomy.termSeparator"
        })
        {
            JsonElement item = scenarioText.GetProperty(key);
            Assert.Equal("Ready",
                item.GetProperty("localizationState").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                item.GetProperty("textByLanguage")
                    .GetProperty("en-US")
                    .GetString()));
        }
        foreach (string key in new[]
        {
            "main.processingQueueRowPrefix",
            "main.processingReadyRowPrefix",
            "main.restartPhotoRowPrefix",
            "main.libraryRowName"
        })
        {
            JsonElement item = scenarioText.GetProperty(key);
            Assert.Equal("Ready",
                item.GetProperty("localizationState").GetString());
            Assert.Contains("{0}", item.GetProperty("text").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                item.GetProperty("textByLanguage")
                    .GetProperty("en-US")
                    .GetString()));
        }
        Assert.Equal(
            "正式文件 {0}，实际文件 {1}，{2}",
            scenarioText.GetProperty("main.libraryRowName")
                .GetProperty("text")
                .GetString());
    }

    [Fact]
    public void Dynamic_row_policy_uses_fixed_accessible_names_without_guid_selectors()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement rows = manifest.RootElement.GetProperty("dynamicRows");
        Assert.Equal(2, rows.GetArrayLength());
        foreach (JsonElement row in rows.EnumerateArray())
        {
            string file = row.GetProperty("file").GetString()!;
            string fixedName = row.GetProperty("fixedAccessibleName").GetString()!;
            JsonElement fixedNames =
                row.GetProperty("fixedAccessibleNameByLanguage");
            Assert.Equal(
                fixedName,
                fixedNames.GetProperty("zh-Hans").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                fixedNames.GetProperty("en-US").GetString()));
            Assert.Contains(file, new[] { "Pages/InboxPage.xaml", "Pages/LibraryPage.xaml" });
            Assert.Equal(
                file == "Pages/InboxPage.xaml"
                    ? "Inbox file paired.mp4"
                    : "Library file photo.jpg, actual file photo.jpg, Image",
                fixedNames.GetProperty("en-US").GetString());
            Assert.False(string.IsNullOrWhiteSpace(fixedName));
            Assert.DoesNotContain("guid", fixedName, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("accessible_name_prefix", row.GetProperty("selector").GetString());
            Assert.True(row.GetProperty("forbidGuidSelectors").GetBoolean());
            Assert.True(row.GetProperty("stateSuffixVaries").GetBoolean());
            Assert.Contains(row.GetProperty("fixedFilename").GetString()!, fixedName);
            Assert.Equal("{x:Bind AccessibleName, Mode=OneWay}",
                LoadProductXaml(file).Descendants().Single(element =>
                    element.Attribute("AutomationProperties.AutomationId")?.Value
                        == "{x:Bind AutomationId}")
                    .Attribute("AutomationProperties.Name")?.Value);
        }
    }

    [Theory]
    [InlineData("Pages/InboxPage.xaml", "InspectorPane")]
    [InlineData("Pages/LibraryPage.xaml", "LibraryInspectorPane")]
    [InlineData("Pages/TaxonomyPage.xaml", "TaxonomyInspectorPane")]
    public void Shared_inspector_uses_the_page_owned_id(string file, string inspectorId)
    {
        XDocument page = LoadProductXaml(file);
        XElement host = Assert.Single(page.Descendants(), element =>
            element.Name.LocalName == "ResponsiveInspectorHost");
        Assert.Null(host.Attribute("AutomationProperties.AutomationId"));
        XElement inspector = Assert.Single(host.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == inspectorId);
        Assert.Contains(inspector.Ancestors(), element =>
            element.Name.LocalName == "ResponsiveInspectorHost.InspectorContent");
    }

    [Fact]
    public void Programmatic_delete_confirmation_is_in_the_shared_contract()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement controls = manifest.RootElement.GetProperty("runtimeControls");
        string source = File.ReadAllText(FindFile(ProductRoot
            + "/Dialogs/WindowsTaxonomyMaintenanceDialogService.cs"));
        Assert.Equal(4, controls.GetArrayLength());
        foreach (JsonElement control in controls.EnumerateArray())
        {
            string id = control.GetProperty("automationId").GetString()!;
            string name = control.GetProperty("name").GetString()!;
            Assert.Contains(id, new[]
            {
                "TaxonomyDeleteConfirmDialog", "TaxonomyDeleteTermList",
                "LibraryMissingRemoveConfirmationMessage",
                "LibraryMissingRemoveConfirmDialog",
            });
            Assert.Matches("[\u4e00-\u9fff]", name);
            string target = id switch
            {
                "TaxonomyDeleteConfirmDialog" => "dialog",
                "TaxonomyDeleteTermList" => "terms",
                "LibraryMissingRemoveConfirmDialog" => "dialog",
                "LibraryMissingRemoveConfirmationMessage" => "warning",
                _ => throw new InvalidOperationException(id)
            };
            string resourceKey = id switch
            {
                "TaxonomyDeleteConfirmDialog" =>
                    UiTextKey.TaxonomyDeleteDialogName,
                "TaxonomyDeleteTermList" =>
                    UiTextKey.TaxonomyDeleteListAccessibleName,
                "LibraryMissingRemoveConfirmDialog" =>
                    UiTextKey.LibraryMissingRemoveDialogName,
                "LibraryMissingRemoveConfirmationMessage" =>
                    UiTextKey.LibraryMissingRemoveWarningName,
                _ => throw new InvalidOperationException(id)
            };
            source = id.StartsWith("LibraryMissing", StringComparison.Ordinal)
                ? File.ReadAllText(FindFile(ProductRoot
                    + "/Dialogs/WindowsLibraryMissingRecordDialogService.cs"))
                : File.ReadAllText(FindFile(ProductRoot
                    + "/Dialogs/WindowsTaxonomyMaintenanceDialogService.cs"));
            Assert.Contains(
                $"AutomationProperties.SetAutomationId({target}, \"{id}\")",
                source,
                StringComparison.Ordinal);
            Assert.Matches(
                "AutomationProperties\\.SetName\\(\\s*"
                + Regex.Escape(target)
                + ",\\s*strings\\.Get\\(\\s*UiTextKey\\."
                + Regex.Escape(resourceKey)
                + "\\s*\\)\\s*\\)",
                source);
            Assert.Equal(name, ResourceValue("zh-Hans", resourceKey));
            Assert.Equal(
                id.StartsWith("LibraryMissing", StringComparison.Ordinal)
                    ? "dialog:library_missing_remove"
                    : "dialog:taxonomy_delete",
                control.GetProperty("scope").GetString());
            Assert.Equal("static_id", control.GetProperty("dynamicSelectorPolicy").GetString());
        }
    }

    [Theory]
    [InlineData("InboxPage.xaml", "InboxOperationStatus", "待入库操作状态")]
    [InlineData("LibraryPage.xaml", "LibraryStatusMessage", "正式文件库状态消息")]
    [InlineData("SettingsPage.xaml", "SettingsStatusMessage", "设置状态消息")]
    [InlineData("InboxPage.xaml", "InboxAuthorInput", "输入待入库资料的作者")]
    [InlineData("InboxPage.xaml", "InboxAuthorInputTerms", "已添加的待入库资料作者")]
    [InlineData("InboxPage.xaml", "InboxSeriesInput", "输入待入库资料的系列")]
    [InlineData("InboxPage.xaml", "InboxSeriesInputTerms", "已添加的待入库资料系列")]
    [InlineData("InboxPage.xaml", "InboxTagInput", "输入待入库资料的内容标签")]
    [InlineData("InboxPage.xaml", "InboxTagInputTerms", "已添加的待入库资料内容标签")]
    [InlineData("LibraryPage.xaml", "LibraryAuthorInput", "输入正式文件库资料的作者")]
    [InlineData("LibraryPage.xaml", "LibraryAuthorInputTerms", "已添加的正式文件库资料作者")]
    [InlineData("LibraryPage.xaml", "LibrarySeriesInput", "输入正式文件库资料的系列")]
    [InlineData("LibraryPage.xaml", "LibrarySeriesInputTerms", "已添加的正式文件库资料系列")]
    [InlineData("LibraryPage.xaml", "LibraryTagInput", "输入正式文件库资料的内容标签")]
    [InlineData("LibraryPage.xaml", "LibraryTagInputTerms", "已添加的正式文件库资料内容标签")]
    public void Task_zero_name_stays_exact(string file, string id, string name) =>
        Assert.Equal(name, ResolveControl(file, id).Name);

    [Theory]
    [InlineData("Pages/InboxPage.xaml")]
    [InlineData("Pages/LibraryPage.xaml")]
    [InlineData("Pages/TaxonomyPage.xaml")]
    [InlineData("Dialogs/BatchIngestConfirmationDialog.xaml")]
    [InlineData("Dialogs/BatchMetadataDialog.xaml")]
    [InlineData("Dialogs/ConflictComparisonDialog.xaml")]
    [InlineData("Dialogs/LibraryBatchEditDialog.xaml")]
    [InlineData("Dialogs/TaxonomyMergeDialog.xaml")]
    [InlineData("Controls/MiniPlayerControl.xaml")]
    public void Disabled_buttons_explain_the_required_action(string file)
    {
        XElement[] buttons = [.. LoadProductXaml(file).Descendants()
            .Where(element => element.Name.LocalName == "Button"
                && element.Attribute("IsEnabled") is not null
                && element.Attribute("AutomationProperties.AutomationId") is { Value: var id }
                && !id.StartsWith('{'))];
        Assert.NotEmpty(buttons);
        foreach (XElement button in buttons)
        {
            string id = button.Attribute(
                "AutomationProperties.AutomationId")!.Value;
            string helpText =
                button.Attribute("AutomationProperties.HelpText")?.Value
                ?? string.Empty;
            if (!helpText.StartsWith("{x:Bind ", StringComparison.Ordinal))
            {
                Assert.Matches("[\u4e00-\u9fff]", helpText);
                continue;
            }

            if (file == "Dialogs/BatchIngestConfirmationDialog.xaml"
                && id == "BatchIngestConfirmButton")
            {
                Assert.Equal(
                    "{x:Bind ViewModel.ConfirmHelpText, Mode=OneWay}",
                    helpText);
                string batchIngestViewModelSource = File.ReadAllText(FindFile(
                    ProductRoot
                    + "/Dialogs/BatchIngestConfirmationViewModel.cs"));
                foreach (string key in new[]
                         {
                             UiTextKey.BatchIngestConfirmAvailableHelp,
                             UiTextKey.BatchIngestConfirmUnavailableHelp
                         })
                {
                    Assert.Contains("UiTextKey." + key,
                        batchIngestViewModelSource,
                        StringComparison.Ordinal);
                    Assert.Matches(
                        "[\u4e00-\u9fff]",
                        ResourceValue("zh-Hans", key));
                    Assert.DoesNotContain(
                        ResourceValue("en-US", key),
                        IsCjk);
                }

                continue;
            }

            (string File, string AutomationId, string Binding,
                string ResourceKey) contract = Assert.Single(
                    DynamicHelpTextContracts,
                    candidate => candidate.File == file
                        && candidate.AutomationId == id);
            Assert.Equal(
                "{x:Bind " + contract.Binding + ", Mode=OneWay}",
                helpText);
            string chinese = ResourceValue(
                "zh-Hans",
                contract.ResourceKey);
            string english = ResourceValue(
                "en-US",
                contract.ResourceKey);
            Assert.Matches("[\u4e00-\u9fff]", chinese);
            Assert.DoesNotContain(english, IsCjk);
            string sourcePath = contract.Binding.StartsWith(
                "ViewModel.",
                StringComparison.Ordinal)
                ? ProductRoot + "/Audio/AudioPlayerViewModel.cs"
                : ProductRoot + "/Reading/EBookPdfReaderViewModel.cs";
            string source = File.ReadAllText(FindFile(sourcePath));
            Assert.Contains(
                "UiTextKey." + contract.ResourceKey,
                source,
                StringComparison.Ordinal);
        }
        foreach (var contract in DynamicHelpTextContracts.Where(
            contract => contract.File == file))
        {
            Assert.Contains(
                buttons,
                button => button.Attribute(
                    "AutomationProperties.AutomationId")?.Value
                    == contract.AutomationId);
        }
    }

    public static TheoryData<string, string, string> RequiredControls => new()
    {
        { "InboxPage.xaml", "InboxAuthorInput", "AutoSuggestBox" },
        { "InboxPage.xaml", "InboxOperationStatus", "TextBlock" },
        { "LibraryPage.xaml", "LibraryAuthorInput", "AutoSuggestBox" },
        { "LibraryPage.xaml", "LibraryStatusMessage", "TextBlock" },
        { "LibraryPage.xaml", "LibraryEBookReaderBookmarksExpander", "Expander" },
        { "SettingsPage.xaml", "SettingsStatusMessage", "TextBlock" },
    };

    [Theory]
    [MemberData(nameof(RequiredControls))]
    public void Required_control_has_stable_id_name_and_native_control(
        string file,
        string id,
        string expectedElement)
    {
        (XElement element, string name) = ResolveControl(file, id);

        Assert.Equal(expectedElement, element.Name.LocalName);
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.Matches("[\u4e00-\u9fff]", name);
    }

    [Theory]
    [InlineData("InboxPage.xaml")]
    [InlineData("LibraryPage.xaml")]
    [InlineData("ActivityPage.xaml")]
    [InlineData("TaxonomyPage.xaml")]
    [InlineData("SettingsPage.xaml")]
    [InlineData("Dialogs/BatchMetadataDialog.xaml")]
    [InlineData("Dialogs/LibraryBatchEditDialog.xaml")]
    [InlineData("Dialogs/SoftwareImportDialog.xaml")]
    public void Static_automation_ids_are_unique_within_a_xaml_file(string file)
    {
        string[] ids = [.. LoadProductXaml(file)
            .Descendants()
            .Select(element => element.Attribute("AutomationProperties.AutomationId")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value) && !value!.StartsWith('{'))
            .Select(value => value!)];

        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Current_static_inventory_is_fully_classified_and_typed()
    {
        using JsonDocument manifest = JsonDocument.Parse(
            File.ReadAllText(FindFile(ManifestPath)));
        using JsonDocument coverage = JsonDocument.Parse(
            File.ReadAllText(FindFile(CurrentCoveragePath)));
        JsonElement coverageRoot = coverage.RootElement;
        string[] coverageFiles = [.. coverageRoot
            .GetProperty("managedXamlFiles")
            .EnumerateArray()
            .Select(item => item.GetString()!)];
        Assert.Equal(ManifestFiles, coverageFiles);

        var contractedIds = new HashSet<string>(
            manifest.RootElement
                .GetProperty("entries")
                .EnumerateArray()
                .Select(entry => entry
                    .GetProperty("automationId")
                    .GetString()!),
            StringComparer.Ordinal);
        var supplemental = coverageRoot
            .GetProperty("uncontractedStaticIds")
            .EnumerateArray()
            .ToDictionary(
                row => StaticInventoryKey(
                    row.GetProperty("file").GetString()!,
                    row.GetProperty("automationId").GetString()!),
                row => row,
                StringComparer.Ordinal);
        var unconsumed = new HashSet<string>(
            supplemental.Keys,
            StringComparer.Ordinal);
        var allIds = new HashSet<string>(StringComparer.Ordinal);
        int currentStaticCount = 0;

        foreach (string file in ManifestFiles)
        {
            foreach ((string id, string controlType) in
                StaticControlRows(LoadProductXaml(file)))
            {
                currentStaticCount++;
                Assert.True(
                    allIds.Add(id),
                    "Duplicate static AutomationId in current inventory: "
                        + id);
                if (contractedIds.Contains(id))
                {
                    continue;
                }

                string key = StaticInventoryKey(file, id);
                Assert.True(
                    supplemental.TryGetValue(
                        key,
                        out JsonElement row),
                    "Static AutomationId is neither in the historical manifest nor current supplemental inventory: "
                        + key);
                Assert.Equal(
                    controlType,
                    row.GetProperty("controlType").GetString());
                Assert.True(
                    unconsumed.Remove(key),
                    "Supplemental static AutomationId was consumed twice: "
                        + key);
            }
        }

        Assert.Empty(unconsumed);
        Assert.Equal(
            coverageRoot.GetProperty(
                "currentStaticIdCount").GetInt32(),
            currentStaticCount);
        Assert.Equal(
            coverageRoot.GetProperty(
                "uncontractedStaticIdCount").GetInt32(),
            supplemental.Count);
        Assert.Equal(
            manifest.RootElement.GetProperty(
                "entries").GetArrayLength(),
            coverageRoot.GetProperty(
                "historicalManifestEntryCount").GetInt32());
        Assert.Equal(
            coverageRoot.GetProperty(
                "dynamicNameCount").GetInt32(),
            coverageRoot.GetProperty(
                "dynamicNameContracts").GetArrayLength());
        Assert.Equal(
            coverageRoot.GetProperty(
                "dynamicAttributeCount").GetInt32(),
            coverageRoot.GetProperty(
                "dynamicNameCount").GetInt32()
                + coverageRoot.GetProperty(
                    "xUidResourceBackedDynamicCount").GetInt32());
    }

    [Fact]
    public void Current_static_inventory_rejects_duplicate_and_unclassified_ids()
    {
        XDocument duplicate = XDocument.Parse(
            """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <DataTemplate>
                <Button AutomationProperties.AutomationId="DuplicateId" />
              </DataTemplate>
              <Button AutomationProperties.AutomationId="DuplicateId" />
            </Grid>
            """);
        Assert.Throws<InvalidOperationException>(
            () => StaticControlRows(duplicate));

        XDocument template = XDocument.Parse(
            """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <DataTemplate>
                <Button AutomationProperties.AutomationId="TemplateChild" />
              </DataTemplate>
            </Grid>
            """);
        Assert.Contains(
            StaticControlRows(template),
            row => row.AutomationId == "TemplateChild");

        var contracted = new HashSet<string>(
            ["Known"],
            StringComparer.Ordinal);
        var supplemental = new HashSet<string>(
            ["Supplemental"],
            StringComparer.Ordinal);
        Assert.Equal(
            ["Unexpected"],
            UnclassifiedStaticIds(
                ["Known", "Supplemental", "Unexpected"],
                contracted,
                supplemental));
    }

    [Theory]
    [InlineData("InboxPage.xaml", "InboxAuthorInput", "InboxSeriesInput", "InboxTagInput")]
    [InlineData("LibraryPage.xaml", "LibraryAuthorInput", "LibrarySeriesInput", "LibraryTagInput")]
    public void Taxonomy_picker_use_sites_supply_distinct_input_and_term_ids(
        string file,
        string authorId,
        string seriesId,
        string tagId)
    {
        XDocument page = LoadProductXaml(file);
        XElement[] pickers = [.. page.Descendants()
            .Where(element => element.Name.LocalName == "TaxonomyPickerControl")];

        Assert.Equal(3, pickers.Length);
        string[] expected = [authorId, seriesId, tagId];
        for (int index = 0; index < pickers.Length; index++)
        {
            Assert.Equal(expected[index], Required(pickers[index], "InputAutomationId"));
            Assert.Matches("[\u4e00-\u9fff]", Required(pickers[index], "InputAutomationName"));
            Assert.False(string.IsNullOrWhiteSpace(
                Required(pickers[index], "SelectedTermsAutomationId")));
            Assert.Matches("[\u4e00-\u9fff]", Required(pickers[index], "SelectedTermsAutomationName"));
        }
    }

    [Fact]
    public void Taxonomy_picker_ids_are_unique_across_pages_and_dialogs()
    {
        string[] files =
        [
            "InboxPage.xaml",
            "LibraryPage.xaml",
            "TaxonomyPage.xaml",
            "Dialogs/BatchMetadataDialog.xaml",
            "Dialogs/LibraryBatchEditDialog.xaml",
        ];
        string[] ids = [.. files
            .SelectMany(file => LoadProductXaml(file).Descendants()
                .Where(element => element.Name.LocalName == "TaxonomyPickerControl")
                .SelectMany(element => new[]
                {
                    element.Attribute("InputAutomationId")?.Value,
                    element.Attribute("SelectedTermsAutomationId")?.Value,
                }))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)];

        Assert.NotEmpty(ids);
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Taxonomy_picker_inner_controls_expose_the_parent_supplied_ids()
    {
        XDocument picker = LoadProductXaml("Controls/TaxonomyPickerControl.xaml");
        XElement input = picker.Descendants()
            .Single(element => element.Name.LocalName == "AutoSuggestBox");
        XElement terms = picker.Descendants()
            .Single(element => element.Name.LocalName == "ItemsControl");

        Assert.Equal("{x:Bind InputAutomationId, Mode=OneWay}",
            input.Attribute("AutomationProperties.AutomationId")?.Value);
        Assert.Equal("{x:Bind InputAutomationName, Mode=OneWay}",
            input.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("{x:Bind SelectedTermsAutomationId, Mode=OneWay}",
            terms.Attribute("AutomationProperties.AutomationId")?.Value);
        Assert.Equal("{x:Bind SelectedTermsAutomationName, Mode=OneWay}",
            terms.Attribute("AutomationProperties.Name")?.Value);
    }

    [Fact]
    public void Taxonomy_picker_icon_only_remove_action_has_an_explicit_name()
    {
        XDocument picker = LoadProductXaml("Controls/TaxonomyPickerControl.xaml");
        XElement[] iconButtons = [.. picker.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Where(element => (element.Attribute("FontFamily")?.Value ?? string.Empty)
                .Contains("Segoe Fluent Icons", StringComparison.Ordinal))];

        Assert.NotEmpty(iconButtons);
        Assert.All(iconButtons, button =>
            Assert.Matches("[\u4e00-\u9fff]", AutomationName(button)));
    }

    [Theory]
    [InlineData("InboxPage.xaml")]
    [InlineData("LibraryPage.xaml")]
    public void Media_row_binds_its_deterministic_accessible_name(string file)
    {
        XElement row = LoadProductXaml(file).Descendants().Single(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value
                == "{x:Bind AutomationId}");

        Assert.Equal("{x:Bind AccessibleName, Mode=OneWay}",
            row.Attribute("AutomationProperties.Name")?.Value);
    }

    /// <summary>
    /// The real-window startup gate reads its scopes, its probe targets and its three client
    /// sizes from this manifest, so the manifest must agree with the production layout policy
    /// the gate compares it against. Drift here would let the gate prove the wrong layout.
    /// </summary>
    [Fact]
    public void Startup_scopes_and_layout_policy_agree_with_the_production_policy()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement root = manifest.RootElement;

        string[] entryIds = [.. root.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("automationId").GetString()!)];
        string[] allScopes = [.. root.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("scope").GetString()!)
            .Distinct(StringComparer.Ordinal)];

        string[] startupScopes = [.. root.GetProperty("startupScopes").EnumerateArray()
            .Select(scope => scope.GetString()!)];
        Assert.Equal(["window", "shell", "pages_inboxpage", "page_host:inbox"], startupScopes);
        Assert.All(startupScopes, scope => Assert.Contains(scope, allScopes));
        // Dialog scopes are not reachable at startup, so the gate must not require them there.
        Assert.All(startupScopes, scope =>
            Assert.DoesNotContain("dialog", scope, StringComparison.Ordinal));

        // Exactly one entry owns the window scope: the gate waits for the window by that id.
        Assert.Single(root.GetProperty("entries").EnumerateArray(),
            entry => entry.GetProperty("scope").GetString() == "window");

        JsonElement probe = root.GetProperty("layoutProbe");
        string[] probeTargets =
        [
            "navigationItemAutomationId",
            "inlineInspectorAutomationId",
            "inspectorOpenButtonAutomationId",
        ];
        foreach (string target in probeTargets)
        {
            Assert.Contains(probe.GetProperty(target).GetString(), entryIds);
        }

        Assert.True(probe.GetProperty("pixelTolerance").GetInt32() > 0);

        (int Width, int Height, int NavigationWidth, bool Inline)[] expected =
        [
            (1024, 720, 48, false),
            (1280, 800, 176, true),
            (1600, 900, 176, true),
        ];
        (int Width, int Height, int NavigationWidth, bool Inline)[] actual = [.. root
            .GetProperty("layoutViewports").EnumerateArray()
            .Select(viewport => (
                viewport.GetProperty("widthDip").GetInt32(),
                viewport.GetProperty("heightDip").GetInt32(),
                viewport.GetProperty("navigationPaneWidthDip").GetInt32(),
                viewport.GetProperty("inlineInspector").GetBoolean()))];
        Assert.Equal(expected, actual);

        foreach ((int width, _, int navigationWidth, bool inline) in expected)
        {
            WorkspaceLayoutMode mode = WorkspaceLayoutPolicy.GetMode(width);
            Assert.Equal(mode == WorkspaceLayoutMode.Wide, inline);
            Assert.Equal(mode == WorkspaceLayoutMode.Wide ? 176 : 48, navigationWidth);
        }
    }

    /// <summary>
    /// A dynamic media row is only reachable in the phase that materialises it, and the gate may
    /// only seed from a repository fixture it can verify byte for byte. This locks both: the row
    /// phases, the preparation controls the gate drives, and the manifest's description of the
    /// real fixture bytes. A drift here would make the gate require a row the phase cannot have
    /// produced, or copy an asset it never verified.
    /// </summary>
    [Fact]
    public void Dynamic_rows_declare_their_phase_and_the_fixture_matches_the_repository_asset()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement root = manifest.RootElement;

        string[] entryIds = [.. root.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("automationId").GetString()!)];
        string[] knownPhases = ["startup", "inbox-seeded", "post-ingest"];

        JsonElement rows = root.GetProperty("dynamicRows");
        Assert.Equal(2, rows.GetArrayLength());
        string[] rowPhases = [.. rows.EnumerateArray()
            .Select(row => row.GetProperty("phase").GetString()!)];
        Assert.All(rowPhases, phase => Assert.Contains(phase, knownPhases));

        // A brand-new owned root has no media rows at all, so nothing the startup phase requires
        // may depend on a row; the library row only exists after a real ingest.
        Assert.Equal("inbox-seeded", rowPhases[0]);
        Assert.Equal("post-ingest", rowPhases[1]);

        JsonElement preparation = root.GetProperty("sessionPreparation");
        string materializedPhase = preparation.GetProperty("materializedRowPhase").GetString()!;
        Assert.Contains(materializedPhase, knownPhases);
        Assert.NotEqual("startup", materializedPhase);
        Assert.Equal(rowPhases[0], materializedPhase);

        foreach (string key in new[]
        {
            "settingsNavigationAutomationId",
            "inboxNavigationAutomationId",
            "saveFolderSettingsAutomationId",
            "scanTriggerAutomationId",
        })
        {
            // The gate drives preparation only through declared native controls.
            Assert.Contains(preparation.GetProperty(key).GetString(), entryIds);
        }

        JsonElement folderInputs = preparation.GetProperty("folderInputs");
        Assert.Equal(["inbox", "library", "work"], folderInputs.EnumerateArray()
            .Select(input => input.GetProperty("key").GetString()!).ToArray());
        Assert.All(folderInputs.EnumerateArray(), input =>
        {
            Assert.Contains(input.GetProperty("automationId").GetString(), entryIds);
            Assert.False(string.IsNullOrWhiteSpace(
                input.GetProperty("relativeDirectory").GetString()));
        });

        JsonElement assets = root.GetProperty("fixtureAssets");
        string[] seededNames = [.. assets.EnumerateArray()
            .Select(asset => asset.GetProperty("fixedFilename").GetString()!)];
        string[] materializedNames = [.. rows.EnumerateArray()
            .Where(row => row.GetProperty("phase").GetString() == materializedPhase)
            .Select(row => row.GetProperty("fixedFilename").GetString()!)];
        Assert.NotEmpty(materializedNames);
        Assert.All(materializedNames, name => Assert.Contains(name, seededNames));
        string[] seedFilenames = [.. preparation.GetProperty("seedFilenames").EnumerateArray()
            .Select(name => name.GetString()!)];
        Assert.Equal(["paired.mp4", "paired.m4a"], seedFilenames);
        Assert.All(seedFilenames, name => Assert.Contains(name, seededNames));
        Assert.All(materializedNames, name => Assert.Contains(name, seedFilenames));
        // The image fixture is declared for the main-chain intake step, which copies it into the
        // owned inbox only after the video is ingested; the startup gate must not seed it.
        JsonElement photo = assets.EnumerateArray().Single(asset =>
            asset.GetProperty("fixedFilename").GetString() == "photo.jpg");
        Assert.Equal("apps/media-api/tests/fixtures/media/photo.jpg",
            photo.GetProperty("repositoryPath").GetString());
        Assert.Equal(693, photo.GetProperty("sizeBytes").GetInt64());
        Assert.Equal("7D1BD6791F1D40FFAFE6C7704FB2E71B6FBF6CBD26B71F9A45E62460D61312A6",
            photo.GetProperty("sha256").GetString());
        Assert.Equal("inbox", photo.GetProperty("seedDirectory").GetString());
        Assert.DoesNotContain("photo.jpg", seedFilenames);
        // The live accessible name appends a status suffix that changes as the item progresses
        // (measured 等待文件稳定, then 待入库), so the manifest fixes only the stable prefix and the
        // gate addresses the row by its fixed file name.
        string fixedName = rows[0].GetProperty("fixedAccessibleName").GetString()!;
        Assert.Equal("待入库文件 paired.mp4", fixedName);
        Assert.Contains("paired.mp4", fixedName);
        Assert.Equal("ListItem", rows[0].GetProperty("nativeControlType").GetString());
        Assert.Equal("accessible_name_prefix", rows[0].GetProperty("selector").GetString());
        Assert.True(rows[0].GetProperty("stateSuffixVaries").GetBoolean());
        Assert.True(rows[0].GetProperty("forbidGuidSelectors").GetBoolean());
        Assert.Equal("SettingsStatusMessage",
            preparation.GetProperty("savedStatusAutomationId").GetString());
        Assert.Equal("设置已保存。",
            preparation.GetProperty("savedStatusText").GetString());

        string[] seedKeys = [.. folderInputs.EnumerateArray()
            .Select(input => input.GetProperty("key").GetString()!)];
        Assert.NotEmpty(assets.EnumerateArray());
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            Assert.Contains(asset.GetProperty("seedDirectory").GetString(), seedKeys);
            byte[] bytes = File.ReadAllBytes(FindFile(asset.GetProperty("repositoryPath").GetString()!));
            Assert.Equal(asset.GetProperty("sizeBytes").GetInt64(), bytes.LongLength);
            Assert.Equal(asset.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(bytes)));
        }
    }

    /// <summary>
    /// A normal user must be able to type or paste the three work directories, and the typed text
    /// has to reach the view model before Save runs. The stable id, the Chinese name, the
    /// change-propagation mode and the existing folder picker all stay exactly as they are, because
    /// the acceptance gate addresses these controls by id and name and the picker remains the
    /// second entry method.
    /// </summary>
    [Theory]
    [InlineData("InboxFolderPath", "待入库文件夹路径", "InboxDirectory", "ChooseInboxCommand",
        "PickInboxFolder", "选择待入库文件夹")]
    [InlineData("LibraryFolderPath", "正式文件库路径", "LibraryDirectory", "ChooseLibraryCommand",
        "PickLibraryFolder", "选择正式文件库文件夹")]
    [InlineData("WorkFolderPath", "工作文件夹路径", "WorkDirectory", "ChooseWorkCommand",
        "PickWorkFolder", "选择工作文件夹")]
    public void Directory_paths_accept_typing_and_keep_their_folder_pickers(
        string inputId,
        string inputName,
        string property,
        string command,
        string pickerId,
        string pickerName)
    {
        XDocument page = LoadProductXaml("Pages/SettingsPage.xaml");

        XElement input = Assert.Single(page.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == inputId);
        Assert.Equal("TextBox", input.Name.LocalName);
        Assert.Equal(inputName, input.Attribute("AutomationProperties.Name")?.Value);
        Assert.NotEqual("True", input.Attribute("IsReadOnly")?.Value);
        Assert.Equal(
            "{x:Bind ViewModel." + property + ", Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            input.Attribute("Text")?.Value);
        Assert.Contains("输入", input.Attribute("PlaceholderText")?.Value ?? string.Empty,
            StringComparison.Ordinal);

        XElement picker = Assert.Single(page.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == pickerId);
        Assert.Equal("Button", picker.Name.LocalName);
        Assert.Equal(pickerName, picker.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal("{x:Bind ViewModel." + command + "}", picker.Attribute("Command")?.Value);
    }

    /// <summary>
    /// The settings form explains both entry methods, and persistence keeps going through the view
    /// model's Save command: no code-behind shortcut may write the settings itself.
    /// </summary>
    [Fact]
    public void Directory_settings_explain_both_entry_methods_and_save_through_the_view_model()
    {
        XDocument page = LoadProductXaml("Pages/SettingsPage.xaml");
        string[] hints = [.. page.Descendants()
            .Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => element.Attribute("Text")?.Value ?? string.Empty)];
        Assert.Contains(hints, hint =>
            hint.Contains("输入", StringComparison.Ordinal)
            && hint.Contains("选择", StringComparison.Ordinal));

        XElement save = Assert.Single(page.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == "SaveFolderSettings");
        Assert.Equal("{x:Bind ViewModel.SaveCommand}", save.Attribute("Command")?.Value);

        string codeBehind = File.ReadAllText(
            FindFile(ProductRoot + "/Pages/SettingsPage.xaml.cs"));
        Assert.DoesNotContain("DirectorySettingsService", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveAsync", codeBehind, StringComparison.Ordinal);
    }

    /// <summary>
    /// The gate asserts per phase, so the manifest must declare what each phase must contain.
    /// Every required id has to exist in the full entry list, every required entry has to carry
    /// the native type measured for it, the composite search box must verify Value on its unique
    /// Edit descendant rather than claim it on the outer element, and the layout probe must
    /// observe the pane boundary.
    /// </summary>
    [Fact]
    public void Phase_sets_native_types_and_the_composite_rule_are_locked()
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(FindFile(ManifestPath)));
        JsonElement root = manifest.RootElement;
        var entries = root.GetProperty("entries").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("automationId").GetString()!,
                entry => entry, StringComparer.Ordinal);

        JsonElement phases = root.GetProperty("phaseRequiredIds");
        string[] expectedPhases =
        [
            "startupSettings", "inboxReady", "rowReady", "rowSelected", "drawerOpen", "drawerClosed",
        ];
        Assert.Equal(expectedPhases,
            phases.EnumerateObject().Select(property => property.Name).ToArray());
        foreach (JsonProperty phase in phases.EnumerateObject())
        {
            JsonElement[] required = [.. phase.Value.EnumerateArray()];
            Assert.NotEmpty(required);
            Assert.Equal(required.Length, required.Select(id => id.GetString()!)
                .Distinct(StringComparer.Ordinal).Count());
            foreach (JsonElement id in required)
            {
                string value = id.GetString()!;
                Assert.True(entries.ContainsKey(value), "Unknown phase id: " + value);
                Assert.Equal(JsonValueKind.String,
                    entries[value].GetProperty("nativeControlType").ValueKind);
            }
        }

        // The empty-root phase must not require the inbox page: measured on the published product
        // and recorded here so a regression cannot quietly move page elements into startup.
        Assert.DoesNotContain("InboxGrid", phases.GetProperty("startupSettings")
            .EnumerateArray().Select(id => id.GetString()!));
        Assert.Contains("InboxGrid", phases.GetProperty("rowReady")
            .EnumerateArray().Select(id => id.GetString()!));
        foreach (string phaseName in new[] { "inboxReady", "rowReady", "rowSelected" })
        {
            Assert.DoesNotContain("InboxInspectorOpenButton", phases.GetProperty(phaseName)
                .EnumerateArray().Select(id => id.GetString()!));
        }
        Assert.Contains("InboxInspectorOpenButton", phases.GetProperty("drawerOpen")
            .EnumerateArray().Select(id => id.GetString()!));

        foreach (string id in new[]
        {
            "InboxSearchBox", "InboxAuthorInput", "InboxSeriesInput", "InboxTagInput"
        })
        {
            JsonElement outer = entries[id];
            Assert.Equal("Group", outer.GetProperty("nativeControlType").GetString());
            Assert.Empty(outer.GetProperty("requiredPatterns").EnumerateArray());
            JsonElement descendant = outer.GetProperty("nativeDescendant");
            Assert.Equal("TextBox", descendant.GetProperty("className").GetString());
            Assert.Equal("Edit", descendant.GetProperty("nativeControlType").GetString());
            Assert.Equal(outer.GetProperty("name").GetString(), descendant.GetProperty("name").GetString());
            JsonElement outerNames = outer.GetProperty("nameByLanguage");
            JsonElement descendantNames =
                descendant.GetProperty("nameByLanguage");
            foreach (string language in new[] { "zh-Hans", "en-US" })
            {
                Assert.Equal(
                    outerNames.GetProperty(language).GetString(),
                    descendantNames.GetProperty(language).GetString());
            }
            Assert.Equal(["Value"],
                [.. descendant.GetProperty("requiredPatterns").EnumerateArray()
                    .Select(pattern => pattern.GetString()!)]);
        }

        JsonElement probe = root.GetProperty("layoutProbe");
        string paneId = probe.GetProperty("navigationPaneAutomationId").GetString()!;
        // The pane boundary is a WinUI template id used only as a layout observation target. It is
        // deliberately not a contract entry: no product XAML declares it, and the gate must never
        // use it as a workflow action selector.
        Assert.False(entries.ContainsKey(paneId),
            "The pane observation target must stay observation-only, not a workflow selector.");
        Assert.Equal("SplitViewPane", probe.GetProperty("navigationPaneClassName").GetString());
        Assert.Equal("Navigation", probe.GetProperty("navigationPaneParentAutomationId").GetString());
        // The item width is deliberately not the expectation: the pane, not the item, is measured.
        Assert.NotEqual(probe.GetProperty("navigationItemAutomationId").GetString(), paneId);
    }

    private static IReadOnlyDictionary<string, JsonElement>
        DynamicNameContractIndex(JsonElement coverageRoot)
    {
        return coverageRoot
            .GetProperty("dynamicNameContracts")
            .EnumerateArray()
            .ToDictionary(
                row => DynamicNameKey(
                    row.GetProperty("file").GetString()!,
                    row.GetProperty("automationId").GetString()!),
                row => row,
                StringComparer.Ordinal);
    }

    private static string DynamicNameKey(string file, string id) =>
        file + "\0" + id;

    private static string StaticInventoryKey(string file, string id) =>
        DynamicNameKey(file, id);

    private static void AssertDynamicNameContract(
        JsonElement contract,
        JsonElement manifestEntry,
        string actualName)
    {
        string binding = contract.GetProperty("binding").GetString()!;
        string mode = contract.GetProperty("mode").GetString()!;
        string expectedName = mode == "OneTime"
            ? "{x:Bind " + binding + "}"
            : "{x:Bind " + binding + ", Mode=" + mode + "}";
        Assert.Equal(expectedName, actualName);

        if (manifestEntry.TryGetProperty(
                "dynamicNameBinding",
                out JsonElement manifestBinding))
        {
            Assert.Equal(binding, manifestBinding.GetString());
        }

        string sourcePath =
            ProductRoot + "/" + contract.GetProperty("source").GetString();
        string source = File.ReadAllText(FindFile(sourcePath));
        string propertyName = binding.Split('.')[^1];
        Assert.Contains(propertyName, source, StringComparison.Ordinal);
        Assert.True(
            contract.TryGetProperty(
                "resourceKeys",
                out JsonElement resourceKeys),
            "Every dynamic name needs explicit bilingual resource keys.");
        string[] keys = [.. resourceKeys
            .EnumerateArray()
            .Select(item => item.GetString()!)];
        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            Assert.Contains(
                "UiTextKey." + key,
                source,
                StringComparison.Ordinal);
            Assert.False(
                string.IsNullOrWhiteSpace(
                    ResourceValue("zh-Hans", key)));
            string english = ResourceValue("en-US", key);
            Assert.False(string.IsNullOrWhiteSpace(english));
            Assert.DoesNotContain(english, IsCjk);
        }

        if (contract.TryGetProperty(
                "manifestNameResourceKey",
                out JsonElement manifestResourceKey))
        {
            string key = manifestResourceKey.GetString()!;
            Assert.Contains(key, keys);
            Assert.True(
                manifestEntry.TryGetProperty(
                    "nameByLanguage",
                    out JsonElement names),
                "A manifested dynamic name needs bilingual expected values.");
            Assert.True(
                manifestEntry.TryGetProperty(
                    "dynamicNameResourceKey",
                    out JsonElement entryResourceKey));
            Assert.Equal(
                key,
                entryResourceKey.GetString());
            foreach (string language in new[] { "zh-Hans", "en-US" })
            {
                Assert.Equal(
                    names.GetProperty(language).GetString(),
                    ResourceValue(language, key));
            }
        }
    }

    private static IReadOnlyList<(string AutomationId, string ControlType)>
        StaticControlRows(XDocument page)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<(string AutomationId, string ControlType)>();
        foreach (XElement element in page.Root!.DescendantsAndSelf())
        {
            string?[] ids =
            [
                element.Attribute(
                    "AutomationProperties.AutomationId")?.Value,
                element.Attribute("InputAutomationId")?.Value,
                element.Attribute("SelectedTermsAutomationId")?.Value,
            ];
            foreach (string id in ids
                .Where(id => !string.IsNullOrWhiteSpace(id)
                    && !id!.StartsWith('{'))
                .Select(id => id!))
            {
                if (!seen.Add(id))
                {
                    throw new InvalidOperationException(
                        "Duplicate static AutomationId: " + id);
                }
                rows.Add((id, element.Name.LocalName));
            }
        }

        return rows;
    }

    private static string[] UnclassifiedStaticIds(
        IEnumerable<string> ids,
        IReadOnlySet<string> contracted,
        IReadOnlySet<string> supplemental) =>
        [.. ids
            .Where(id => !contracted.Contains(id)
                && !supplemental.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)];

    /// <summary>
    /// Resolves the effective control behind an automation id and the accessible name that
    /// belongs to it. A taxonomy picker input id lives on the use site and its accessible
    /// name belongs to that site, while the native control stays the picker's inner one.
    /// </summary>
    private static (XElement Element, string Name) ResolveControl(
        string file,
        string id,
        string language = "zh-Hans")
    {
        XDocument page = LoadProductXaml(file);
        XElement? direct = page.Root!.DescendantsAndSelf().FirstOrDefault(element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == id);
        if (direct is not null)
        {
            return (direct, AutomationName(direct, language));
        }

        XDocument picker = LoadProductXaml("Controls/TaxonomyPickerControl.xaml");
        XElement? site = page.Descendants().FirstOrDefault(element =>
            element.Name.LocalName == "TaxonomyPickerControl"
            && (element.Attribute("InputAutomationId")?.Value == id
                || element.Attribute("SelectedTermsAutomationId")?.Value == id));
        if (site is null)
        {
            Assert.Fail("No control defines AutomationId '" + id + "' in " + file + ".");
        }

        bool input = site.Attribute("InputAutomationId")?.Value == id;
        XElement effective = picker.Descendants().Single(element => element.Name.LocalName
            == (input ? "AutoSuggestBox" : "ItemsControl"));
        string attribute = input
            ? "InputAutomationName"
            : "SelectedTermsAutomationName";
        return (
            effective,
            UseSiteAutomationName(site, attribute, language));
    }

    private static string Required(XElement element, string attribute) =>
        element.Attribute(attribute)?.Value
        ?? throw new Xunit.Sdk.XunitException(
            "The taxonomy picker use site is missing " + attribute + ".");

    private static string UseSiteAutomationName(
        XElement element,
        string attribute,
        string language)
    {
        string? uid = element.Attribute(XName.Get(
            "Uid",
            "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
        if (!string.IsNullOrWhiteSpace(uid))
        {
            XDocument resources = XDocument.Load(FindFile(
                Path.Combine(
                    ProductRoot,
                    "Strings",
                    language,
                    "Resources.resw")));
            string? localized = resources.Root?
                .Elements("data")
                .FirstOrDefault(item =>
                    item.Attribute("name")?.Value == uid + "." + attribute)
                ?.Element("value")?.Value;
            if (!string.IsNullOrWhiteSpace(localized))
            {
                return localized;
            }
        }

        return language == "zh-Hans"
            ? Required(element, attribute)
            : string.Empty;
    }

    private static string AutomationName(
        XElement element,
        string language = "zh-Hans")
    {
        string? localized = AutomationNameResource(element, language);
        if (!string.IsNullOrWhiteSpace(localized))
        {
            return localized;
        }

        string? direct =
            element.Attribute("AutomationProperties.Name")?.Value;
        if (!string.IsNullOrWhiteSpace(direct)
            && (language == "zh-Hans"
                || direct.StartsWith("{x:Bind ", StringComparison.Ordinal)))
        {
            return direct;
        }

        return string.Empty;
    }

    private static string? AutomationNameResource(
        XElement element,
        string language)
    {
        string? uid = element.Attribute(XName.Get(
            "Uid",
            "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
        if (string.IsNullOrWhiteSpace(uid))
        {
            return string.Empty;
        }

        string resourcesPath = FindFile(
            Path.Combine(
                ProductRoot,
                "Strings",
                language,
                "Resources.resw"));
        XDocument resources = XDocument.Load(resourcesPath);
        return resources.Root?
            .Elements("data")
            .FirstOrDefault(item =>
                item.Attribute("name")?.Value
                    == uid
                    + ".[using:Microsoft.UI.Xaml.Automation]"
                    + "AutomationProperties.Name")?
            .Element("value")?.Value;
    }

    private static XDocument LoadProductXaml(string file)
    {
        string relative = file.Replace('/', Path.DirectorySeparatorChar);
        string[] candidates = relative.Contains(Path.DirectorySeparatorChar)
            ? [relative]
            :
            [
                Path.Combine("Pages", relative),
                Path.Combine("Controls", relative),
                Path.Combine("Dialogs", relative),
                relative,
            ];
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            foreach (string candidate in candidates)
            {
                string path = Path.Combine(current.FullName, ProductRoot, candidate);
                if (File.Exists(path))
                {
                    return XDocument.Load(path);
                }
            }

            current = current.Parent;
        }

        throw new FileNotFoundException("Product XAML is missing: " + file);
    }

    private static string FindFile(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return candidate;
            current = current.Parent;
        }

        throw new FileNotFoundException("UIA contract is missing: " + relativePath);
    }

    private static string ResourceValue(string language, string key)
    {
        Dictionary<string, string> values = ResourceValues(language);
        if (!values.TryGetValue(key, out string? value))
        {
            throw new Xunit.Sdk.XunitException(
                "Missing resource '" + key + "' in " + language + ".");
        }

        return value!;
    }

    private static Dictionary<string, string> ResourceValues(string language)
    {
        XDocument resources = XDocument.Load(FindFile(
            Path.Combine(
                ProductRoot,
                "Strings",
                language,
                "Resources.resw")));
        return resources.Root!
            .Elements("data")
            .Where(item => item.Attribute("name")?.Value is not null)
            .ToDictionary(
                item => item.Attribute("name")!.Value,
                item => item.Element("value")?.Value ?? string.Empty,
                StringComparer.Ordinal);
    }

    private static bool IsCjk(char value) =>
        value is >= '\u4e00' and <= '\u9fff';
}
