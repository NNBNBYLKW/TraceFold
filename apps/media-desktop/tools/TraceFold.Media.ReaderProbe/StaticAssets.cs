using System.Security.Cryptography;
using System.Text.Json;

namespace TraceFold.Media.ReaderProbe;

internal sealed record AssetFile(string Url, string File, string Sha256, long Bytes, string Mime);

internal sealed class StaticAssets
{
    internal static IReadOnlyList<string> ShellAssetNames { get; } =
        ["index.html", "probe.js", "pdf.js", "pdf-text-index.js",
         "epub.js", "bookmarks.js", "toc.js", "probe.css",
         "proofread.html", "proofread.js", "proofread-state.js",
         "proofread-drafts.js", "proofread-search.js", "proofread-copy.js",
         "proofread-zoom.js", "proofread.css"];
    private readonly Dictionary<string, (string Path, string Mime)> files = new(StringComparer.Ordinal);
    internal StaticAssets(ProbePaths paths, ProbeReport report, string? shellRoot = null)
    {
        var shell = shellRoot ?? Path.Combine(AppContext.BaseDirectory, "web");
        foreach (var name in ShellAssetNames)
            files.Add("/app/" + name, (ProbePaths.Below(shell, name), Mime(name)));
        files.Add("/vendor/readium.js", (ProbePaths.Below(shell, "readium-entry.js"), "text/javascript; charset=utf-8"));
        var manifest = ProbePaths.Below(paths.Cache, "assets.files.json");
        if (new FileInfo(manifest).Length > 262144) throw new IOException("Asset manifest too large.");
        var entries = JsonSerializer.Deserialize<List<AssetFile>>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new IOException("Assets missing.");
        if (entries.Count is < 10 or > 1000) throw new IOException("Asset count outside bounds.");
        foreach (var e in entries)
        {
            if ((!e.Url.StartsWith("/vendor/pdfjs/", StringComparison.Ordinal) && !e.Url.StartsWith("/vendor/packages/", StringComparison.Ordinal)) ||
                e.Url.Contains("..", StringComparison.Ordinal) || e.Url.Contains('%') || e.Bytes is < 0 or > 33554432)
                throw new IOException("Asset mapping rejected.");
            var disk = ProbePaths.Below(paths.Cache, e.File);
            using var stream = File.OpenRead(disk);
            if (stream.Length != e.Bytes || !Convert.ToHexString(SHA256.HashData(stream)).Equals(e.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Asset hash mismatch: " + e.Url);
            files.Add(e.Url, (disk, e.Mime));
        }
        report.Bind(files.Values.Select(v => v.Path).Append(manifest), "loaded-assets");
    }
    internal (byte[] Bytes, string Mime)? Read(string path) => files.TryGetValue(path, out var f)
        ? (File.ReadAllBytes(f.Path), f.Mime) : null;
    internal IReadOnlyList<string> MappedPaths =>
        files.Keys.OrderBy(value => value, StringComparer.Ordinal).ToArray();
    private static string Mime(string file) => Path.GetExtension(file) switch
    { ".html" => "text/html; charset=utf-8", ".css" => "text/css; charset=utf-8", _ => "text/javascript; charset=utf-8" };
}
