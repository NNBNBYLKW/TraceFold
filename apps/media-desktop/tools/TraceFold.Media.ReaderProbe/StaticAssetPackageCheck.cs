using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TraceFold.Media.ReaderProbe;

internal static class StaticAssetPackageCheck
{
    private const string Switch = "--verify-static-assets";
    private const string ExpectedAssetManifestSha256 =
        "467F1E6A4102027ACE177C1DA788B8BC86615AA74A78D0FC27CC37CA1FB934BC";
    private const int ExpectedVendorAssetCount = 554;
    private const int ExpectedMappedPathCount = 571;

    internal static bool IsRequested(string[] args) =>
        args.Length != 0 && args[0].Equals(Switch, StringComparison.Ordinal);

    internal static int Run(string[] args)
    {
        ProbePaths? paths = null;
        try
        {
            if (!IsRequested(args) || args.Length != 5)
            {
                throw new ArgumentException(
                    $"Expected {Switch} --workspace <TraceFold root> --run-id <new id>.");
            }

            paths = ProbePaths.Parse(args[1..]);
            var report = new ProbeReport(paths.Evidence);
            var assets = new StaticAssets(paths, report);
            var mappedPaths = assets.MappedPaths;
            var manifestPath = ProbePaths.Below(paths.Cache, "assets.files.json");
            var manifestBytes = File.ReadAllBytes(manifestPath);
            var manifestSha256 = Convert.ToHexString(SHA256.HashData(manifestBytes));
            if (!manifestSha256.Equals(ExpectedAssetManifestSha256, StringComparison.Ordinal))
                throw new InvalidDataException("Static asset manifest identity changed.");

            var entries = JsonSerializer.Deserialize<List<AssetFile>>(
                Encoding.UTF8.GetString(manifestBytes),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Static asset manifest is empty.");
            if (entries.Count != ExpectedVendorAssetCount || mappedPaths.Count != ExpectedMappedPathCount)
                throw new InvalidDataException("Static asset map count changed.");

            var required = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["/app/index.html"] = "text/html; charset=utf-8",
                ["/app/probe.css"] = "text/css; charset=utf-8",
                ["/app/bookmarks.js"] = "text/javascript; charset=utf-8",
                ["/app/pdf.js"] = "text/javascript; charset=utf-8",
                ["/app/epub.js"] = "text/javascript; charset=utf-8",
                ["/app/proofread.html"] = "text/html; charset=utf-8",
                ["/app/proofread.css"] = "text/css; charset=utf-8",
                ["/app/proofread.js"] = "text/javascript; charset=utf-8",
                ["/app/proofread-state.js"] = "text/javascript; charset=utf-8",
                ["/app/proofread-drafts.js"] = "text/javascript; charset=utf-8",
                ["/app/proofread-search.js"] = "text/javascript; charset=utf-8",
                ["/app/proofread-copy.js"] = "text/javascript; charset=utf-8",
                ["/app/proofread-zoom.js"] = "text/javascript; charset=utf-8",
                ["/vendor/readium.js"] = "text/javascript; charset=utf-8",
            };
            foreach (var pair in required)
            {
                var value = assets.Read(pair.Key)
                    ?? throw new InvalidDataException("Required shell asset is missing: " + pair.Key);
                if (value.Bytes.Length == 0 || value.Mime != pair.Value)
                    throw new InvalidDataException("Required shell asset bytes/MIME mismatch: " + pair.Key);
            }

            foreach (var path in mappedPaths)
            {
                var value = assets.Read(path)
                    ?? throw new InvalidDataException("Mapped static asset is unreadable: " + path);
                if (value.Bytes.Length == 0)
                    throw new InvalidDataException("Mapped static asset is empty: " + path);
            }

            var result = new
            {
                schema = "tracefold.readerprobe.static-asset-check",
                schemaVersion = 1,
                status = "Passed",
                manifest = new { bytes = manifestBytes.Length, sha256 = manifestSha256 },
                mappedPathCount = mappedPaths.Count,
                vendorAssetCount = entries.Count,
                pdfJsAssetCount = mappedPaths.Count(value =>
                    value.StartsWith("/vendor/pdfjs/", StringComparison.Ordinal)),
                readiumAssetCount = mappedPaths.Count(value =>
                    value.StartsWith("/vendor/packages/", StringComparison.Ordinal)),
                requiredShellAssets = required.Keys.Order(StringComparer.Ordinal),
                everyMappedAssetReadable = true,
                gui = "NotStarted"
            };
            File.WriteAllText(
                Path.Combine(paths.Evidence, "STATIC-ASSET-CHECK.json"),
                JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) +
                Environment.NewLine,
                new UTF8Encoding(false));
            return 0;
        }
        catch (Exception ex)
        {
            if (paths is not null)
            {
                try
                {
                    Directory.CreateDirectory(paths.Evidence);
                    File.WriteAllText(
                        Path.Combine(paths.Evidence, "STATIC-ASSET-CHECK-FAILURE.json"),
                        JsonSerializer.Serialize(
                            new { status = "Failed", error = ex.Message },
                            new JsonSerializerOptions { WriteIndented = true }) +
                        Environment.NewLine,
                        new UTF8Encoding(false));
                }
                catch
                {
                    // The process exit code remains the authoritative failure.
                }
            }
            return 2;
        }
    }
}
