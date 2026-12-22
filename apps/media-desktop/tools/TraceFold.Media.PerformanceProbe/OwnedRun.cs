using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceFold.Media.PerformanceProbe;

internal sealed record ProbeOptions(string Workspace, string RunId, int[] Scales, int Iterations)
{
    internal static ProbeOptions Parse(string[] args, string command = "run")
    {
        var usage = command + " --workspace <absolute TraceFold root> --run-id <new-id> --scales 1000,10000 --iterations 5";
        if (args.Length != 9 || args[0] != command) throw new ArgumentException(usage);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
            if (!values.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Duplicate option. " + usage);
        if (values.Count != 4 || !values.TryGetValue("--workspace", out var workspace) ||
            !values.TryGetValue("--run-id", out var id) || !values.TryGetValue("--scales", out var scalesText) ||
            !values.TryGetValue("--iterations", out var repeatsText)) throw new ArgumentException(usage);
        if (!Path.IsPathFullyQualified(workspace) || !Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9-]{0,31}$"))
            throw new ArgumentException("Workspace must be absolute; run-id uses 1–32 letters/digits/hyphens.");
        var scaleParts = scalesText.Split(',');
        if (scaleParts.Length is < 1 or > 2 || scaleParts.Any(s => s is not ("1000" or "10000")) || scaleParts.Distinct().Count() != scaleParts.Length)
            throw new ArgumentException("Scales must be distinct members of 1000,10000.");
        if (repeatsText != "5") throw new ArgumentException("This bounded baseline requires exactly five repeats per case.");
        return new(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace)), id, scaleParts.Select(int.Parse).Order().ToArray(), 5);
    }
}

internal sealed record FileBinding(string Path, long Bytes, string Sha256);

// Constructors/option parsing do not create directories, DBs, settings or a Host.
internal sealed class OwnedRun
{
    internal const long GeneratedByteLimit = 100L * 1024 * 1024;
    private const string Owner = "TraceFold.Media.PerformanceProbe/v1";
    internal static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    internal string Workspace { get; }
    internal string DataRoot { get; }
    internal string ReportRoot { get; }
    internal string CandidateRoot { get; }
    internal string Nonce { get; }

    private OwnedRun(string workspace, string dataRoot, string reportRoot, string candidateRoot, string nonce) =>
        (Workspace, DataRoot, ReportRoot, CandidateRoot, Nonce) = (workspace, dataRoot, reportRoot, candidateRoot, nonce);

    internal static OwnedRun Create(ProbeOptions options)
    {
        var root = options.Workspace;
        RequireNoReparse(root);
        if (!File.Exists(Child(root, "apps/media-desktop/Directory.Packages.props")))
            throw new IOException("TraceFold workspace marker missing.");
        var temporaryRoot = Child(root, ".cache/tmp");
        foreach (var variable in new[] { "TEMP", "TMP", "TMPDIR", "SQLITE_TMPDIR" })
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(value) && variable is "TMPDIR" or "SQLITE_TMPDIR") continue;
            if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
                throw new IOException("Explicit outer temporary directory required: " + variable);
            var temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            if (!temporary.StartsWith(temporaryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(temporary))
                throw new IOException("Temporary directories must be existing task leaves under workspace .cache/tmp: " + variable);
            RequireNoReparse(temporary);
        }
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        if (!candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Run the bound standalone candidate from within the explicit workspace.");
        RequireNoReparse(candidate);
        var parent = Child(root, ".cache/performance-probe");
        var marker = Child(parent, ".performance-probe-owner");
        if (Directory.Exists(parent))
        {
            if (!File.Exists(marker) || File.ReadAllText(marker) != Owner)
                throw new IOException("Existing performance-probe root has no matching owner marker; refusing adoption.");
        }
        else
        {
            Directory.CreateDirectory(parent);
            WriteNew(marker, Encoding.UTF8.GetBytes(Owner));
        }
        var nonce = Guid.NewGuid().ToString("N");
        var leaf = options.RunId + "-" + nonce;
        var data = Child(parent, leaf);
        var report = Child(root, "artifacts/reports/plan-foundation-20261025/b0-core-baseline-runs/" + leaf);
        if (Directory.Exists(data) || File.Exists(data) || Directory.Exists(report) || File.Exists(report))
            throw new IOException("Owned run leaves must be new.");
        Directory.CreateDirectory(data);
        WriteNew(Child(data, ".owner.json"), JsonSerializer.SerializeToUtf8Bytes(new { owner = Owner, nonce, options.RunId }, JsonOptions));
        Directory.CreateDirectory(report);
        WriteNew(Child(report, ".owner.json"), JsonSerializer.SerializeToUtf8Bytes(new { owner = Owner, nonce, data }, JsonOptions));
        return new(root, data, report, candidate, nonce);
    }

    internal static string Child(string root, string relative)
    {
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Path.IsPathRooted(relative)) throw new IOException("Relative owned path required.");
        var full = Path.GetFullPath(Path.Combine(canonical, relative));
        if (!full.StartsWith(canonical + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Owned path escape rejected.");
        RequireNoReparse(full);
        return full;
    }

    internal static void RequireNoReparse(string path)
    {
        string? current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse path rejected: " + current);
            current = Path.GetDirectoryName(current);
        }
    }

    internal static void WriteNew(string path, byte[] bytes)
    {
        RequireNoReparse(path);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        output.Write(bytes);
    }

    internal void Json(string name, object value) => WriteNew(Child(ReportRoot, name), JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
    internal void Markdown(string name, string value) => WriteNew(Child(ReportRoot, name), Encoding.UTF8.GetBytes(value));

    internal (long Bytes, int Files) CheckBudget()
    {
        long bytes = 0; var count = 0;
        foreach (var root in new[] { DataRoot, ReportRoot, CandidateRoot })
            foreach (var path in EnumerateSafe(root))
            {
                bytes += new FileInfo(path).Length; count++;
                if (bytes > GeneratedByteLimit) throw new IOException("Generated data/report budget exceeds 100 MiB; retained, never deleted.");
            }
        return (bytes, count);
    }

    internal static IEnumerable<string> EnumerateSafe(string root)
    {
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.TryPop(out var directory))
        {
            RequireNoReparse(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
            {
                RequireNoReparse(path);
                if (Directory.Exists(path))
                {
                    if (Path.GetFileName(path) is not ("bin" or "obj" or ".packages")) stack.Push(path);
                }
                else yield return path;
            }
        }
    }

    internal FileBinding[] BindInputs()
    {
        // A B0 run may bind an existing frozen product build. Its actual runtime
        // assemblies are therefore the authoritative inputs; do not enumerate
        // or imply use of current product sources that were not loaded.
        return EnumerateSafe(CandidateRoot).Order(StringComparer.Ordinal)
            .Select(p => Binding(Workspace, p)).ToArray();
    }

    internal static FileBinding Binding(string root, string path)
    {
        using var input = File.OpenRead(path);
        return new(Path.GetRelativePath(root, path).Replace('\\', '/'), input.Length, Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant());
    }
}
