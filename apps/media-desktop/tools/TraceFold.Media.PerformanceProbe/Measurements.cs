using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace TraceFold.Media.PerformanceProbe;

internal sealed record HostSnapshot(long ManagedAllocatedApproxBytes, long ManagedHeapBytes, int Gen0, int Gen1, int Gen2,
    long WorkingSetBytes, long PrivateBytes, double ProcessCpuMs)
{
    internal static HostSnapshot Capture()
    {
        using var process = Process.GetCurrentProcess(); process.Refresh();
        return new(GC.GetTotalAllocatedBytes(precise: false), GC.GetTotalMemory(forceFullCollection: false),
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            process.WorkingSet64, process.PrivateMemorySize64, process.TotalProcessorTime.TotalMilliseconds);
    }
}
internal sealed record RawSample(int Scale, string Case, int Iteration, double ElapsedMs, long StopwatchTicks,
    int ReturnedCount, HostSnapshot Before, HostSnapshot After, long ManagedAllocatedApproxDeltaBytes, int Gen0Delta, int Gen1Delta, int Gen2Delta);
internal sealed record CaseMeasurement(int Scale, string Case, string Description, int N, int ReturnedCount,
    double MedianMs, double P95Ms, string P95Method, RawSample[] Samples);

internal static class Measurements
{
    internal static object EnvironmentInfo()
    {
        using var process = Process.GetCurrentProcess();
        string priority;
        try { priority = OperatingSystem.IsWindows() ? process.PriorityClass.ToString() : "Unknown_NotWindows"; }
        catch (Exception e) { priority = "Unknown: " + e.GetType().Name; }
        return new
        {
            os = RuntimeInformation.OSDescription, osVersion = Environment.OSVersion.ToString(), runtime = RuntimeInformation.FrameworkDescription,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(), processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processId = Environment.ProcessId, processPriority = priority, processorCount = Environment.ProcessorCount,
            serverGC = GCSettings.IsServerGC, stopwatchFrequency = Stopwatch.Frequency, stopwatchHighResolution = Stopwatch.IsHighResolution,
            memoryScope = "Whole host process: approximate managed allocated bytes across all threads (excludes native allocations), GC collections, boundary working/private bytes; no peak or per-row attribution.",
            measurementOverhead = "Snapshot/result wrapper overhead may contribute to whole-host counters. No forced GC, cache flush, priority change or process spawning.",
            cacheScope = "Correctness preflight + one explicit warmup precede repeats; warm EF/SQLite/OS caches, not a cold-start baseline."
        };
    }

    internal static async Task<CaseResult> ExecuteBoundedAsync(ProbeCase item, CancellationToken cancellationToken)
    {
        using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        call.CancelAfter(TimeSpan.FromMinutes(2));
        return await item.Execute(call.Token);
    }

    internal static async Task PreflightAsync(OwnedRun run, ProbeCase item, CancellationToken cancellationToken)
    {
        var result = await ExecuteBoundedAsync(item, cancellationToken);
        item.Validate(result);
        Append(run, "correctness.jsonl", new { item.Scale, item.Name, state = "CorrectnessPreflightPassed_NotTiming",
            result.Count, expected = item.Expectation, checkedIds = "Entire ordered returned ID sequence; every card availability/metadata; all selected detail relationships" });
    }

    internal static async Task<CaseMeasurement> MeasureAsync(OwnedRun run, ProbeCase item, int iterations, CancellationToken cancellationToken)
    {
        var warmup = await ExecuteBoundedAsync(item, cancellationToken);
        item.Validate(warmup);
        Append(run, "correctness.jsonl", new { item.Scale, item.Name, state = "OneWarmupCompletedAndValidated" });
        var samples = new List<RawSample>(iterations);
        for (var i = 1; i <= iterations; i++)
        {
            var before = HostSnapshot.Capture();
            var started = Stopwatch.GetTimestamp();
            CaseResult result;
            try { result = await ExecuteBoundedAsync(item, cancellationToken); }
            catch (Exception error)
            {
                Append(run, "samples.jsonl", new { item.Scale, item.Name, iteration = i, state = "OperationFailed_NotAccepted",
                    elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency, error = error.ToString() });
                throw;
            }
            var elapsed = Stopwatch.GetTimestamp() - started;
            var after = HostSnapshot.Capture();
            // Correctness work and report serialization stay outside the elapsed operation interval.
            var sample = new RawSample(item.Scale, item.Name, i, elapsed * 1000d / Stopwatch.Frequency, elapsed,
                result.Count, before, after, after.ManagedAllocatedApproxBytes - before.ManagedAllocatedApproxBytes,
                after.Gen0 - before.Gen0, after.Gen1 - before.Gen1, after.Gen2 - before.Gen2);
            try { item.Validate(result); }
            catch (Exception error)
            { Append(run, "samples.jsonl", new { state = "RejectedCorrectness_NotAccepted", sample, error = error.ToString() }); throw; }
            samples.Add(sample); Append(run, "samples.jsonl", sample);
        }
        var sorted = samples.Select(s => s.ElapsedMs).Order().ToArray();
        return new(item.Scale, item.Name, item.Description, iterations, samples[0].ReturnedCount, sorted[iterations / 2],
            sorted[(int)Math.Ceiling(0.95 * iterations) - 1], "Nearest rank, small n=5; p95 is the maximum of five, not a stable tail estimate", samples.ToArray());
    }

    internal static void Append(OwnedRun run, string name, object item)
    {
        var path = OwnedRun.Child(run.ReportRoot, name);
        // The directory is this run's fresh marker-owned leaf; append only this exact tool-owned file.
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.WriteLine(JsonSerializer.Serialize(item));
    }

    internal static string Summary(string status, IEnumerable<CaseMeasurement> measurements, string? error = null)
    {
        var text = new StringBuilder("# Core library baseline observations\n\n");
        text.Append("Status: ").Append(status).Append("\n\n");
        if (error is not null) text.Append("Failure: ").Append(error.Replace('\r', ' ').Replace('\n', ' ')).Append("\n\n");
        text.Append("| Scale | Case | Returned | n | Median ms | p95 ms |\n| --- | --- | --- | --- | --- | --- |\n");
        foreach (var item in measurements)
            text.Append(CultureInfo.InvariantCulture, $"| {item.Scale} | {item.Case} | {item.ReturnedCount} | {item.N} | {item.MedianMs:F3} | {item.P95Ms:F3} |\n");
        text.Append("\nWarm observations only. Small n=5 nearest-rank p95 equals the maximum sample. No performance threshold, optimization claim or product-wide benchmark conclusion.\n\n")
            .Append("All queries return the full matching result: the current LibraryQuery API has no pagination. Real .bin placeholders exercise filesystem availability, not image decoding or UI.\n\n")
            .Append("Whole-host managed allocation/GC and boundary working/private bytes are in results.json/samples.jsonl. Native allocations are not included in the GC counter; boundary samples are not memory peaks.\n\n")
            .Append("Not measured: UI startup/scrolling/thumbnails, comics, large software directories, multi-space concurrency, real catalogs, cold-cache latency or full B0 scope. Failed/partial cases remain incomplete; no automatic rerun or cleanup.\n");
        return text.ToString();
    }
}
