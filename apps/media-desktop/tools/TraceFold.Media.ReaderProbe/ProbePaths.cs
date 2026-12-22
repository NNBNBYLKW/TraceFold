using System.Text.RegularExpressions;

namespace TraceFold.Media.ReaderProbe;

internal sealed record ProbePaths(string Workspace, string Cache, string Run, string Evidence, string Fixtures)
{
    public static ProbePaths Parse(string[] args)
    {
        if (args.Length != 4 || args[0] != "--workspace" || args[2] != "--run-id" ||
            !Regex.IsMatch(args[3], "^[a-zA-Z0-9][a-zA-Z0-9-]{0,63}$"))
            throw new ArgumentException("Required: --workspace <TraceFold root> --run-id <new alphanumeric-hyphen id>");
        var root = Path.GetFullPath(args[1]);
        if (!File.Exists(Path.Combine(root, "apps/media-desktop/Directory.Packages.props")))
            throw new ArgumentException("Workspace marker missing.");
        var cache = Below(root, ".cache/reader-p1");
        var run = Below(root, $".cache/reader-p1/runs/{args[3]}");
        var evidence = Below(root, $"artifacts/evidence/reader-p1/{args[3]}");
        if (Directory.Exists(run) || Directory.Exists(evidence)) throw new IOException("Run/evidence leaf must be new.");
        return new(root, cache, run, evidence, Below(root, ".cache/reader-p1/fixtures/v1"));
    }

    internal static string Below(string root, string relative)
    {
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var result = Path.GetFullPath(Path.Combine(canonical, relative));
        if (!result.StartsWith(canonical + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Path escapes owned root.");
        for (var cursor = new DirectoryInfo(result); cursor is not null; cursor = cursor.Parent)
        {
            if (cursor.Exists && (cursor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse directory rejected: " + cursor.FullName);
            if (string.Equals(cursor.FullName, canonical, StringComparison.OrdinalIgnoreCase)) break;
        }
        if (File.Exists(result) && (File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Reparse file rejected.");
        return result;
    }
}
