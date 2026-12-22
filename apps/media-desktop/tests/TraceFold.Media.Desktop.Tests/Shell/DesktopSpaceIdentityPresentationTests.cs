using System.Xml.Linq;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Shell;

public sealed class DesktopSpaceIdentityPresentationTests
{
    [Fact]
    public void Same_names_remain_distinct_by_visible_and_accessible_space_ids()
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("en-US");
        SpaceId firstId = SpaceId.Parse(
            "11111111-2222-4333-8444-555555555555");
        SpaceId secondId = SpaceId.Parse(
            "11111111-2222-4333-8444-66666666ffff");
        var first = new DesktopSpaceIdentityPresentation(
            new DesktopSpaceIdentity(
                Context(firstId, @"C:\spaces\first", "Duplicate")),
            strings);
        var second = new DesktopSpaceIdentityPresentation(
            new DesktopSpaceIdentity(
                Context(secondId, @"C:\spaces\second", "Duplicate")),
            strings);

        Assert.Equal(first.DisplayName, second.DisplayName);
        Assert.True(first.MatchesSpace(firstId));
        Assert.False(first.MatchesSpace(secondId));
        Assert.False(first.MatchesSpace(default));
        Assert.NotEqual(first.ShortSpaceId, second.ShortSpaceId);
        Assert.NotEqual(first.SpaceIdLabel, second.SpaceIdLabel);
        Assert.NotEqual(first.WindowTitle, second.WindowTitle);
        Assert.Contains(
            firstId.ToString(),
            first.AccessibleName,
            StringComparison.Ordinal);
        Assert.Contains(
            secondId.ToString(),
            second.IdAccessibleName,
            StringComparison.Ordinal);
        Assert.Equal(firstId.ToString(), first.FullSpaceId);
        Assert.Equal(secondId.ToString(), second.FullSpaceId);
    }

    [Fact]
    public void Legacy_workspace_is_reported_as_unassigned_not_managed()
    {
        var presentation = new DesktopSpaceIdentityPresentation(
            new DesktopSpaceIdentity(ManagedContext: null),
            UiStringTestData.FromResources("zh-Hans"));

        Assert.False(presentation.IsManaged);
        Assert.True(presentation.MatchesSpace(default));
        Assert.Equal("旧版工作区", presentation.DisplayName);
        Assert.Equal("未分配", presentation.FullSpaceId);
        Assert.Equal("未分配", presentation.SpaceIdLabel);
        Assert.Equal(
            "TraceFold 媒体库 · 未分配 · 旧版工作区",
            presentation.WindowTitle);
        Assert.Contains(
            "未分配",
            presentation.AccessibleName,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Long_common_prefixes_keep_the_short_id_before_the_name()
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("en-US");
        string longName = string.Concat(
            Enumerable.Repeat("空间名称", 32));
        SpaceId firstId = new(Guid.Parse(
            "11111111-2222-4333-8444-abcdef012345"));
        var presentation = new DesktopSpaceIdentityPresentation(
            new DesktopSpaceIdentity(
                Context(firstId, @"C:\spaces\long", longName)),
            strings);

        int shortIdIndex = presentation.WindowTitle.IndexOf(
            presentation.ShortSpaceId,
            StringComparison.Ordinal);
        int nameIndex = presentation.WindowTitle.IndexOf(
            presentation.DisplayName,
            StringComparison.Ordinal);
        Assert.True(shortIdIndex > 0);
        Assert.True(nameIndex > shortIdIndex);
        Assert.StartsWith(
            "TraceFold Media Library · ",
            presentation.WindowTitle,
            StringComparison.Ordinal);
        Assert.Contains(
            longName,
            presentation.AccessibleName,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Shell_header_exposes_current_identity_without_squeezing_search()
    {
        string root = FindRepositoryRoot();
        string desktop = Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop");
        XDocument shell = XDocument.Load(
            Path.Combine(desktop, "Shell", "ShellPage.xaml"));

        XElement identity = Assert.Single(
            shell.Descendants(),
            element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "ShellSpaceIdentity");
        Assert.Equal(
            "*,Auto",
            identity.Attribute("ColumnDefinitions")?.Value);

        XElement name = Assert.Single(
            identity.Descendants(),
            element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "ShellSpaceIdentityName");
        Assert.Equal(
            "CharacterEllipsis",
            name.Attribute("TextTrimming")?.Value);
        Assert.Equal("1", name.Attribute("MaxLines")?.Value);
        Assert.Equal("NoWrap", name.Attribute("TextWrapping")?.Value);
        Assert.Equal(
            "{x:Bind SpaceIdentity.DisplayName}",
            name.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind SpaceIdentity.DisplayName}",
            name.Attribute("ToolTipService.ToolTip")?.Value);
        Assert.Equal(
            "{x:Bind SpaceIdentity.AccessibleName}",
            name.Attribute("AutomationProperties.Name")?.Value);

        XElement id = Assert.Single(
            identity.Descendants(),
            element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "ShellSpaceIdentityId");
        Assert.Equal(
            "{x:Bind SpaceIdentity.SpaceIdLabel}",
            id.Attribute("Text")?.Value);
        Assert.Equal(
            "{x:Bind SpaceIdentity.IdAccessibleName}",
            id.Attribute("AutomationProperties.Name")?.Value);
        Assert.Equal(
            "{x:Bind SpaceIdentity.FullSpaceId}",
            id.Attribute("ToolTipService.ToolTip")?.Value);

        XElement search = Assert.Single(
            shell.Descendants(),
            element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "ShellSearchBox");
        Assert.Equal("1", search.Attribute("Grid.Row")?.Value);

        XElement shellRoot = Assert.Single(
            shell.Descendants(),
            element => element.Attribute(
                "AutomationProperties.AutomationId")?.Value
                == "TraceFoldShell");
        Assert.Equal(
            "Auto,*,Auto",
            shellRoot.Attribute("RowDefinitions")?.Value);

        string mainWindow = File.ReadAllText(
            Path.Combine(desktop, "MainWindow.xaml.cs"));
        Assert.Contains(
            "Title = spaceIdentity.WindowTitle;",
            mainWindow,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Title = strings.Get(UiTextKey.WindowTitle);",
            mainWindow,
            StringComparison.Ordinal);

        string composition = File.ReadAllText(
            Path.Combine(
                desktop,
                "Composition",
                "DesktopCompositionRoot.cs"));
        Assert.Contains(
            "services.AddSingleton<DesktopSpaceIdentityPresentation>(",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "new DesktopSpaceIdentityPresentation(",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "spaceIdentity,",
            composition,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Shell_identity_resources_are_bilingual_and_keep_placeholders()
    {
        string[] keys =
        [
            UiTextKey.ShellSpaceIdentityShortIdFormat,
            UiTextKey.ShellSpaceIdentityAccessibleNameFormat,
            UiTextKey.ShellSpaceIdentityIdAccessibleNameFormat,
            UiTextKey.ShellSpaceIdentityWindowTitleFormat
        ];
        IUiStringProvider english =
            UiStringTestData.FromResources("en-US", keys);
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans", keys);

        foreach (string key in keys)
        {
            string en = english.Get(key);
            string zh = chinese.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            Assert.Equal(Placeholders(en), Placeholders(zh));
        }
    }

    private static SpaceContext Context(
        SpaceId id,
        string root,
        string displayName) =>
        new(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                root,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));

    private static string[] Placeholders(string value) =>
        value.Split('{', '}')
            .Where((part, index) => index % 2 == 1)
            .ToArray();

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            "Unable to locate the TraceFold repository.");
    }
}
