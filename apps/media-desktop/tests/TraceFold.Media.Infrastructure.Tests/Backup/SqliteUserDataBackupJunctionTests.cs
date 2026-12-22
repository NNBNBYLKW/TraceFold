using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteUserDataBackupJunctionTests
{
    [Fact]
    public async Task Source_database_below_junction_is_rejected_before_destination_creation()
    {
        using TestDirectory root = TestDirectory.Create();
        string realSourceRoot = Path.Combine(root.Path, "real-source");
        string aliasRoot = Path.Combine(root.Path, "source-alias");
        string destinationParent = Path.Combine(root.Path, "destination");
        string realDatabase = Path.Combine(realSourceRoot, "media-desktop.db");
        Directory.CreateDirectory(realSourceRoot);
        Directory.CreateDirectory(destinationParent);
        await File.WriteAllTextAsync(
            realDatabase,
            "not opened by the reparse test",
            TestContext.Current.CancellationToken);

        try
        {
            JunctionResult junction = await CreateJunctionAsync(
                aliasRoot,
                realSourceRoot);
            if (!junction.Succeeded)
            {
                Assert.Skip(
                    "This host does not allow native directory junctions: "
                    + junction.Details);
            }

            Assert.True(
                File.GetAttributes(aliasRoot)
                    .HasFlag(FileAttributes.ReparsePoint));
            Assert.True(File.Exists(Path.Combine(aliasRoot, "media-desktop.db")));

            var service = new SqliteUserDataBackupService();
            UserDataBackupException exception =
                await Assert.ThrowsAsync<UserDataBackupException>(() =>
                    service.CreateAsync(
                        new UserDataBackupCreateRequest(
                            Path.Combine(aliasRoot, "media-desktop.db"),
                            aliasRoot,
                            destinationParent,
                            "junction-attempt",
                            UserDataBackupSourceSpaceState.LegacyUnassigned,
                            SourceSpaceId: null,
                            ProductVersion: "test-product",
                            AdditionalRoots: []),
                        TestContext.Current.CancellationToken));

            Assert.Equal(
                "backup.source_database_reparse",
                exception.Code);
            Assert.False(Directory.Exists(
                Path.Combine(destinationParent, "junction-attempt")));
            Assert.Empty(
                Directory.GetDirectories(destinationParent, "*.partial"));
        }
        finally
        {
            if (Directory.Exists(aliasRoot)
                && File.GetAttributes(aliasRoot)
                    .HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(aliasRoot, recursive: false);
            }

            Assert.True(Directory.Exists(realSourceRoot));
            Assert.True(File.Exists(realDatabase));
        }
    }

    private static async Task<JunctionResult> CreateJunctionAsync(
        string junctionPath,
        string targetPath)
    {
        string commandProcessor = Environment.GetEnvironmentVariable("ComSpec")
            ?? Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = commandProcessor,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(junctionPath);
        startInfo.ArgumentList.Add(targetPath);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "The junction process could not start.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(
            TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(
            TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        string output = await stdout;
        string error = await stderr;
        bool succeeded = process.ExitCode == 0
            && Directory.Exists(junctionPath)
            && File.GetAttributes(junctionPath)
                .HasFlag(FileAttributes.ReparsePoint);
        return new JunctionResult(
            succeeded,
            $"exit={process.ExitCode}; stdout={output.Trim()}; stderr={error.Trim()}");
    }

    private sealed record JunctionResult(bool Succeeded, string Details);
}
