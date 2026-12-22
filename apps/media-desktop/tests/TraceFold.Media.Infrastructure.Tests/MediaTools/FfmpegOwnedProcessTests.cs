using TraceFold.Media.Application.Processing;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.MediaTools;

// Definitions only in this slice. The native/FFmpeg case needs a separately authorized run.
public sealed class FfmpegOwnedProcessTests
{
    [Fact]
    public async Task Precancelled_run_does_not_attempt_to_launch_placeholder_executables()
    {
        using TestDirectory root = TestDirectory.Create();
        File.WriteAllText(Path.Combine(root.Path, "ffmpeg.exe"), "not an executable");
        File.WriteAllText(Path.Combine(root.Path, "ffprobe.exe"), "not an executable");
        var tool = new FfmpegMediaTool(new BundledMediaToolLocator(new MediaToolOptions(root.Path)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.RunFfmpegAsync(
            new FfmpegRequest([], Path.Combine(root.Path, "output.mp4"), TimeSpan.FromSeconds(1)),
            new ThrowingProgress(), cancellation.Token));

        Assert.False(File.Exists(Path.Combine(root.Path, "output.mp4")));
    }

    [Fact]
    [Trait("Requires", "WindowsNativeFfmpeg")]
    public async Task Progress_failure_is_preserved_after_owned_writer_is_stopped()
    {
        using TestDirectory outputRoot = TestDirectory.Create();
        string output = Path.Combine(outputRoot.Path, "progress-failure.mp4");
        var tool = new FfmpegMediaTool(new BundledMediaToolLocator(
            new MediaToolOptions(@"C:\Program Files\ffmpeg\bin")));
        var progress = new ThrowingProgress();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var request = new FfmpegRequest(
            ["-nostdin", "-n", "-re", "-f", "lavfi", "-i", "testsrc=size=16x16:rate=1",
                "-t", "120", "-c:v", "mpeg4"],
            output, TimeSpan.FromSeconds(120));
        Task<FfmpegResult> run = tool.RunFfmpegAsync(request, progress, cancellation.Token);
        try
        {
            ProgressFailure failure = await Assert.ThrowsAsync<ProgressFailure>(
                () => run.WaitAsync(TimeSpan.FromSeconds(20), cancellation.Token));

            Assert.Same(progress.Failure, failure);
            Assert.Equal(true, failure.Data["processing.owned_process.exit_observed"]);
            Assert.True(File.Exists(output));
            using FileStream exclusive = new(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.CanWrite);
        }
        finally
        {
            cancellation.Cancel();
            // Observe the same owned operation on every assertion path. The test
            // never finds/kills another process or treats job disposal as exit.
            try { await run; }
            catch (Exception) { /* The run result or the preceding assertion already owns the failure. */ }
        }
    }

    private sealed class ProgressFailure : Exception { }

    private sealed class ThrowingProgress : IProgress<int>
    {
        public ProgressFailure Failure { get; } = new();
        public void Report(int value) => throw Failure;
    }
}
