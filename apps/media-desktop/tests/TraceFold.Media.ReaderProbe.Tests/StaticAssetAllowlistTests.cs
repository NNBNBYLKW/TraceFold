using System.Text.RegularExpressions;
using TraceFold.Media.ReaderProbe;
using Xunit;

namespace TraceFold.Media.ReaderProbe.Tests;

public sealed class StaticAssetAllowlistTests
{
    private static string RepositoryRoot()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(
                   root,
                   "apps",
                   "media-desktop",
                   "Directory.Packages.props")))
        {
            root = Directory.GetParent(root)?.FullName
                ?? throw new DirectoryNotFoundException(
                    "Repository workspace marker was not found above the test output.");
        }
        return root;
    }

    [Fact]
    public void Allowlist_covers_every_shell_module_reference()
    {
        string root = RepositoryRoot();
        string web = Path.Combine(
            root,
            "apps",
            "media-desktop",
            "tools",
            "TraceFold.Media.ReaderProbe",
            "web");
        var scripts = Directory.GetFiles(web, "*.js").ToArray();
        Assert.Contains(
            Path.Combine(web, "probe.js"),
            scripts,
            StringComparer.OrdinalIgnoreCase);

        var referenced = scripts
            .SelectMany(file => Regex.Matches(
                    File.ReadAllText(file),
                    "from\\s+\"/app/([^\"]+)\"")
                .Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        referenced.Add("index.html");
        referenced.Add("probe.js");
        referenced.Add("probe.css");

        var missing = referenced
            .Except(StaticAssets.ShellAssetNames, StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        Assert.Empty(missing);
    }

    [Fact]
    public void Bookmark_module_is_served_with_javascript_mime_from_the_real_map()
    {
        string root = RepositoryRoot();
        string cache = Path.Combine(root, ".cache", "reader-p1");
        string scratch = Path.Combine(
            root,
            ".cache",
            "tmp",
            "readerprobe-static-assets-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new ProbePaths(
                root,
                cache,
                Path.Combine(scratch, "run"),
                Path.Combine(scratch, "evidence"),
                Path.Combine(cache, "fixtures", "v1"));
            var report = new ProbeReport(paths.Evidence);
            var assets = new StaticAssets(
                paths,
                report,
                Path.Combine(
                    root,
                    "apps",
                    "media-desktop",
                    "tools",
                    "TraceFold.Media.ReaderProbe",
                    "web"));

            var bookmark = assets.Read("/app/bookmarks.js");
            Assert.NotNull(bookmark);
            Assert.Equal("text/javascript; charset=utf-8", bookmark.Value.Mime);
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(
                    root,
                    "apps",
                    "media-desktop",
                    "tools",
                    "TraceFold.Media.ReaderProbe",
                    "web",
                    "bookmarks.js")),
                bookmark.Value.Bytes);
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void Proofread_search_module_is_served_and_real_map_count_is_stable()
    {
        string root = RepositoryRoot();
        string cache = Path.Combine(root, ".cache", "reader-p1");
        string scratch = Path.Combine(
            root,
            ".cache",
            "tmp",
            "readerprobe-proofread-search-assets-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new ProbePaths(
                root,
                cache,
                Path.Combine(scratch, "run"),
                Path.Combine(scratch, "evidence"),
                Path.Combine(cache, "fixtures", "v1"));
            var report = new ProbeReport(paths.Evidence);
            var assets = new StaticAssets(
                paths,
                report,
                Path.Combine(
                    root,
                    "apps",
                    "media-desktop",
                    "tools",
                    "TraceFold.Media.ReaderProbe",
                    "web"));

            Assert.Equal(571, assets.MappedPaths.Count);
            var search = assets.Read("/app/proofread-search.js");
            Assert.NotNull(search);
            Assert.Equal("text/javascript; charset=utf-8", search.Value.Mime);
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(
                    root,
                    "apps",
                    "media-desktop",
                    "tools",
                    "TraceFold.Media.ReaderProbe",
                    "web",
                    "proofread-search.js")),
                search.Value.Bytes);
            var zoom = assets.Read("/app/proofread-zoom.js");
            Assert.NotNull(zoom);
            Assert.Equal("text/javascript; charset=utf-8", zoom.Value.Mime);
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(
                    root,
                    "apps",
                    "media-desktop",
                    "tools",
                    "TraceFold.Media.ReaderProbe",
                    "web",
                    "proofread-zoom.js")),
                zoom.Value.Bytes);
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }
}
