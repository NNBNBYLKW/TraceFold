using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TraceFold.Media.ReaderProbe;

// Deliberately bounded: only hash-bound synthetic EPUB 3 fixtures, never a general EPUB importer.
internal sealed class EpubBook : IDisposable
{
    internal const string BaseCss = "body { font-family: serif; line-height: 1.6; } p { margin: 1em; } img { max-width: 120px; }";
    internal const string VerticalCss = "html { writing-mode: vertical-rl; } ";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace Epub = "http://www.idpf.org/2007/ops";
    private readonly FileStream stream;
    private readonly ZipArchive zip;
    private readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> resources = new(StringComparer.Ordinal);
    private readonly List<string> spine = [];
    internal byte[] Manifest { get; private set; } = [];
    internal byte[] Positions { get; private set; } = [];
    internal IReadOnlyList<string> Spine => spine;

    internal EpubBook(string path, string self)
    {
        stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true); Import(self); }
        catch { zip?.Dispose(); stream.Dispose(); throw; }
    }

    private void Import(string self)
    {
        if (zip.Entries.Count is < 4 or > 2048) throw new InvalidDataException("Unsupported: EPUB entry count.");
        long total = 0;
        var caseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var name = e.FullName.TrimEnd('/');
            ValidateName(name);
            if (!caseNames.Add(name)) throw new InvalidDataException("Duplicate ZIP name.");
            if (e.FullName.EndsWith('/')) continue;
            total += e.Length;
            if (e.Length > 4 * 1024 * 1024 || total > 32 * 1024 * 1024)
                throw new InvalidDataException("Unsupported: EPUB expanded byte budget.");
            entries.Add(name, e);
        }
        if (entries.Keys.Any(k => k.Equals("META-INF/encryption.xml", StringComparison.OrdinalIgnoreCase) ||
                                  k.Equals("META-INF/rights.xml", StringComparison.OrdinalIgnoreCase) ||
                                  k.Equals("META-INF/signatures.xml", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Unsupported: encrypted/DRM/signed EPUB.");
        if (Encoding.ASCII.GetString(ReadEntry("mimetype")) != "application/epub+zip")
            throw new InvalidDataException("EPUB mimetype mismatch.");
        var container = Xml(ReadEntry("META-INF/container.xml"));
        XNamespace c = "urn:oasis:names:tc:opendocument:xmlns:container";
        var roots = container.Descendants(c + "rootfile").ToArray();
        if (roots.Length != 1 || (string?)roots[0].Attribute("media-type") != "application/oebps-package+xml")
            throw new InvalidDataException("Unsupported: container rootfile.");
        var opfPath = (string?)roots[0].Attribute("full-path") ?? throw new InvalidDataException("Missing OPF path.");
        ValidateName(opfPath);
        var opf = Xml(ReadEntry(opfPath));
        if (opf.Root?.Name != Opf + "package" || (string?)opf.Root.Attribute("version") != "3.0")
            throw new InvalidDataException("Unsupported: requires synthetic EPUB 3.0.");
        var metadata = opf.Root.Element(Opf + "metadata") ?? throw new InvalidDataException("Missing metadata.");
        var layout = metadata.Elements(Opf + "meta").FirstOrDefault(e => (string?)e.Attribute("property") == "rendition:layout")?.Value;
        if (layout is not null and not "reflowable") throw new InvalidDataException("Unsupported: fixed-layout EPUB in this adapter.");
        var title = metadata.Element(Dc + "title")?.Value ?? "Synthetic probe";
        var lang = metadata.Element(Dc + "language")?.Value ?? "zh-Hans";
        if (title.Length > 256 || lang.Length > 32) throw new InvalidDataException("Metadata bounds.");
        var byId = new Dictionary<string, string>(StringComparer.Ordinal);
        string? navPath = null;
        foreach (var item in opf.Root.Element(Opf + "manifest")?.Elements(Opf + "item") ?? [])
        {
            var id = (string?)item.Attribute("id") ?? throw new InvalidDataException("Manifest id missing.");
            var name = Resolve(opfPath, (string?)item.Attribute("href") ?? "").Split('#')[0];
            var mime = (string?)item.Attribute("media-type") ?? "";
            if (mime is not ("application/xhtml+xml" or "text/css" or "image/png"))
                throw new InvalidDataException("Unsupported: fixture resource type " + mime);
            if (!entries.ContainsKey(name)) throw new InvalidDataException("Manifest resource missing.");
            byId.Add(id, name); resources.Add(name, mime);
            var props = ((string?)item.Attribute("properties") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (props.Any(p => p != "nav")) throw new InvalidDataException("Unsupported: scripted/remote/other EPUB property.");
            if (props.Contains("nav")) { if (navPath is not null) throw new InvalidDataException("Multiple navs."); navPath = name; }
        }
        var spineElement = opf.Root.Element(Opf + "spine") ?? throw new InvalidDataException("Missing spine.");
        var progression = (string?)spineElement.Attribute("page-progression-direction") ?? "ltr";
        if (progression is not ("ltr" or "rtl")) throw new InvalidDataException("Unsupported progression.");
        foreach (var refItem in spineElement.Elements(Opf + "itemref"))
        {
            if (refItem.Attribute("linear") is { Value: not "yes" }) throw new InvalidDataException("Unsupported non-linear spine.");
            var name = byId[(string?)refItem.Attribute("idref") ?? ""];
            if (resources[name] != "application/xhtml+xml" || spine.Contains(name)) throw new InvalidDataException("Invalid spine.");
            spine.Add(name);
        }
        if (spine.Count is < 1 or > 64 || navPath is null) throw new InvalidDataException("Unsupported spine/nav count.");
        var documents = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        foreach (var (name, mime) in resources)
        {
            var bytes = ReadEntry(name);
            if (mime == "application/xhtml+xml") { var doc = Xml(bytes); ValidateHtml(doc, name); documents.Add(name, doc); }
            else if (mime == "text/css")
            {
                var css = Encoding.UTF8.GetString(bytes);
                if (css != BaseCss && css != VerticalCss + BaseCss) throw new InvalidDataException("Unsupported: only owned fixture CSS accepted.");
            }
            else if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
                throw new InvalidDataException("PNG signature mismatch.");
        }
        // No unmanifested archive content becomes an endpoint.
        var positionSpecs = new List<(string Name, string Id, double Progression)>();
        foreach (var name in spine)
        {
            var paragraphs = documents[name].Descendants(Html + "p").ToArray();
            if (paragraphs.Length == 0) throw new InvalidDataException("Synthetic spine needs paragraphs.");
            for (var i = 0; i < paragraphs.Length; i++)
            {
                var id = (string?)paragraphs[i].Attribute("id") ?? throw new InvalidDataException("Paragraph anchor required.");
                positionSpecs.Add((name, id, (double)i / paragraphs.Length));
            }
        }
        if (positionSpecs.Count > 10000) throw new InvalidDataException("Position budget exceeded.");
        var positions = positionSpecs.Select((p, i) => new { href = p.Name, type = "application/xhtml+xml",
            locations = new { fragments = new[] { p.Id }, progression = p.Progression,
                totalProgression = (double)i / positionSpecs.Count, position = i + 1 } }).ToArray();
        Positions = JsonSerializer.SerializeToUtf8Bytes(new { total = positions.Length, positions,
            probeAlgorithm = "synthetic-paragraph-anchor-v1; not screen pages or production positions" });
        var tocNavs = documents[navPath].Descendants(Html + "nav")
            .Where(nav => ((string?)nav.Attribute(Epub + "type") ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("toc", StringComparer.Ordinal))
            .ToArray();
        if (tocNavs.Length != 1) throw new InvalidDataException("Exactly one EPUB toc nav is required.");
        var tocEntries = 0;
        var toc = ParseTocList(
            tocNavs[0].Elements(Html + "ol").SingleOrDefault()
                ?? throw new InvalidDataException("EPUB toc ol is required."),
            navPath,
            documents,
            spine,
            depth: 1,
            ref tocEntries);
        Manifest = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["@context"] = "https://readium.org/webpub-manifest/context.jsonld",
            ["metadata"] = new { title, language = new[] { lang }, readingProgression = progression,
                conformsTo = new[] { "https://readium.org/webpub-manifest/profiles/epub" }, layout = "reflowable" },
            ["links"] = new[] { new { href = self, type = "application/webpub+json", rel = "self" },
                new { href = "positions.json", type = "application/vnd.readium.position-list+json", rel = "positions" } },
            ["readingOrder"] = spine.Select(s => new { href = s, type = resources[s] }).ToArray(),
            ["resources"] = resources.Where(p => !spine.Contains(p.Key)).Select(p => new { href = p.Key, type = p.Value }).ToArray(),
            ["toc"] = toc
        });
    }

    private void ValidateHtml(XDocument document, string name)
    {
        if (document.Root?.Name != Html + "html") throw new InvalidDataException("XHTML root required.");
        var tags = new HashSet<string>("html head title link body section article h1 h2 p span em strong a img div ol li ul nav br ruby rt rp".Split(' '));
        var attrs = new HashSet<string>("id class lang dir href src rel type alt width height".Split(' '));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in document.Descendants())
        {
            if (e.Name.Namespace != Html || !tags.Contains(e.Name.LocalName)) throw new InvalidDataException("Unsupported XHTML element.");
            foreach (var a in e.Attributes())
            {
                if (a.IsNamespaceDeclaration) continue;
                if (a.Name == XNamespace.Xml + "lang") continue;
                if (a.Name == XName.Get("type", "http://www.idpf.org/2007/ops") && e.Name == Html + "nav") continue;
                if (a.Name.Namespace != XNamespace.None || !attrs.Contains(a.Name.LocalName))
                    throw new InvalidDataException("Unsupported XHTML attribute (scripts/events/styles are rejected).");
                if (a.Value.Length > 2048) throw new InvalidDataException("Attribute bounds.");
                if (a.Name.LocalName == "id" && (!Regex.IsMatch(a.Value, "^[A-Za-z][A-Za-z0-9_-]{0,63}$") || !ids.Add(a.Value)))
                    throw new InvalidDataException("Anchor must be unique and bounded.");
                if (a.Name.LocalName is "href" or "src")
                {
                    var target = Resolve(name, a.Value).Split('#')[0];
                    if (!resources.ContainsKey(target)) throw new InvalidDataException("External/unregistered XHTML target.");
                }
            }
            if (e.Name == Html + "link" && ((string?)e.Attribute("rel") != "stylesheet" ||
                !resources.TryGetValue(Resolve(name, (string?)e.Attribute("href") ?? "").Split('#')[0], out var t) || t != "text/css"))
                throw new InvalidDataException("Unsupported XHTML link.");
        }
    }

    internal static string Resolve(string parent, string href)
    {
        if (href.Length == 0 || href.Contains('%') || href.Contains('\\') || href.Contains(':') || href.Contains('?') || href.StartsWith('/'))
            throw new InvalidDataException("Unsupported/escaping EPUB href.");
        var anchor = href.IndexOf('#');
        var path = anchor < 0 ? href : href[..anchor];
        var fragment = anchor < 0 ? "" : href[anchor..];
        if (fragment.Length > 65 || (fragment.Length > 1 && !Regex.IsMatch(fragment[1..], "^[A-Za-z][A-Za-z0-9_-]*$")))
            throw new InvalidDataException("Invalid EPUB fragment.");
        // PoC fixtures need no parent segments. Refuse them rather than normalizing an escape.
        if (path.Split('/').Any(p => p is "." or "..")) throw new InvalidDataException("EPUB dot segment rejected.");
        var slash = parent.LastIndexOf('/');
        var result = path.Length == 0 ? parent : (slash < 0 ? "" : parent[..(slash + 1)]) + path;
        ValidateName(result);
        return result + fragment;
    }

    private static object[] ParseTocList(
        XElement list,
        string navPath,
        IReadOnlyDictionary<string, XDocument> documents,
        IReadOnlyList<string> spine,
        int depth,
        ref int entries)
    {
        if (depth > 8) throw new InvalidDataException("EPUB toc depth budget exceeded.");
        var result = new List<object>();
        foreach (var item in list.Elements(Html + "li"))
        {
            if (++entries > 512) throw new InvalidDataException("EPUB toc entry budget exceeded.");
            if (item.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
                throw new InvalidDataException("EPUB toc li text is unsupported.");
            var links = item.Elements(Html + "a").ToArray();
            if (links.Length != 1) throw new InvalidDataException("EPUB toc item requires one direct link.");
            var link = links[0];
            if (link.HasElements) throw new InvalidDataException("Nested toc link content is unsupported.");
            var title = link.Value.Trim();
            if (title.Length is < 1 or > 256) throw new InvalidDataException("EPUB toc title bounds.");
            var href = Resolve(navPath, (string?)link.Attribute("href") ?? "");
            var parts = href.Split('#', 2);
            if (!spine.Contains(parts[0]) || !documents.TryGetValue(parts[0], out var target))
                throw new InvalidDataException("EPUB toc target must be a spine document.");
            if (parts.Length == 2 && !target.Descendants().Any(
                    element => string.Equals((string?)element.Attribute("id"), parts[1], StringComparison.Ordinal)))
                throw new InvalidDataException("EPUB toc fragment target missing.");
            var children = item.Elements(Html + "ol").ToArray();
            if (children.Length > 1) throw new InvalidDataException("EPUB toc item has multiple child lists.");
            result.Add(new
            {
                href,
                type = "application/xhtml+xml",
                title,
                children = children.Length == 0
                    ? []
                    : ParseTocList(children[0], navPath, documents, spine, depth + 1, ref entries)
            });
        }
        if (result.Count == 0) throw new InvalidDataException("EPUB toc list is empty.");
        return result.ToArray();
    }

    private static void ValidateName(string name)
    {
        if (name.Length is < 1 or > 240 || !Regex.IsMatch(name, "^[A-Za-z0-9_./-]+$") ||
            name.StartsWith('/') || name.Split('/').Any(p => p is "" or "." or "..")) throw new InvalidDataException("Unsafe ZIP path.");
    }
    private byte[] ReadEntry(string name)
    {
        if (!entries.TryGetValue(name, out var entry)) throw new InvalidDataException("Missing EPUB entry.");
        using var input = entry.Open(); using var output = new MemoryStream();
        var buffer = new byte[8192]; int n;
        while ((n = input.Read(buffer)) != 0) { if (output.Length + n > 4 * 1024 * 1024) throw new InvalidDataException("Entry budget."); output.Write(buffer, 0, n); }
        if (output.Length != entry.Length) throw new InvalidDataException("EPUB length mismatch.");
        return output.ToArray();
    }
    private static XDocument Xml(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024, MaxCharactersFromEntities = 0 });
        var document = XDocument.Load(reader, LoadOptions.None);
        if (document.Descendants().Any(e => e.Ancestors().Take(65).Count() > 64)) throw new InvalidDataException("XML nesting budget.");
        return document;
    }
    internal (byte[] Bytes, string Mime)? Read(string name) => resources.TryGetValue(name, out var mime) ? (ReadEntry(name), mime) : null;
    public void Dispose() { zip.Dispose(); stream.Dispose(); }
}
