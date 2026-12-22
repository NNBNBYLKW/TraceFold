using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Filesystem;

namespace TraceFold.Media.PerformanceProbe;

internal static class LayoutComparison
{
    internal const string Usage =
        "layout --workspace <absolute TraceFold root> --run-id <new-id> --scales 1000,10000 --iterations 5";

    internal static async Task<int> RunAsync(string[] args)
    {
        OwnedRun? run = null;
        string phase = "Parse";
        int? currentScale = null;
        string? currentLayout = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            var options = ProbeOptions.Parse(args, "layout");
            phase = "CreateOwnedLeaves";
            run = OwnedRun.Create(options);
            run.Json("layout-invocation.json", new
            {
                schemaVersion = 1,
                startedUtc = DateTimeOffset.UtcNow,
                arguments = args,
                cwd = Environment.CurrentDirectory,
                options,
                run.DataRoot,
                run.ReportRoot,
                run.CandidateRoot,
                run.Nonce,
                temp = Environment.GetEnvironmentVariable("TEMP"),
                tmp = Environment.GetEnvironmentVariable("TMP"),
                environment = Measurements.EnvironmentInfo(),
                totalTimeoutMinutes = 30,
                perOperationTimeoutMinutes = 2,
                scope =
                    "Same frozen-P4 LocalLibraryAvailabilityProbe.ProbeAsync over equal synthetic files laid out as one library root directory versus sixteen bucket directories. No product Host, catalog, database, decoder, user media or UI."
            });
            var before = run.BindInputs();
            run.Json("layout-input-files-before.json", before);

            var probe = new LocalLibraryAvailabilityProbe();
            var datasetRecords = new List<object>();
            var samples = new List<LayoutSample>();
            foreach (var scale in options.Scales)
            {
                phase = "PrepareLayouts";
                currentScale = scale;
                var scaleRoot = OwnedRun.Child(run.DataRoot, $"scale-{scale}");
                var flatLibrary = OwnedRun.Child(scaleRoot, "flat/library");
                var bucketLibrary = OwnedRun.Child(scaleRoot, "buckets/library");
                Directory.CreateDirectory(flatLibrary);
                Directory.CreateDirectory(bucketLibrary);
                var bucketDirectories = Enumerable.Range(0, 16)
                    .Select(index =>
                    {
                        var path = OwnedRun.Child(bucketLibrary, $"bucket-{index:D2}");
                        Directory.CreateDirectory(path);
                        return path;
                    })
                    .ToArray();

                var flatPaths = new string[scale];
                var bucketPaths = new string[scale];
                var contentHashLines = new List<string>(scale);
                for (var index = 1; index <= scale; index++)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var filename = $"item-{index:D6}.bin";
                    var content = Encoding.UTF8.GetBytes(
                        $"TraceFold B1 layout comparison v1; scale={scale}; item={index:D6}; identical bytes in both layouts.\n");
                    flatPaths[index - 1] = filename;
                    var bucket = (index - 1) % 16;
                    bucketPaths[index - 1] = $"bucket-{bucket:D2}/{filename}";
                    OwnedRun.WriteNew(
                        OwnedRun.Child(flatLibrary, flatPaths[index - 1]),
                        content);
                    OwnedRun.WriteNew(
                        OwnedRun.Child(bucketLibrary, bucketPaths[index - 1]),
                        content);
                    contentHashLines.Add(
                        $"{index:D6}\n{Convert.ToHexString(SHA256.HashData(content))}");
                }

                var contentHash = Sha256Lines(contentHashLines);
                datasetRecords.Add(new
                {
                    scale,
                    flat = new
                    {
                        root = flatLibrary,
                        returnedPlanCount = flatPaths.Length,
                        directoryCount = 1,
                        totalFiles = Directory.EnumerateFiles(
                            flatLibrary,
                            "*",
                            SearchOption.TopDirectoryOnly).Count(),
                        totalBytes = Directory.EnumerateFiles(
                                flatLibrary,
                                "*",
                                SearchOption.TopDirectoryOnly)
                            .Sum(path => new FileInfo(path).Length),
                        contentAggregateSha256 = contentHash
                    },
                    buckets = new
                    {
                        root = bucketLibrary,
                        returnedPlanCount = bucketPaths.Length,
                        directoryCount = bucketDirectories.Length,
                        totalFiles = Directory.EnumerateFiles(
                            bucketLibrary,
                            "*",
                            SearchOption.AllDirectories).Count(),
                        totalBytes = Directory.EnumerateFiles(
                                bucketLibrary,
                                "*",
                                SearchOption.AllDirectories)
                            .Sum(path => new FileInfo(path).Length),
                        contentAggregateSha256 = contentHash
                    }
                });

                run.CheckBudget();
                phase = "WarmupAndAlternatingMeasurement";
                foreach (var layout in new[] { "flat", "buckets" })
                {
                    currentLayout = layout;
                    await ExecuteAndValidateAsync(
                        probe,
                        scale,
                        layout,
                        layout == "flat" ? flatLibrary : bucketLibrary,
                        layout == "flat" ? flatPaths : bucketPaths,
                        stop.Token);
                }

                var orders = new[]
                {
                    new[] { "flat", "buckets" },
                    new[] { "buckets", "flat" },
                    new[] { "flat", "buckets" },
                    new[] { "buckets", "flat" },
                    new[] { "flat", "buckets" }
                };
                for (var iteration = 1; iteration <= options.Iterations; iteration++)
                {
                    foreach (var layout in orders[iteration - 1])
                    {
                        currentLayout = layout;
                        var result = await MeasureOnceAsync(
                            probe,
                            scale,
                            layout,
                            iteration,
                            layout == "flat" ? flatLibrary : bucketLibrary,
                            layout == "flat" ? flatPaths : bucketPaths,
                            stop.Token);
                        samples.Add(result);
                        Measurements.Append(run, "layout-samples.jsonl", result);
                    }
                }
            }

