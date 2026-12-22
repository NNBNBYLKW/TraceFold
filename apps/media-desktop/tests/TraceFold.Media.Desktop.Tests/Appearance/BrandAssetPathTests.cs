using System.Xml.Linq;
using TraceFold.Media.Desktop.Appearance;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Appearance;

public sealed class BrandAssetPathTests
{
    private const string ProductRoot =
        "apps/media-desktop/src/TraceFold.Media.Desktop";

    [Fact]
    public void Window_icon_path_is_relative_and_resolves_below_the_base()
    {
        string baseDirectory = Path.Combine(
            Path.GetTempPath(),
            "tracefold-brand-path");

        Assert.Equal(
            Path.Combine(
                baseDirectory,
                "Assets",
                "Brand",
                "tracefold-brand-b.ico"),
            BrandAssetPaths.ResolveWindowIcon(baseDirectory));
    }

    [Fact]
    public void Project_uses_the_same_icon_for_the_executable_and_window()
    {
        string projectPath = FindFile(Path.Combine(
            ProductRoot,
            "TraceFold.Media.Desktop.csproj"));
        XDocument project = XDocument.Load(projectPath);

        XElement applicationIcon = Assert.Single(
            project.Descendants("ApplicationIcon"));
        XElement contentIcon = Assert.Single(
            project.Descendants("Content"),
            element => element.Attribute("Include")?.Value
                == Path.Combine(
                    "Assets",
                    "Brand",
                    "tracefold-brand-b.ico"));
        Assert.Single(
            project.Descendants("None"),
            element => element.Attribute("Remove")?.Value
                == Path.Combine(
                    "Assets",
                    "Brand",
                    "tracefold-brand-b.ico"));
        Assert.Equal(
            Path.Combine("Assets", "Brand", "tracefold-brand-b.ico"),
            applicationIcon.Value);
        Assert.Equal(
            "PreserveNewest",
            contentIcon.Element("CopyToOutputDirectory")?.Value);
        Assert.Equal(
            "PreserveNewest",
            contentIcon.Element("CopyToPublishDirectory")?.Value);

        string source = File.ReadAllText(FindFile(Path.Combine(
            ProductRoot,
            "MainWindow.xaml.cs")));
        Assert.Contains(
            "BrandAssetPaths.ResolveWindowIcon",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "AppWindow.SetIcon(windowIcon)",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Committed_ico_is_a_nonempty_windows_icon()
    {
        string path = FindFile(Path.Combine(
            ProductRoot,
            "Assets",
            "Brand",
            "tracefold-brand-b.ico"));
        byte[] bytes = File.ReadAllBytes(path);

        Assert.True(bytes.Length > 6);
        Assert.Equal(
            new byte[] { 0, 0, 1, 0 },
            bytes[..4]);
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
