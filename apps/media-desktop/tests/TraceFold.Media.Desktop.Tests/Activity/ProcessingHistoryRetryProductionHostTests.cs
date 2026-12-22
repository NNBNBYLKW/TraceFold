using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Composition;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class ProcessingHistoryRetryProductionHostTests
{
    private const string ProbeVariable =
        "TRACEFOLD_D4_RETRY_HOST_PROBE";
    private const string SandboxVariable =
        "TRACEFOLD_D4_RETRY_HOST_SANDBOX";
    private const string NamespaceVariable =
        "TRACEFOLD_D4_RETRY_HOST_NAMESPACE";
    private const string UserScopeVariable =
        "TRACEFOLD_D4_RETRY_HOST_USER_SCOPE";
    private const string LegacyRootVariable =
        "TRACEFOLD_D4_RETRY_HOST_LEGACY_ROOT";
    private const string DatabaseVariable =
        "TRACEFOLD_D4_RETRY_HOST_DATABASE";
    private const string WorkVariable =
        "TRACEFOLD_D4_RETRY_HOST_WORK";
    private const string ToolRootVariable =
        "TRACEFOLD_D4_RETRY_HOST_TOOL_ROOT";
    private const string TargetJobVariable =
        "TRACEFOLD_D4_RETRY_HOST_TARGET_JOB";
    private const string ControlJobVariable =
        "TRACEFOLD_D4_RETRY_HOST_CONTROL_JOB";

    [Fact]
    [Trait("Requires", "PreparedD4ExactRetryHost")]
    [Trait("Effects", "OwnedNativeFilesystemSqliteProcessingQueueWrite")]
    public async Task Production_build_host_retries_one_exact_off_page_failure()
    {
        string? enabled = Environment.GetEnvironmentVariable(
            ProbeVariable);
        string? sandbox = Environment.GetEnvironmentVariable(
            SandboxVariable);
        string? namespaceDirectory = Environment.GetEnvironmentVariable(
            NamespaceVariable);
        string? userScope = Environment.GetEnvironmentVariable(
            UserScopeVariable);
        string? legacyRoot = Environment.GetEnvironmentVariable(
            LegacyRootVariable);
        string? database = Environment.GetEnvironmentVariable(
            DatabaseVariable);
        string? work = Environment.GetEnvironmentVariable(
            WorkVariable);
        string? toolRoot = Environment.GetEnvironmentVariable(
            ToolRootVariable);
        string? targetText = Environment.GetEnvironmentVariable(
            TargetJobVariable);
        string? controlText = Environment.GetEnvironmentVariable(
            ControlJobVariable);
        if (!StringComparer.Ordinal.Equals(enabled, "1")
            || string.IsNullOrWhiteSpace(sandbox)
            || string.IsNullOrWhiteSpace(namespaceDirectory)
            || string.IsNullOrWhiteSpace(userScope)
            || string.IsNullOrWhiteSpace(legacyRoot)
            || string.IsNullOrWhiteSpace(database)
            || string.IsNullOrWhiteSpace(work)
            || string.IsNullOrWhiteSpace(toolRoot)
            || string.IsNullOrWhiteSpace(targetText)
            || string.IsNullOrWhiteSpace(controlText))
        {
            Assert.Skip(
                "Set TRACEFOLD_D4_RETRY_HOST_PROBE=1 and the prepared "
                + "TRACEFOLD_D4_RETRY_HOST_* variables.");
        }

        Assert.True(Path.IsPathFullyQualified(sandbox));
        Assert.True(Path.IsPathFullyQualified(namespaceDirectory));
        Assert.True(Path.IsPathFullyQualified(legacyRoot));
        Assert.True(Path.IsPathFullyQualified(database));
        Assert.True(Path.IsPathFullyQualified(work));
        Assert.True(Path.IsPathFullyQualified(toolRoot));
        Assert.True(File.Exists(database));
        Assert.True(Directory.Exists(toolRoot));
        Assert.True(
            Guid.TryParseExact(targetText, "D", out Guid targetJobId));
        Assert.True(
            Guid.TryParseExact(controlText, "D", out Guid controlJobId));
        Assert.NotEqual(targetJobId, controlJobId);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        var paths = new AppDataPaths(
            legacyRoot,
            database,
            Path.Combine(legacyRoot, "logs"),
            work);
        var preferences = new UiPreferencesRuntime(
            new SessionUiPreferencesStore(paths));
        InstallProductionTools(toolRoot);
        ILegacyStartupSession? session = null;
        IHost? host = null;
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.Equal(userScope, identity.User?.Value);
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(namespaceDirectory, userScope),
                new Win32RootIdentityResolver(),
                Guid.NewGuid());
            session = await coordinator.BeginLegacyStartupAsync(
                legacyRoot,
                cancellationToken);
            host = DesktopCompositionRoot.BuildHost(
                paths,
                coordinator,
                session,
                preferences,
                uiDispatcher: new ImmediateTestUiDispatcher());

            IStartupCoordinator startup =
                host.Services.GetRequiredService<IStartupCoordinator>();
            await startup.InitializeAsync(cancellationToken);
            Assert.Equal(StartupState.Ready, startup.Current.State);

            IPreprocessingHistoryService history =
                host.Services.GetRequiredService<
                    IPreprocessingHistoryService>();
            Assert.IsType<PreprocessingHistoryService>(history);
            Assert.IsType<ProcessingCommandService>(
                host.Services.GetRequiredService<
                    IProcessingHistoryRetryCommand>());

            PreprocessingHistoryPage initialPage =
                await history.ReadPageAsync(
                    new PreprocessingHistoryPageRequest(
                        StateFilter: null),
                    cancellationToken);
            Assert.Equal(50, initialPage.Rows.Count);
            Assert.DoesNotContain(
                initialPage.Rows,
                row => row.JobId == targetJobId);
            Assert.DoesNotContain(
                initialPage.Rows,
                row => row.JobId == controlJobId);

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
            Assert.True(target.RetryEligible);
            Assert.True(control.RetryEligible);
            Assert.True(target.InboxItemId.HasValue);
            Assert.True(control.InboxItemId.HasValue);
            Guid targetInboxItemId = target.InboxItemId.Value;
            Guid controlInboxItemId = control.InboxItemId.Value;
            Assert.NotEqual(targetInboxItemId, controlInboxItemId);
            Assert.Equal(
                1,
                await CountJobsAsync(
                    database,
                    targetInboxItemId,
                    cancellationToken));
            Assert.Equal(
                1,
                await CountJobsAsync(
                    database,
                    controlInboxItemId,
                    cancellationToken));

            ShellViewModel shell =
                host.Services.GetRequiredService<ShellViewModel>();
            shell.SelectedPageKey = "activity";
            ActivityPageViewModel viewModel =
                host.Services.GetRequiredService<ActivityPageViewModel>();
            viewModel.ResumeForNavigation();
            string generalHistoryStatusBefore =
                viewModel.HistoryStatusMessage;
            viewModel.HistoryJobLookupIdText =
                targetJobId.ToString("D").ToLowerInvariant();
            await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(
                null);
            PreprocessingHistoryRowViewModel exact =
                Assert.Single(viewModel.HistoryJobLookupRows);
            Assert.Equal(targetJobId, exact.Source.JobId);
            Assert.True(exact.CanRetry);

            await viewModel.RetryHistoryLookupAsync(
                exact,
                cancellationToken);

            PreprocessingHistoryRowViewModel retainedExact =
                Assert.Single(viewModel.HistoryJobLookupRows);
            Assert.False(retainedExact.CanRetry);
            Assert.Equal(
                generalHistoryStatusBefore,
                viewModel.HistoryStatusMessage);
            Match newJob = Regex.Match(
                viewModel.HistoryJobLookupStatusMessage,
                "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-"
                + "[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-"
                + "[0-9a-fA-F]{12}",
                RegexOptions.CultureInvariant);
            Assert.True(
                newJob.Success,
                viewModel.HistoryJobLookupStatusMessage);
            Guid newJobId = Guid.Parse(newJob.Value);
            Assert.NotEqual(targetJobId, newJobId);

            PreprocessingHistoryRow newAttempt =
                Assert.IsType<PreprocessingHistoryRow>(
                    await history.FindByJobIdAsync(
                        newJobId,
                        cancellationToken));
            Assert.Equal(targetInboxItemId, newAttempt.InboxItemId);
            Assert.Equal(target.Attempt + 1, newAttempt.Attempt);
            Assert.False(newAttempt.RetryEligible);
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Visible,
                viewModel.HistoryJobLookupNewJobVisibility);
            Assert.Contains(
                newJobId.ToString("D"),
                viewModel.HistoryJobLookupNewJobActionLabel);
            Assert.True(
                viewModel.OpenHistoryLookupNewJobCommand.CanExecute(
                    null));

            await viewModel.OpenHistoryLookupNewJobCommand.ExecuteAsync(
                null);

            PreprocessingHistoryRowViewModel openedNewJob =
                Assert.Single(viewModel.HistoryJobLookupRows);
            Assert.Equal(newJobId, openedNewJob.Source.JobId);
            Assert.Equal(
                targetInboxItemId,
                openedNewJob.Source.InboxItemId);
            Assert.Equal(
                target.Attempt + 1,
                openedNewJob.Source.Attempt);
            Assert.Equal(
                newJobId.ToString("D"),
                viewModel.HistoryJobLookupIdText);
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Collapsed,
                viewModel.HistoryJobLookupNewJobVisibility);

            await viewModel.ViewHistoryLookupInboxAttemptsAsync(
                openedNewJob,
                cancellationToken);
            Assert.Equal(
                [newJobId, targetJobId],
                viewModel.HistoryInboxItemAttempts
                    .Select(row => row.Source.JobId));
            Assert.Equal(
                [target.Attempt + 1, target.Attempt],
                viewModel.HistoryInboxItemAttempts
                    .Select(row => row.Source.Attempt));
            Assert.All(
                viewModel.HistoryInboxItemAttempts,
                row => Assert.Equal(
                    targetInboxItemId,
                    row.Source.InboxItemId));

            PreprocessingHistoryRow oldAttempt =
                Assert.IsType<PreprocessingHistoryRow>(
                    await history.FindByJobIdAsync(
                        targetJobId,
                        cancellationToken));
            Assert.False(oldAttempt.RetryEligible);
            Assert.IsType<PreprocessingHistoryRow>(
                await history.FindByJobIdAsync(
                    controlJobId,
                    cancellationToken));
            Assert.Equal(
                2,
                await CountJobsAsync(
                    database,
                    targetInboxItemId,
                    cancellationToken));
            Assert.Equal(
                1,
                await CountJobsAsync(
                    database,
                    controlInboxItemId,
                    cancellationToken));
        }
        finally
        {
            host?.Dispose();
            if (session is not null)
            {
                try
                {
                    await session.CompleteDrainAsync(
                        CancellationToken.None);
                }
                finally
                {
                    await session.DisposeAsync();
                }
            }
        }
    }

    private static async Task<long> CountJobsAsync(
        string database,
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        await using var connection =
            new SqliteConnection(builder.ToString());
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM processing_jobs
            WHERE inbox_item_id = $inbox;
            """;
        command.Parameters.AddWithValue(
            "$inbox",
            inboxItemId.ToString("D").ToUpperInvariant());
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void InstallProductionTools(string sourceRoot)
    {
        string targetRoot = Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "ffmpeg");
        Directory.CreateDirectory(targetRoot);
        foreach (string source in Directory.EnumerateFiles(
            sourceRoot,
            "*",
            SearchOption.TopDirectoryOnly))
        {
            string target = Path.Combine(
                targetRoot,
                Path.GetFileName(source));
            if (File.Exists(target))
            {
                Assert.Equal(
                    Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            File.ReadAllBytes(source))),
                    Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            File.ReadAllBytes(target))));
                continue;
            }
            File.Copy(source, target, overwrite: false);
        }
    }

    private sealed class ImmediateTestUiDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }
}
