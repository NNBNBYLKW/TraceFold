using System.Diagnostics;
using TraceFold.Media.Infrastructure.Processes;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Processes;

// These Windows-native definitions are not a parent-crash fixture or OS proof.
[Trait("Requires", "WindowsNativeJob")]
public sealed class OwnedProcessJobTests
{
    [Fact]
    public async Task Closing_job_is_followed_by_observation_of_the_exact_owned_child_exit()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::Out.WriteLine('owned-ready'); [Console]::Out.Flush(); [void][Console]::ReadLine()" })
        {
            start.ArgumentList.Add(argument);
        }
        using var process = new Process { StartInfo = start };
        using OwnedProcessJob? job = OwnedProcessJob.CreateForCurrentPlatform();
        Assert.NotNull(job);
        bool started = false;
        Exception? primaryFailure = null;
        try
        {
            started = process.Start();
            Assert.True(started);
            job.Assign(process);
            Assert.Equal("owned-ready", await process.StandardOutput
                .ReadLineAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
            Assert.False(process.HasExited);

            job.Dispose();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            Assert.True(process.HasExited);
        }
        catch (Exception error)
        {
            primaryFailure = error;
            throw;
        }
        finally
        {
            try
            {
                if (started)
                {
                    if (!process.HasExited) { process.Kill(entireProcessTree: true); }
                    // Cleanup must still observe this exact owned child when the
                    // test token is already cancelled. Keep the same 15s bound.
                    if (!process.WaitForExit(15_000))
                    {
                        throw new TimeoutException("The owned child exit was not observed during cleanup.");
                    }
                }
            }
            catch (Exception cleanupFailure) when (primaryFailure is not null)
            {
                primaryFailure.Data["test.owned_child.cleanup_failure"] = cleanupFailure;
            }
        }
    }
}
