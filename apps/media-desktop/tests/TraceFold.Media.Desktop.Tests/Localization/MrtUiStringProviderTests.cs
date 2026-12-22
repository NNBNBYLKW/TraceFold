using System.Reflection;
using System.Text;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Localization;

public sealed class MrtUiStringProviderTests
{
    [Theory]
    [InlineData(
        "DiagnosticsItemTitle.database.sqlite",
        "DiagnosticsItemTitle/database/sqlite")]
    [InlineData(
        "DiagnosticsError.diagnostics.database.timeout.Conclusion",
        "DiagnosticsError/diagnostics/database/timeout/Conclusion")]
    [InlineData(
        "SettingsSaved",
        "SettingsSaved")]
    [InlineData(
        "InboxAuthorPicker.[using:Microsoft.UI.Xaml.Automation]"
        + "AutomationProperties.Name",
        "InboxAuthorPicker/[using:Microsoft.UI.Xaml.Automation]"
        + "AutomationProperties/Name")]
    public void Logical_resource_keys_use_mrt_path_separators(
        string key,
        string expected)
    {
        Assert.Equal(expected, MrtUiStringProvider.ToResourceLookupPath(key));
    }

    [Fact]
    public void Programmatic_keys_have_bilingual_resources_and_a_format_compatible_fallback()
    {
        var english = UiStringTestData.FromResources("en-US");
        var chinese = UiStringTestData.FromResources("zh-Hans");
        string[] keys = typeof(UiTextKey).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(keys);

        List<string> missing = [];
        foreach (string key in keys)
        {
            string resourceKey = ResourceName(key);
            string en = english.Get(resourceKey);
            string zh = chinese.Get(resourceKey);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            int required = CompositeFormat.Parse(en).MinimumArgumentCount;
            Assert.True(CompositeFormat.Parse(zh).MinimumArgumentCount == required, key);
            try
            {
                string fallback = UiStringFallback.Get(key);
                Assert.False(string.IsNullOrWhiteSpace(fallback), key);
                Assert.True(CompositeFormat.Parse(fallback).MinimumArgumentCount == required, key);
            }
            catch (KeyNotFoundException)
            {
                missing.Add(key);
            }
        }

        Assert.True(missing.Count == 0, $"Missing {missing.Count} fallbacks: {string.Join(", ", missing)}");
        Assert.Throws<KeyNotFoundException>(() => UiStringFallback.Get("UnknownUiTextKey.Test"));
    }

    [Fact]
    public void Action_feedback_keeps_the_same_meaning_without_mrt()
    {
        var english = UiStringTestData.FromResources("en-US");
        var chinese = UiStringTestData.FromResources("zh-Hans");
        foreach (string key in new[]
        {
            UiTextKey.DataProtectionHeading,
            UiTextKey.DataProtectionCancelRestoreReview,
            UiTextKey.DataProtectionCancellingRestoreReview,
            UiTextKey.DataProtectionRestoreReviewCancelled,
            UiTextKey.DataProtectionReviewOriginalsSummaryFormat,
            UiTextKey.DataProtectionApplyRestore,
            UiTextKey.SearchHostChanged,
            UiTextKey.SoftwareImportReviewReplacementFormat,
            UiTextKey.ActivitySoftwareImportsStateUnconfirmed,
            UiTextKey.LibrarySoftwareLaunchReviewConfirmedFormat,
            UiTextKey.ComicReaderBookmarkPositionRestoreFailed,
            UiTextKey.EBookReaderReadingSettingsSaveFailedFormat,
            UiTextKey.StorageUsageDeltaFormat,
            UiTextKey.AudioAppendAddedFormat,
            UiTextKey.AudioAppendAlreadyQueued
        })
        {
            Assert.Equal(english.Get(key), UiStringFallback.Get(key));
        }

        Assert.Equal("已将 片段 B 追加到当前队列。",
            string.Format(chinese.Get(UiTextKey.AudioAppendAddedFormat), "片段 B"));
        Assert.Equal("所选音轨已在当前队列中。", chinese.Get(UiTextKey.AudioAppendAlreadyQueued));
    }

    // Library labels below are consumed as x:Uid properties. A second scalar
    // with the same name as the property subtree would make the PRI invalid.
    private static string ResourceName(string key)
    {
        const string name = ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name";
        return key switch
        {
            UiTextKey.LibraryMetadataOnlyReadOnly
                or UiTextKey.LibraryStoredSha256Description
                or UiTextKey.LibrarySavedViewsNameFilterEmpty
                or UiTextKey.LibrarySavedViewsInapplicableEmpty
                or UiTextKey.LibrarySavedViewsPreviewHeading => key + ".Text",
            UiTextKey.LibraryRestoreSelected
                or UiTextKey.LibrarySavedViewsClearNameFilter
                or UiTextKey.LibrarySavedViewsOnlyInapplicable => key + ".Content",
            UiTextKey.LibrarySavedViewsVisibleCount
                or UiTextKey.LibrarySavedViewsInapplicableCount => key + name,
            UiTextKey.LibraryStoredSha256Heading => "LibraryStoredSha256Expander.Header",
            UiTextKey.LibraryStoredSha256ValueAutomationName => "LibraryStoredSha256Value" + name,
            UiTextKey.LibrarySavedViewsPreviewValueAutomationName => "LibrarySavedViewsPreviewValue" + name,
            _ => key
        };
    }

    [Fact]
    public void Logical_resource_key_rejects_empty_values()
    {
        Assert.Throws<ArgumentException>(() =>
            MrtUiStringProvider.ToResourceLookupPath(string.Empty));
        Assert.Throws<ArgumentException>(() =>
            MrtUiStringProvider.ToResourceLookupPath(" "));
    }
}
