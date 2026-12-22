using System.Security.Cryptography;
using System.Text.Json;

namespace TraceFold.Media.ReaderProbe;

internal sealed record Fixture(string Id, string File, string Type, string Sha256, long Bytes, string Title);

internal static class FixtureCatalog
{
    private static readonly Dictionary<string, (string File, string Type)> Allowed = new(StringComparer.Ordinal)
    {
        ["pdf-text"] = ("text.pdf", "pdf"), ["pdf-image"] = ("image-only.pdf", "pdf"),
        ["pdf-large"] = ("large.pdf", "pdf"), ["epub-horizontal"] = ("horizontal.epub", "epub"),
        ["epub-vertical"] = ("vertical.epub", "epub"), ["epub-large"] = ("large.epub", "epub"),
        ["epub-nested"] = ("nested.epub", "epub")
    };

    internal static IReadOnlyList<Fixture> Read(ProbePaths paths)
    {
        var catalogPath = ProbePaths.Below(paths.Fixtures, "fixtures.json");
        if (new FileInfo(catalogPath).Length > 32768) throw new IOException("Fixture catalog too large.");
        var fixtures = JsonSerializer.Deserialize<List<Fixture>>(File.ReadAllText(catalogPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new IOException("Missing fixture list.");
        var ids = fixtures.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var baseIds = new[]
        {
            "pdf-text", "pdf-image", "pdf-large",
            "epub-horizontal", "epub-vertical", "epub-large"
        };
        var isLegacySet = fixtures.Count == baseIds.Length
            && ids.SetEquals(baseIds);
        var isNestedSet = fixtures.Count == Allowed.Count
            && ids.SetEquals(Allowed.Keys);
        if (!isLegacySet && !isNestedSet)
            throw new IOException("Fixture set must be the six legacy identities or those six plus epub-nested.");
        foreach (var f in fixtures)
        {
            if (!Allowed.TryGetValue(f.Id, out var a) || f.File != a.File || f.Type != a.Type ||
                f.Bytes is < 1 or > 33554432 || f.Title.Length > 256) throw new IOException("Fixture not allowlisted.");
            var path = ProbePaths.Below(paths.Fixtures, f.File);
            using var input = File.OpenRead(path);
            if (input.Length != f.Bytes || !Convert.ToHexString(SHA256.HashData(input)).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Fixture hash mismatch: " + f.Id);
        }
        return fixtures;
    }
}
