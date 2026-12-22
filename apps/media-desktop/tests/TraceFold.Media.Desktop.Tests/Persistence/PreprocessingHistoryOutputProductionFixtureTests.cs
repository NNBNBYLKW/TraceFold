using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class PreprocessingHistoryOutputProductionFixtureTests
{
    [Fact]
    [Trait("Requires", "PreparedD4OutputFixture")]
    [Trait("Effects", "ReadOnlySqliteAndFileLease")]
    public async Task Prepared_fixture_resolves_same_name_outputs_through_production_chain()
    {
        string? enabled =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_PROBE");
        string? database =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_FIXTURE_DB");
        string? work =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_FIXTURE_WORK");
        string? targetText =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_TARGET_JOB");
        string? controlText =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_CONTROL_JOB");
        string? filename =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_FILENAME");
        string? expectedHash =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_SHA256");
        string? expectedBytesText =
            Environment.GetEnvironmentVariable(
                "TRACEFOLD_D4_OUTPUT_BYTES");
        string?[] fixtureValues =
        [
            database,
            work,
            targetText,
            controlText,
            filename,
            expectedHash,
            expectedBytesText
        ];
        bool anyFixtureValue = fixtureValues.Any(
            static value => !string.IsNullOrWhiteSpace(value));
        if (string.IsNullOrWhiteSpace(enabled) && !anyFixtureValue)
        {
            Assert.Skip(
                "Set TRACEFOLD_D4_OUTPUT_PROBE=1 plus the seven "
                + "TRACEFOLD_D4_OUTPUT_* fixture variables.");
        }

        Assert.True(
            StringComparer.Ordinal.Equals(enabled, "1"),
            "TRACEFOLD_D4_OUTPUT_PROBE must be exactly 1 "
            + "when any fixture variable is set.");
        Assert.False(
            string.IsNullOrWhiteSpace(database),
            "TRACEFOLD_D4_OUTPUT_FIXTURE_DB is required.");
        Assert.False(
            string.IsNullOrWhiteSpace(work),
            "TRACEFOLD_D4_OUTPUT_FIXTURE_WORK is required.");
        Assert.True(
            Guid.TryParse(targetText, out Guid targetJobId),
            "TRACEFOLD_D4_OUTPUT_TARGET_JOB is invalid.");
        Assert.True(
            Guid.TryParse(controlText, out Guid controlJobId),
            "TRACEFOLD_D4_OUTPUT_CONTROL_JOB is invalid.");
        Assert.False(
            string.IsNullOrWhiteSpace(filename),
            "TRACEFOLD_D4_OUTPUT_FILENAME is required.");
        Assert.True(
            expectedHash is { Length: 64 }
                && expectedHash.All(Uri.IsHexDigit),
            "TRACEFOLD_D4_OUTPUT_SHA256 is invalid.");
        Assert.True(
            long.TryParse(expectedBytesText, out long expectedBytes)
                && expectedBytes > 0,
            "TRACEFOLD_D4_OUTPUT_BYTES is invalid.");

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        var factory = new ReadOnlyDiagnosticDbContextFactory(
            new FixedPaths(database!, work!));
        (string relativePath, string lastWriteText) =
            await AssertPreparedAuthorityAsync(
            database!,
            work!,
            targetJobId,
            controlJobId,
            filename!,
            expectedHash!,
            expectedBytes,
            cancellationToken);
        string physicalPath = Path.Combine(work!, relativePath);
        Assert.True(File.Exists(physicalPath));
        Assert.Equal(expectedBytes, new FileInfo(physicalPath).Length);
        await using (FileStream physicalStream = File.OpenRead(physicalPath))
        {
            Assert.Equal(
                expectedHash!,
                Convert.ToHexString(
                    await SHA256.HashDataAsync(
                        physicalStream,
                        cancellationToken)));
        }
        DateTimeOffset actualLastWrite = new(
            DateTime.SpecifyKind(
                File.GetLastWriteTimeUtc(physicalPath),
                DateTimeKind.Utc));
        Assert.Equal(
            DateTimeOffset.Parse(
                lastWriteText,
                System.Globalization.CultureInfo.InvariantCulture),
            actualLastWrite);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(factory));
        try
        {
            PreprocessingHistoryRow target =
                Assert.IsType<PreprocessingHistoryRow>(
                    await history.FindByJobIdAsync(
                        targetJobId,
                        cancellationToken));
            PreprocessingHistoryRow control =
                Assert.IsType<PreprocessingHistoryRow>(
                    await history.FindByJobIdAsync(
                        controlJobId,
                        cancellationToken));
            PreprocessingHistoryOutput targetOutput =
                Assert.IsType<PreprocessingHistoryOutput>(
                    target.Output);
            PreprocessingHistoryOutput controlOutput =
                Assert.IsType<PreprocessingHistoryOutput>(
                    control.Output);
            Guid targetInbox =
                Assert.IsType<Guid>(target.InboxItemId);
            Guid controlInbox =
                Assert.IsType<Guid>(control.InboxItemId);
            Assert.True(targetOutput.IsValid);
            Assert.True(controlOutput.IsValid);

            var locator = new EfPreprocessingHistoryOutputLocationStore(
                factory);
            var shell = new CaptureShell();
            var opener = new WindowsPreprocessingHistoryOutputOpener(
                locator,
                shell,
                new ImmediateUiGate());
            PreprocessingHistoryOutputLocationRequest targetRequest =
                new(targetJobId, targetInbox, targetOutput);
            PreprocessingHistoryOutputLocationRequest controlRequest =
                new(controlJobId, controlInbox, controlOutput);

            await using (IPreprocessingHistoryOutputLocationLease lease =
                Assert.IsAssignableFrom<
                    IPreprocessingHistoryOutputLocationLease>(
                    await locator.TryAcquireAsync(
                        targetRequest,
                        cancellationToken)))
            {
                Assert.Equal(
                    filename!,
                    Path.GetFileName(lease.FilePath));
            }

            PreprocessingHistoryOutputOpenResult targetOpen =
                await opener.OpenAsync(
                    targetRequest,
                    static () => true,
                    cancellationToken);
            Assert.Equal(
                PreprocessingHistoryOutputOpenOutcome.HandedOff,
                targetOpen.Outcome);
            string targetPath = Assert.IsType<string>(shell.LastFile);
            string targetDirectory =
                Assert.IsType<string>(shell.LastDirectory);
            shell.Reset();

            PreprocessingHistoryOutputOpenResult controlOpen =
                await opener.OpenAsync(
                    controlRequest,
                    static () => true,
                    cancellationToken);
            Assert.Equal(
                PreprocessingHistoryOutputOpenOutcome.HandedOff,
                controlOpen.Outcome);
            string controlPath = Assert.IsType<string>(shell.LastFile);
            string controlDirectory =
                Assert.IsType<string>(shell.LastDirectory);

            Assert.Equal(filename!, Path.GetFileName(targetPath));
            Assert.Equal(filename!, Path.GetFileName(controlPath));
            Assert.NotEqual(targetDirectory, controlDirectory);
            Assert.Equal(
                Path.GetFullPath(
                    targetOutput.RelativePath,
                    work!),
                targetPath);
            Assert.Equal(
                Path.GetFullPath(
                    controlOutput.RelativePath,
                    work!),
                controlPath);

            PreprocessingHistoryOutputOpenResult invalid =
                await opener.OpenAsync(
                    targetRequest with
                    {
                        Output = targetOutput with
                        {
                            Size = checked(targetOutput.Size + 1)
                        }
                    },
                    static () => true,
                    cancellationToken);
            Assert.Equal(
                PreprocessingHistoryOutputOpenOutcome.Unavailable,
                invalid.Outcome);
            PreprocessingHistoryOutputOpenResult stale =
                await opener.OpenAsync(
                    targetRequest with
                    {
                        InboxItemId = controlInbox
                    },
                    static () => false,
                    cancellationToken);
            Assert.Equal(
                PreprocessingHistoryOutputOpenOutcome.Stale,
                stale.Outcome);

            await using FileStream stream = File.OpenRead(targetPath);
            string actualHash = Convert.ToHexString(
                await SHA256.HashDataAsync(
                    stream,
                    cancellationToken));
            Assert.Equal(expectedHash!, actualHash);
            Assert.Equal(expectedBytes, new FileInfo(targetPath).Length);
        }
        finally
        {
            await history.CloseForShutdownAsync(
                CancellationToken.None);
        }
    }

    private static async Task<(string RelativePath, string LastWriteText)>
        AssertPreparedAuthorityAsync(
        string database,
        string work,
        Guid targetJobId,
        Guid controlJobId,
        string filename,
        string expectedHash,
        long expectedBytes,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
SELECT job.status, job.active_inbox_item_id, job.inbox_item_id,
       plan.work_directory_relative_path, plan.output_filename,
       output.active_inbox_item_id, output.relative_path, output.size,
       output.last_write_time_utc, output.sha256, output.is_valid,
       settings.WorkDirectory
FROM processing_jobs AS job
JOIN processing_plans AS plan ON plan.id = job.plan_id
JOIN processed_outputs AS output ON output.job_id = job.id
JOIN inbox_items AS inbox ON inbox.id = job.inbox_item_id
CROSS JOIN app_settings AS settings
WHERE settings.Id = 1 AND job.id = $jobId
""";
        command.Parameters.AddWithValue(
            "$jobId",
            targetJobId.ToString("D").ToUpperInvariant());
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(
            await reader.ReadAsync(cancellationToken),
            "Prepared target output authority row is missing.");
        Assert.Equal("succeeded", reader.GetString(0));
        Assert.True(reader.IsDBNull(1));
        Guid inboxId = Guid.Parse(reader.GetString(2));
        string expectedRelative = Path.GetRelativePath(
            work,
            Path.Combine(
                work,
                ".tracefold",
                "processing",
                targetJobId.ToString("N"),
                filename));
        Assert.Equal(
            Path.Combine(
                ".tracefold",
                "processing",
                targetJobId.ToString("N")),
            reader.GetString(3),
            ignoreCase: true);
        Assert.Equal(filename, reader.GetString(4));
        Assert.Equal(inboxId.ToString(), reader.GetString(5));
        Assert.Equal(
            expectedRelative,
            reader.GetString(6),
            ignoreCase: true);
        Assert.Equal(expectedBytes, reader.GetInt64(7));
        Assert.Equal(expectedHash, reader.GetString(9));
        Assert.Equal(1, reader.GetInt64(10));
        Assert.Equal(Path.GetFullPath(work), Path.GetFullPath(reader.GetString(11)));
        string relativePath = reader.GetString(6);
        string lastWriteText = reader.GetString(8);
        await reader.DisposeAsync();

        await using var control = connection.CreateCommand();
        control.CommandText = "SELECT id FROM processing_jobs WHERE id = $jobId";
        control.Parameters.AddWithValue(
            "$jobId",
            controlJobId.ToString("D").ToUpperInvariant());
        Assert.NotNull(await control.ExecuteScalarAsync(cancellationToken));
        return (relativePath, lastWriteText);
    }

    private sealed class FixedPaths : IAppDataPathProvider
    {
        private readonly AppDataPaths _paths;

        public FixedPaths(string database, string work)
        {
            _paths = new AppDataPaths(
                Path.GetDirectoryName(database)!,
                Path.GetFullPath(database),
                Path.Combine(work, ".logs"),
                Path.GetFullPath(work));
        }

        public AppDataPaths GetPaths() => _paths;
    }

    private sealed class ImmediateUiGate : IUiWriteGate
    {
        private bool _accepting = true;

        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(_accepting);
            return new Lease(cancellationToken);
        }

        public void StopAccepting() => _accepting = false;

        private sealed class Lease(
            CancellationToken cancellationToken) :
            IMediaOperationLease
        {
            public CancellationToken CancellationToken { get; } =
                cancellationToken;

            public ValueTask DisposeAsync() =>
                ValueTask.CompletedTask;
        }
    }

    private sealed class CaptureShell : IPreprocessingHistoryOutputShell
    {
        public string? LastFile { get; private set; }

        public string? LastDirectory { get; private set; }

        public void Reset()
        {
            LastFile = null;
            LastDirectory = null;
        }

        public nint GetOwnerWindow() => 1;

        public Task<IPreprocessingHistoryOutputShellTarget?> ResolveAsync(
            string filePath,
            string directoryPath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<
                IPreprocessingHistoryOutputShellTarget?>(
                File.Exists(filePath) && Directory.Exists(directoryPath)
                    ? new Target(filePath, directoryPath)
                    : null);
        }

        public Task<bool> LaunchAsync(
            IPreprocessingHistoryOutputShellTarget target,
            nint ownerWindow,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ownerWindow == 0)
                return Task.FromResult(false);
            LastFile = target.FilePath;
            LastDirectory = target.DirectoryPath;
            return Task.FromResult(true);
        }

        private sealed record Target(
            string FilePath,
            string DirectoryPath) :
            IPreprocessingHistoryOutputShellTarget;
    }
}
