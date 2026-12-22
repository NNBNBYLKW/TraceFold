using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.PerformanceProbe;

internal static class Program
{
    private const string Usage = "TraceFold.Media.PerformanceProbe run --workspace <absolute TraceFold root> --run-id <new-id> --scales 1000,10000 --iterations 5 | layout --workspace <absolute TraceFold root> --run-id <new-id> --scales 1000,10000 --iterations 5 | library-pages --database <absolute-existing-db> --library-root <absolute-existing-dir> --result <absolute-new-json> --page-size <1..200>";

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] is "--help" or "-h") { Console.WriteLine(Usage); return 0; }
        if (args.Length > 0 && args[0] == "library-pages")
            return await LibraryPageComparison.RunAsync(args);
        if (args.Length > 0 && args[0] == "layout")
            return await LayoutComparison.RunAsync(args);
        OwnedRun? run = null;
        var measurements = new List<CaseMeasurement>();
        var datasets = new List<PreparedDataset>();
        string phase = "Parse"; string? currentCase = null; int? currentScale = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            var options = ProbeOptions.Parse(args);
            phase = "CreateOwnedLeaves";
            run = OwnedRun.Create(options);
            run.Json("invocation.json", new { schemaVersion = 1, startedUtc = DateTimeOffset.UtcNow, arguments = args,
                cwd = Environment.CurrentDirectory, options, run.DataRoot, run.ReportRoot, run.CandidateRoot, run.Nonce,
                temp = Environment.GetEnvironmentVariable("TEMP"), tmp = Environment.GetEnvironmentVariable("TMP"),
                environment = Measurements.EnvironmentInfo(), totalTimeoutMinutes = 30, perOperationTimeoutMinutes = 2,
                scope = "Synthetic core metadata/read availability only. No product Host/catalog/user DB/decoder/UI.",
                git = "Unknown_NotInvoked; source/binary byte hashes used instead" });
            var before = run.BindInputs(); run.Json("input-files-before.json", before);
            var binaries = new[] { typeof(Program).Assembly, typeof(MediaDesktopDbContext).Assembly,
                typeof(LibraryQueryService).Assembly, typeof(TraceFold.Media.Domain.Metadata.TaxonomyKind).Assembly,
                typeof(SqliteConnection).Assembly, typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly };
            run.Json("binary-inputs.json", binaries.Select(a => new { identity = a.FullName,
                informationalVersion = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "Unknown",
                absolutePath = a.Location, bytes = new FileInfo(a.Location).Length,
                sha256 = OwnedRun.Binding(Path.GetDirectoryName(a.Location)!, a.Location).Sha256 }).ToArray());
            if (run.CheckBudget().Bytes + 64L * 1024 * 1024 > OwnedRun.GeneratedByteLimit)
                throw new IOException("Candidate/report footprint leaves less than 64 MiB preparation headroom under the 100 MiB total budget.");

            // All preparation and correctness across both scales complete before the first measured case.
            foreach (var scale in options.Scales)
            {
                phase = "PrepareDataset"; currentScale = scale;
                datasets.Add(await DatasetBuilder.CreateAsync(run, scale, stop.Token));
            }
            var cases = datasets.SelectMany(BaselineCases.Create).ToArray();
            run.Json("case-plan.json", cases.Select(c => c.Expectation).ToArray());
            foreach (var item in cases)
            {
                phase = "CorrectnessPreflight"; currentScale = item.Scale; currentCase = item.Name;
                await Measurements.PreflightAsync(run, item, stop.Token);
            }
            if (run.CheckBudget().Bytes + 8L * 1024 * 1024 > OwnedRun.GeneratedByteLimit)
                throw new IOException("Insufficient 8 MiB headroom for bounded measurement evidence; no timing started.");
            foreach (var item in cases)
            {
                phase = "OneWarmupAndFiveRepeats"; currentScale = item.Scale; currentCase = item.Name;
                measurements.Add(await Measurements.MeasureAsync(run, item, options.Iterations, stop.Token));
            }
            phase = "PostSourceBinding";
            var after = run.BindInputs(); run.Json("input-files-after.json", after);
            if (!before.SequenceEqual(after)) throw new InvalidDataException("Input file drift; observations are invalidated, not a valid bound baseline.");
            var budget = run.CheckBudget();
            const string status = "CoreCasesObserved_NoThresholds_NotFullB0";
            run.Json("results.json", new { schemaVersion = 1, status, completedUtc = DateTimeOffset.UtcNow,
                selectedScales = options.Scales, bothRequiredScalesObserved = options.Scales.SequenceEqual(new[] { 1000, 10000 }),
                preparation = datasets.Select(d => d.Preparation), measurements, inputDrift = false,
                accountedBytesIncludingCandidateBeforeFinalReport = budget.Bytes, accountedFilesIncludingCandidateBeforeFinalReport = budget.Files,
                statistics = "Five raw repetitions; median=third sorted value; p95 nearest-rank=max of five, small n, no thresholds",
                fullB0 = "Incomplete: UI startup/scrolling/thumbnails/comics/software-directory/multi-space and other planned scopes remain unmeasured" });
            run.Markdown("summary.md", Measurements.Summary(status, measurements));
            run.CheckBudget();
            Console.WriteLine(JsonSerializer.Serialize(new { status, dataRoot = run.DataRoot, reportRoot = run.ReportRoot, measuredCases = measurements.Count }));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"{phase}: {error.GetType().Name}: {error.Message}");
            if (run is not null)
            {
                try
                {
                    run.Json("first-failure.json", new { schemaVersion = 1, failedUtc = DateTimeOffset.UtcNow,
                        phase, currentScale, currentCase, exception = error.ToString(), completedCases = measurements,
                        preparedDatasets = datasets.Select(d => d.Preparation), status = "FailedOrCancelled_PartialEvidenceRetained",
                        incompleteSampleEvidence = "samples.jsonl / correctness.jsonl retain already written entries; no fabricated remaining results",
                        cleanup = "None; all owned leaves preserved; no automatic retry" });
                    run.Markdown("failure-summary.md", Measurements.Summary("FailedOrCancelled_PartialEvidenceRetained", measurements, error.Message));
                    Console.Error.WriteLine("Evidence retained: " + run.ReportRoot);
                }
                catch (Exception reportError) { Console.Error.WriteLine("Failure report also failed: " + reportError); }
            }
            return 1;
        }
        finally { Console.CancelKeyPress -= handler; }
    }
}
