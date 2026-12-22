using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Infrastructure.Processes;

namespace TraceFold.Media.Infrastructure.MediaTools;

public sealed class FfmpegMediaTool(BundledMediaToolLocator locator) : IMediaTool
{
    private static readonly TimeSpan AvailabilityTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReaderCleanupTimeout = TimeSpan.FromSeconds(2);

    public async Task<MediaToolAvailability> CheckAvailabilityAsync(
        CancellationToken cancellationToken)
    {
        MediaToolLocation? location = locator.TryResolve();
        if (location is null)
        {
            return new MediaToolAvailability(
                Available: false,
                Version: null,
                ErrorCode: "processing.tool_missing");
        }

        try
        {
            CapturedProcess result = await RunCapturedAsync(
                location.FfmpegPath,
                ["-version"],
                AvailabilityTimeout,
                cancellationToken);
            string? version = result.StandardOutput
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(version)
                ? new MediaToolAvailability(true, version, null)
                : new MediaToolAvailability(
                    false,
                    null,
                    "processing.tool_unavailable");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is TimeoutException
            or Win32Exception
            or InvalidOperationException
            or IOException)
        {
            return new MediaToolAvailability(
                false,
                null,
                "processing.tool_unavailable");
        }
    }

    public async Task<MediaProbeResult> ProbeAsync(
        string trustedPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(trustedPath)
            || !Path.IsPathFullyQualified(trustedPath))
        {
            throw new MediaToolException(
                "processing.probe_failed",
                string.Empty,
                isRetryable: false);
        }

