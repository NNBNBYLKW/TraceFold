using System.Xml.Linq;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class AudioInspectorStructureTests
{
    private static readonly XNamespace XamlNamespace =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    private const string LibraryPagePath =
        "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/LibraryPage.xaml";

    private static readonly (
        string AutomationId,
        string Binding,
        string Uid,
        string FallbackLabel)[] Fields =
    [
        (
            "LibraryAudioTitle",
            "{x:Bind ViewModel.Audio.SelectedSongTitle, Mode=OneWay}",
            "LibraryPageAudioTitleValue",
            "歌曲标题"),
        (
            "LibraryAudioAlbumArtist",
            "{x:Bind ViewModel.Audio.SelectedAlbumArtist, Mode=OneWay}",
            "LibraryPageAudioAlbumArtistValue",
            "专辑艺术家"),
        (
            "LibraryAudioTrackNumber",
            "{x:Bind ViewModel.Audio.SelectedTrackNumber, Mode=OneWay}",
            "LibraryPageAudioTrackNumberValue",
            "曲序"),
        (
            "LibraryAudioDiscNumber",
            "{x:Bind ViewModel.Audio.SelectedDiscNumber, Mode=OneWay}",
            "LibraryPageAudioDiscNumberValue",
            "碟号"),
        (
            "LibraryAudioYear",
            "{x:Bind ViewModel.Audio.SelectedYear, Mode=OneWay}",
            "LibraryPageAudioYearValue",
            "年份")
    ];

    [Fact]
    public void Audio_inspector_exposes_five_unique_read_only_tag_rows()
    {
        XDocument page = XDocument.Load(FindRepositoryFile(LibraryPagePath));
        XElement inspector = Assert.Single(
            page.Descendants(),
            element => AutomationId(element) == "LibraryAudioInspector");

        foreach ((
                     string automationId,
                     string binding,
                     string uid,
                     string fallbackLabel) in Fields)
        {
            XElement value = Assert.Single(
                inspector.Descendants(),
                element => AutomationId(element) == automationId);
            Assert.Equal("TextBlock", value.Name.LocalName);
            Assert.Equal(binding, value.Attribute("Text")?.Value);
            Assert.Equal(
                uid,
                value.Attribute(XamlNamespace + "Uid")?.Value);
            Assert.Equal(
                "CharacterEllipsis",
                value.Attribute("TextTrimming")?.Value);

            string labelUid = uid.Replace(
                "Value",
                "Label",
                StringComparison.Ordinal);
            XElement label = Assert.Single(
                inspector.Descendants(),
                element =>
                    element.Attribute(XamlNamespace + "Uid")?.Value
                    == labelUid);
            Assert.Equal(fallbackLabel, label.Attribute("Text")?.Value);
        }

        string[] ids =
        [
            .. inspector.Descendants()
                .Select(AutomationId)
                .Where(value => value is not null)
                .Select(value => value!)
        ];
        Assert.Equal(
            5 + Fields.Length,
            ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("LibraryAppendSelectedAudio", ids);
        Assert.Contains("LibraryAppendSelectedAlbum", ids);
        Assert.Contains("LibraryPlaySelectedAlbum", ids);
        Assert.Contains("LibraryPlayNextSelectedAudio", ids);
    }

    [Theory]
    [InlineData("zh-Hans", "歌曲标题", "专辑艺术家", "曲序", "碟号", "年份", "未知")]
    [InlineData("en-US", "Song title", "Album artist", "Track", "Disc", "Year", "Unknown")]
    public void Audio_inspector_tags_use_bound_localized_labels_and_unknown_values(
        string culture,
        string songTitle,
        string albumArtist,
        string track,
        string disc,
        string year,
        string unknown)
    {
        XDocument resources = XDocument.Load(FindRepositoryFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Strings/"
            + culture
            + "/Resources.resw"));
        var values = resources.Root!
            .Elements("data")
            .ToDictionary(
                element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value,
                StringComparer.Ordinal);

        Assert.Equal(
            songTitle,
            values["LibraryPageAudioTitleLabel.Text"]);
        Assert.Equal(
            songTitle,
            values[
                "LibraryPageAudioTitleValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        Assert.Equal(
            albumArtist,
            values["LibraryPageAudioAlbumArtistLabel.Text"]);
        Assert.Equal(
            albumArtist,
            values[
                "LibraryPageAudioAlbumArtistValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        Assert.Equal(
            track,
            values["LibraryPageAudioTrackNumberLabel.Text"]);
        Assert.Equal(
            track,
            values[
                "LibraryPageAudioTrackNumberValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        Assert.Equal(
            disc,
            values["LibraryPageAudioDiscNumberLabel.Text"]);
        Assert.Equal(
            disc,
            values[
                "LibraryPageAudioDiscNumberValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        Assert.Equal(
            year,
            values["LibraryPageAudioYearLabel.Text"]);
        Assert.Equal(
            year,
            values[
                "LibraryPageAudioYearValue.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        Assert.Equal(unknown, values["AudioMetadataUnknown"]);
    }

    private static string? AutomationId(XElement element) =>
        element.Attribute("AutomationProperties.AutomationId")?.Value;

    private static string FindRepositoryFile(string relativePath)
    {
        DirectoryInfo? current =
            new(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            string candidate = Path.Combine(
                current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            "Repository file was not found.",
            relativePath);
    }
}
