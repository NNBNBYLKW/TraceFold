using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TraceFold.Media.ReaderProbe;
using Xunit;

namespace TraceFold.Media.ReaderProbe.Tests;

public sealed class EpubBookNavigationTests
{
    [Fact]
    public void Generated_package_fixture_set_and_nested_epub_are_valid()
    {
        string fixtureRoot = Environment.GetEnvironmentVariable(
            "TRACEFOLD_READERPROBE_FIXTURE_ROOT") ?? "";
        if (fixtureRoot.Length == 0) return;
        var paths = new ProbePaths(
            Path.GetDirectoryName(fixtureRoot) ?? fixtureRoot,
            fixtureRoot,
            fixtureRoot,
            fixtureRoot,
            fixtureRoot);
        IReadOnlyList<Fixture> fixtures = FixtureCatalog.Read(paths);
        Assert.Equal(7, fixtures.Count);
        Fixture nested = Assert.Single(fixtures, fixture => fixture.Id == "epub-nested");
        using var book = new EpubBook(
            Path.Combine(fixtureRoot, nested.File),
            "https://book.test/manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(book.Manifest);
        JsonElement toc = manifest.RootElement.GetProperty("toc");
        Assert.Equal(2, toc.GetArrayLength());
        Assert.Equal(
            "第1章：中段",
            toc[0].GetProperty("children")[0].GetProperty("title").GetString());
        Assert.Equal(
            "EPUB/chapter01.xhtml#p003",
            toc[0].GetProperty("children")[0].GetProperty("href").GetString());
    }

    [Fact]
    public void Nested_toc_preserves_order_hierarchy_titles_and_anchor_links()
    {
        string root = Directory.CreateTempSubdirectory("tracefold-readerprobe-toc-").FullName;
        try
        {
            string path = Path.Combine(root, "nested.epub");
            CreateEpub(path, NestedNavigation, includeNonSpineTarget: false);
            using var book = new EpubBook(path, "https://book.test/manifest.json");
            using JsonDocument manifest = JsonDocument.Parse(book.Manifest);
            JsonElement toc = manifest.RootElement.GetProperty("toc");
            Assert.Equal(2, toc.GetArrayLength());
            Assert.Equal("第1章", toc[0].GetProperty("title").GetString());
            Assert.Equal(
                "EPUB/chapter01.xhtml#p001",
                toc[0].GetProperty("href").GetString());
            Assert.Equal(
                "第1章：中段",
                toc[0].GetProperty("children")[0].GetProperty("title").GetString());
            Assert.Equal(
                "EPUB/chapter01.xhtml#p003",
                toc[0].GetProperty("children")[0].GetProperty("href").GetString());
            Assert.Equal("第2章", toc[1].GetProperty("title").GetString());
            Assert.Equal(0, toc[1].GetProperty("children").GetArrayLength());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Toc_target_outside_spine_is_rejected()
    {
        string root = Directory.CreateTempSubdirectory("tracefold-readerprobe-toc-invalid-").FullName;
        try
        {
            string path = Path.Combine(root, "invalid-toc.epub");
            CreateEpub(path, OutsideSpineNavigation, includeNonSpineTarget: true);
            Assert.Throws<InvalidDataException>(
                () => new EpubBook(path, "https://book.test/manifest.json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const string NestedNavigation =
        """<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>目录</title></head><body><nav epub:type="toc"><ol><li><a href="chapter01.xhtml#p001">第1章</a><ol><li><a href="chapter01.xhtml#p003">第1章：中段</a></li></ol></li><li><a href="chapter02.xhtml#p001">第2章</a></li></ol></nav></body></html>""";

    private const string OutsideSpineNavigation =
        """<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>目录</title></head><body><nav epub:type="toc"><ol><li><a href="outside.xhtml#p001">Outside</a></li></ol></nav></body></html>""";

    private static void CreateEpub(
        string path,
        string navigation,
        bool includeNonSpineTarget)
    {
        const string css =
            "body { font-family: serif; line-height: 1.6; } p { margin: 1em; } img { max-width: 120px; }";
        string chapter1 =
            """<html xmlns="http://www.w3.org/1999/xhtml"><head><title>1</title><link rel="stylesheet" href="style.css" type="text/css"/></head><body><p id="p001">one</p><p id="p002">two</p><p id="p003">three</p></body></html>""";
        string chapter2 =
            """<html xmlns="http://www.w3.org/1999/xhtml"><head><title>2</title><link rel="stylesheet" href="style.css" type="text/css"/></head><body><p id="p001">one</p></body></html>""";
        string outside =
            """<html xmlns="http://www.w3.org/1999/xhtml"><head><title>Outside</title></head><body><p id="p001">outside</p></body></html>""";
        string extraItem = includeNonSpineTarget
            ? """<item id="outside" href="outside.xhtml" media-type="application/xhtml+xml"/>"""
            : "";
        string package =
            $"""<package xmlns="http://www.idpf.org/2007/opf" version="3.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier>urn:tracefold:test:nested-toc</dc:identifier><dc:title>Nested TOC</dc:title><dc:language>zh-Hans</dc:language><meta property="dcterms:modified">2020-01-01T00:00:00Z</meta><meta property="rendition:layout">reflowable</meta></metadata><manifest><item id="c1" href="chapter01.xhtml" media-type="application/xhtml+xml"/><item id="c2" href="chapter02.xhtml" media-type="application/xhtml+xml"/><item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/><item id="css" href="style.css" media-type="text/css"/>{extraItem}</manifest><spine page-progression-direction="ltr"><itemref idref="c1"/><itemref idref="c2"/></spine></package>""";
        const string container =
            """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""";
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        Add(archive, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Add(archive, "META-INF/container.xml", container);
        Add(archive, "EPUB/package.opf", package);
        Add(archive, "EPUB/nav.xhtml", navigation);
        Add(archive, "EPUB/style.css", css);
        Add(archive, "EPUB/chapter01.xhtml", chapter1);
        Add(archive, "EPUB/chapter02.xhtml", chapter2);
        if (includeNonSpineTarget) Add(archive, "EPUB/outside.xhtml", outside);
    }

    private static void Add(
        ZipArchive archive,
        string name,
        string content,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, level);
        using Stream output = entry.Open();
        output.Write(Encoding.UTF8.GetBytes(content));
    }
}
