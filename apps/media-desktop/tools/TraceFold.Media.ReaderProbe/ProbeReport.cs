using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace TraceFold.Media.ReaderProbe;

internal sealed class ProbeReport
{
    private readonly string directory;
    private readonly object gate = new();
    private int events;
    internal ProbeReport(string directory) { this.directory = directory; Directory.CreateDirectory(directory); }
    internal void Event(string kind, object detail)
    {
        lock (gate)
        {
            if (++events > 10000) return;
            File.AppendAllText(Path.Combine(directory, "events.jsonl"), JsonSerializer.Serialize(new
                { utc = DateTimeOffset.UtcNow, kind, detail }) + Environment.NewLine);
        }
    }
    internal void Snapshot(object resources)
    {
        using var p = Process.GetCurrentProcess();
        Event("snapshot", new { hostWorkingSetBytes = p.WorkingSet64, hostPrivateBytes = p.PrivateMemorySize64,
            resources, webViewProcessMemory = "Unknown: not sampled by process-name enumeration",
            timing = "Coarse observations; no performance acceptance threshold" });
    }
    internal void Bind(IEnumerable<string> files, string name)
    {
        var list = files.Select(path => new { path, bytes = new FileInfo(path).Length,
            sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) }).ToArray();
        File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
    }
}