        MediaToolLocation location = RequireLocation();
        try
        {
            CapturedProcess result = await RunCapturedAsync(
                location.FfprobePath,
                [
                    "-v", "error",
                    "-print_format", "json",
                    "-show_streams",
                    "-show_format",
                    trustedPath
                ],
                ProbeTimeout,
                cancellationToken);
            if (result.ExitCode != 0)
            {
                throw new MediaToolException(
                    "processing.probe_failed",
                    result.DiagnosticTail);
            }

            return FfprobeJsonParser.Parse(result.StandardOutput);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw new MediaToolException(
                "processing.probe_timeout",
                string.Empty);
        }
        catch (MediaToolException)
        {
            throw;
        }
        catch (Exception error) when (error is Win32Exception
            or InvalidOperationException
            or IOException)
        {
            throw new MediaToolException(
                "processing.probe_failed",
                string.Empty);
        }
    }

    public async Task<FfmpegResult> RunFfmpegAsync(
        FfmpegRequest request,
        IProgress<int> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        MediaToolLocation location = RequireLocation();
        var startInfo = new ProcessStartInfo
        {
            FileName = location.FfmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add("-progress");
        startInfo.ArgumentList.Add("pipe:1");
        startInfo.ArgumentList.Add("-nostats");
        startInfo.ArgumentList.Add(request.OutputPath);

        using var process = new Process { StartInfo = startInfo };
        var diagnostics = new TailBuffer();
        var parser = new FfmpegProgressParser(request.ExpectedDuration);
        using OwnedProcessJob? job = await StartContainedAsync(process, mapLaunchFailure: true);
        Task? stdout = null;
        Task? stderr = null;
        try
        {
            using CancellationTokenRegistration registration = cancellationToken.Register(
                static state => TryKill((Process)state!), process);
            stdout = ReadProgressAsync(process, parser, progress);
            stderr = ReadDiagnosticsAsync(process.StandardError, diagnostics);
            await WaitForProcessAndReadersAsync(process, stdout, stderr, cancellationToken);
        }
        catch (Exception error)
        {
            await StopAndObserveAsync(process, job, error, stdout, stderr);
            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new MediaToolException(
                "processing.ffmpeg_failed",
                diagnostics.Value);
        }

        return new FfmpegResult(process.ExitCode, diagnostics.Value);
    }

    private MediaToolLocation RequireLocation() =>
        locator.TryResolve()
        ?? throw new MediaToolException(
            "processing.tool_missing",
            string.Empty,
            isRetryable: false);

    private static async Task<CapturedProcess> RunCapturedAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = startInfo };
        using OwnedProcessJob? job = await StartContainedAsync(process);
        Task<string>? stdout = null;
        Task? stderr = null;
        var diagnostics = new TailBuffer();
        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            using CancellationTokenRegistration registration = timeoutSource.Token.Register(
                static state => TryKill((Process)state!), process);
            stdout = process.StandardOutput.ReadToEndAsync();
            stderr = ReadDiagnosticsAsync(process.StandardError, diagnostics);
            await WaitForProcessAndReadersAsync(process, stdout, stderr, timeoutSource.Token);
        }
        catch (Exception error)
        {
            await StopAndObserveAsync(process, job, error, stdout, stderr);
            if (error is OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(error.Message, error, cancellationToken);
                }
                throw new TimeoutException("The media tool timed out.", error);
            }
            throw;
        }

        return new CapturedProcess(
            process.ExitCode,
            await stdout!,
            diagnostics.Value);
    }

    private static async Task<OwnedProcessJob?> StartContainedAsync(
        Process process,
        bool mapLaunchFailure = false)
    {
        OwnedProcessJob? job = null;
        bool started = false;
        try
        {
            job = OwnedProcessJob.CreateForCurrentPlatform();
            started = process.Start();
            if (!started)
            {
                throw new InvalidOperationException("The media tool did not start.");
            }
            // No await, notification or stream processing between Start and Assign.
            job?.Assign(process);
            return job;
        }
        catch (Exception error)
        {
            if (started)
            {
                await StopAndObserveAsync(process, job, error);
            }
            job?.Dispose();
            if (mapLaunchFailure && (error is Win32Exception or InvalidOperationException))
            {
                var failure = new MediaToolException("processing.tool_unavailable", string.Empty, isRetryable: false);
                failure.Data["processing.owned_process.launch_failure"] = error;
                throw failure;
            }
            throw;
        }
    }

    private static async Task ReadProgressAsync(
        Process process,
        FfmpegProgressParser parser,
        IProgress<int> progress)
    {
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            int? update = parser.Accept(line);
            if (update.HasValue)
            {
                progress.Report(update.Value);
            }
        }
    }

    private static async Task ReadDiagnosticsAsync(
        StreamReader reader,
        TailBuffer diagnostics)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            diagnostics.AppendLine(line);
        }
    }

    private static async Task WaitForProcessAndReadersAsync(
        Process process,
        Task stdout,
        Task stderr,
        CancellationToken cancellationToken)
    {
        // Observe an individual reader failure immediately: a failed progress
        // callback must not leave the writer blocked on its now-undrained pipe.
        var pending = new List<Task>
        {
            process.WaitForExitAsync(CancellationToken.None), stdout, stderr
        };
        while (pending.Count > 0)
        {
            Task completed = await Task.WhenAny(pending).WaitAsync(cancellationToken);
            await completed;
            pending.Remove(completed);
        }
    }

    private static async Task StopAndObserveAsync(
        Process process,
        OwnedProcessJob? job,
        Exception primaryFailure,
        Task? stdout = null,
        Task? stderr = null)
    {
        TryKill(process, primaryFailure);
        try
        {
            // Root exit is observed on the same held Process without a timeout
            // or caller cancellation; closing a job alone is not exit evidence.
            await process.WaitForExitAsync(CancellationToken.None);
            primaryFailure.Data["processing.owned_process.exit_observed"] = true;
        }
        catch (Exception cleanupFailure)
        {
            primaryFailure.Data["processing.owned_process.exit_observed"] = false;
            primaryFailure.Data["processing.owned_process.exit_observation_failure"] = cleanupFailure;
        }

        // The root wait above precedes handle closure. Any assigned descendants
        // are also asked to stop; this is not proof of whole-tree quiescence.
        job?.Dispose();
        Task[] readers = new[] { stdout, stderr }.OfType<Task>().ToArray();
        try
        {
            await Task.WhenAll(readers).WaitAsync(ReaderCleanupTimeout);
        }
        catch (Exception cleanupFailure)
        {
            primaryFailure.Data["processing.owned_process.reader_cleanup_failure"] = cleanupFailure;
            DisposeReaderSafely(process, standardError: false, primaryFailure);
            DisposeReaderSafely(process, standardError: true, primaryFailure);
            foreach (Task reader in readers)
            {
                _ = reader.ContinueWith(static completed => _ = completed.Exception,
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted
                        | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private static void DisposeReaderSafely(Process process, bool standardError, Exception primaryFailure)
    {
        try
        {
            (standardError ? process.StandardError : process.StandardOutput).Dispose();
        }
        catch (Exception cleanupFailure)
        {
            primaryFailure.Data["processing.owned_process.stream_dispose_failure"] = cleanupFailure;
        }
    }

    private static void TryKill(Process process, Exception? primaryFailure = null)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error)
        {
            // Exit races are expected while cancellation is being observed.
            if (primaryFailure is not null)
            {
                primaryFailure.Data["processing.owned_process.kill_failure"] = error;
            }
        }
    }

    private sealed record CapturedProcess(
        int ExitCode,
        string StandardOutput,
        string DiagnosticTail);

    private sealed class TailBuffer
    {
        private const int MaximumCharacters = 32 * 1024;
        private readonly StringBuilder value = new(MaximumCharacters);

        public string Value => value.ToString();

        public void AppendLine(string line)
        {
            value.AppendLine(line);
            if (value.Length > MaximumCharacters)
            {
                value.Remove(0, value.Length - MaximumCharacters);
            }
        }
    }
}