            phase = "PostInputBinding";
            var after = run.BindInputs();
            run.Json("layout-input-files-after.json", after);
            if (!before.SequenceEqual(after))
                throw new InvalidDataException("Input file drift; layout comparison is invalidated.");
            run.Json("layout-dataset.json", datasetRecords);

            var summaries = samples
                .GroupBy(sample => (sample.Scale, sample.Layout))
                .Select(group =>
                {
                    var ordered = group
                        .Select(sample => sample.ElapsedMs)
                        .Order()
                        .ToArray();
                    return new LayoutSummary(
                        group.Key.Scale,
                        group.Key.Layout,
                        ordered.Length,
                        group.First().ReturnedCount,
                        group.All(sample => sample.AllAvailable),
                        ordered[ordered.Length / 2],
                        ordered[(int)Math.Ceiling(0.95 * ordered.Length) - 1],
                        Median(group.Select(
                            sample => sample.ManagedAllocatedApproxDeltaBytes)));
                })
                .OrderBy(item => item.Scale)
                .ThenBy(item => item.Layout, StringComparer.Ordinal)
                .ToArray();
            var budget = run.CheckBudget();
            const string status = "LayoutComparisonObserved_NoThresholds_NotFullB1";
            run.Json("layout-results.json", new
            {
                schemaVersion = 1,
                status,
                completedUtc = DateTimeOffset.UtcNow,
                selectedScales = options.Scales,
                iterationsPerLayout = options.Iterations,
                alternatingOrders = new[]
                {
                    "flat,buckets",
                    "buckets,flat",
                    "flat,buckets",
                    "buckets,flat",
                    "flat,buckets"
                },
                sampleCount = samples.Count,
                summaries,
                inputDrift = false,
                accountedBytesIncludingCandidateBeforeFinalReport = budget.Bytes,
                accountedFilesIncludingCandidateBeforeFinalReport = budget.Files,
                interpretation =
                    "Synthetic warm process-local comparison only. Root versus sixteen-bucket layout and allocation observations do not by themselves establish that the B0 fixture represents every ordinary managed library or a UI/end-to-end product result."
            });
            run.Markdown("layout-summary.md", Markdown(status, summaries));
            run.CheckBudget();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                status,
                dataRoot = run.DataRoot,
                reportRoot = run.ReportRoot,
                measuredSamples = samples.Count,
                summaries
            }));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(
                $"{phase}: {error.GetType().Name}: {error.Message}");
            if (run is not null)
            {
                try
                {
                    run.Json("layout-first-failure.json", new
                    {
                        schemaVersion = 1,
                        failedUtc = DateTimeOffset.UtcNow,
                        phase,
                        currentScale,
                        currentLayout,
                        exception = error.ToString(),
                        status = "FailedOrCancelled_PartialEvidenceRetained",
                        cleanup =
                            "None; the owned synthetic and report leaves are preserved; no automatic retry."
                    });
                    Console.Error.WriteLine(
                        "Evidence retained: " + run.ReportRoot);
                }
                catch (Exception reportError)
                {
                    Console.Error.WriteLine(
                        "Failure report also failed: " + reportError);
                }
            }
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static async Task ExecuteAndValidateAsync(
        LocalLibraryAvailabilityProbe probe,
        int scale,
        string layout,
        string root,
        IReadOnlyList<string> relativePaths,
        CancellationToken cancellationToken)
    {
        using var call =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        call.CancelAfter(TimeSpan.FromMinutes(2));
        var results = await probe.ProbeAsync(
            root,
            relativePaths,
            call.Token);
        Validate(scale, layout, relativePaths.Count, results);
    }

    private static async Task<LayoutSample> MeasureOnceAsync(
        LocalLibraryAvailabilityProbe probe,
        int scale,
        string layout,
        int iteration,
        string root,
        IReadOnlyList<string> relativePaths,
        CancellationToken cancellationToken)
    {
        var before = HostSnapshot.Capture();
        var started = Stopwatch.GetTimestamp();
        using var call =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        call.CancelAfter(TimeSpan.FromMinutes(2));
        IReadOnlyList<LibraryAssetAvailability> results;
        try
        {
            results = await probe.ProbeAsync(
                root,
                relativePaths,
                call.Token);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                $"{scale}/{layout}/iteration-{iteration} failed.",
                error);
        }
        var elapsedTicks = Stopwatch.GetTimestamp() - started;
        var after = HostSnapshot.Capture();
        var availableCount = results.Count(
            result => result == LibraryAssetAvailability.Available);
        if (results.Count != relativePaths.Count
            || availableCount != relativePaths.Count)
        {
            throw new InvalidDataException(
                $"{scale}/{layout}: returned {results.Count}, available {availableCount}, expected {relativePaths.Count}.");
        }
        return new LayoutSample(
            scale,
            layout,
            iteration,
            elapsedTicks * 1000d / Stopwatch.Frequency,
            elapsedTicks,
            results.Count,
            availableCount,
            availableCount == results.Count,
            before,
            after,
            after.ManagedAllocatedApproxBytes
                - before.ManagedAllocatedApproxBytes,
            after.Gen0 - before.Gen0,
            after.Gen1 - before.Gen1,
            after.Gen2 - before.Gen2);
    }

    private static void Validate(
        int scale,
        string layout,
        int expected,
        IReadOnlyList<LibraryAssetAvailability> results)
    {
        var available = results.Count(
            result => result == LibraryAssetAvailability.Available);
        if (results.Count != expected || available != expected)
        {
            throw new InvalidDataException(
                $"{scale}/{layout}: correctness preflight returned {results.Count}, available {available}, expected {expected}.");
        }
    }

    private static string Sha256Lines(IEnumerable<string> lines)
    {
        var text = string.Join('\n', lines) + "\n";
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static double Median(IEnumerable<long> values)
    {
        var ordered = values.Order().ToArray();
        return ordered[ordered.Length / 2];
    }

    private static string Markdown(
        string status,
        IEnumerable<LayoutSummary> summaries)
    {
        var text = new StringBuilder(
            "# Library layout comparison\n\n");
        text.Append("Status: ").Append(status).Append("\n\n");
        text.Append(
            "| Scale | Layout | Returned | n | All Available | Median ms | p95 ms | Median allocated delta |\n");
        text.Append(
            "| --- | --- | --- | --- | --- | --- | --- | --- |\n");
        foreach (var item in summaries)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"| {item.Scale} | {item.Layout} | {item.ReturnedCount} | {item.N} | {item.AllAvailable} | {item.MedianMs:F3} | {item.P95Ms:F3} | {item.AllocatedDeltaMedianBytes} |\n");
        }
        text.Append(
                "\nBoth layouts contain the same file count, file contents and leaf names; only the directory shape differs: one library root directory versus sixteen bucket directories. Each scale had one untimed warmup per layout and then five measured passes in alternating F/B, B/F, F/B, B/F, F/B order.\n\n")
            .Append(
                "Managed allocation is whole-process approximate allocation delta and includes runner/oracle overhead; native allocation is excluded. No threshold or product-wide/UI claim is made. This synthetic comparison helps decide whether the sixteen-bucket B0 fixture can stand in for the ordinary root-direct library shape; it does not replace real catalog/UI observation.\n");
        return text.ToString();
    }

    private sealed record LayoutSample(
        int Scale,
        string Layout,
        int Iteration,
        double ElapsedMs,
        long StopwatchTicks,
        int ReturnedCount,
        int AvailableCount,
        bool AllAvailable,
        HostSnapshot Before,
        HostSnapshot After,
        long ManagedAllocatedApproxDeltaBytes,
        int Gen0Delta,
        int Gen1Delta,
        int Gen2Delta);

    private sealed record LayoutSummary(
        int Scale,
        string Layout,
        int N,
        int ReturnedCount,
        bool AllAvailable,
        double MedianMs,
        double P95Ms,
        double AllocatedDeltaMedianBytes);
}
