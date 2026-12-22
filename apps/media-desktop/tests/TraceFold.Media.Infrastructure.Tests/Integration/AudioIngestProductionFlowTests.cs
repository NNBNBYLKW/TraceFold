using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Integration;

/// <summary>
/// SOURCE DEFINITION ONLY. A future process/Native runtime grant must set
/// TRACEFOLD_AUDIO_INGEST_PROBE=1 and provide an existing fresh parent under
/// workspace cache/tmp or artifacts/evidence. The body runs verified FFmpeg,
/// scans one ordinary FLAC, probes it during ingest, commits SQLite metadata,
/// then reads it through the production Library detail projection. Fixtures are
/// retained and no production namespace, Host, GUI, user data or network is used.
/// </summary>
[Trait("Effects", "OwnedFilesystemSqliteAudioIngestAndFfprobeProcess")]
public sealed class AudioIngestProductionFlowTests
{
    private const string ProbeVariable = "TRACEFOLD_AUDIO_INGEST_PROBE";
    private const string FixtureVariable = "TRACEFOLD_AUDIO_INGEST_FIXTURE_ROOT";
    private const string InstalledRoot = "C:\\Program Files\\ffmpeg\\bin";
    private const long FfmpegBytes = 153995264;
    private const long FfprobeBytes = 153799680;
    private const long MaximumGeneratedBytes = 2 * 1024 * 1024;
    private const string FfmpegSha256 =
        "D5A3CDFF713F3DE9C3EC6CD0DD1BCD046BB0EB97712BD32D340E39D1F88DEF05";
    private const string FfprobeSha256 =
        "E6C17A4AE25E03275ADB00F664448D5D37ADDB88AE82372BAF1DC8BBDC7C3BB2";
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(35);

    [Fact]
    public async Task Ordinary_audio_scan_real_probe_ingest_and_library_detail()
    {
        if (!StringComparer.Ordinal.Equals(
                Environment.GetEnvironmentVariable(ProbeVariable),
                "1"))
        {
            Assert.Skip(
                "Set TRACEFOLD_AUDIO_INGEST_PROBE=1 and "
                + "TRACEFOLD_AUDIO_INGEST_FIXTURE_ROOT.");
        }

        string configuredParent =
            Environment.GetEnvironmentVariable(FixtureVariable)
            ?? throw new InvalidOperationException(
                FixtureVariable + " is required.");
        Fixture fixture = NewFixture(
            configuredParent,
            "audio-ingest-" + Guid.NewGuid().ToString("N"));
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);
        timeout.CancelAfter(OperationTimeout);
        CancellationToken token = timeout.Token;
        var resolver = new Win32RootIdentityResolver();
        var factory = new ContextFactory(fixture.DatabasePath);
        var settingsStore =
            new EfDirectorySettingsStore(factory);
        var settings = new DirectorySettingsService(
            new LocalDirectoryProbe(),
            settingsStore);
        using (new FileStream(
            fixture.DatabasePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None))
        {
        }
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(token))
        {
            await context.Database.MigrateAsync(token);
        }
        LibraryFolders folders = new(
            fixture.Inbox,
            fixture.Library,
            fixture.Work);
        await settingsStore.SaveAsync(folders, token);
        Assert.True(
            (await settings.ValidateAsync(folders, token)).Succeeded);

        var locator = new BundledMediaToolLocator(
            new MediaToolOptions(InstalledRoot));
        MediaToolLocation location = Assert.IsType<MediaToolLocation>(
            locator.TryResolve());
        Assert.Equal(FfmpegBytes, new FileInfo(
            location.FfmpegPath).Length);
        Assert.Equal(FfprobeBytes, new FileInfo(
            location.FfprobePath).Length);
        Assert.Equal(
            FfmpegSha256,
            await FileSha256Async(location.FfmpegPath, token));
        Assert.Equal(
            FfprobeSha256,
            await FileSha256Async(location.FfprobePath, token));
        var tool = new FfmpegMediaTool(locator);
        string source = Path.Combine(
            fixture.Inbox,
            "ingest-probe.flac");
        FfmpegResult generated = await tool.RunFfmpegAsync(
            new FfmpegRequest(
                [
                    "-nostdin",
                    "-hide_banner",
                    "-loglevel", "error",
                    "-threads", "1",
                    "-filter_threads", "1",
                    "-n",
                    "-f", "lavfi",
                    "-i",
                    "sine=frequency=1000:sample_rate=44100:duration=0.25",
                    "-ac", "1",
                    "-ar", "44100",
                    "-c:a", "flac",
                    "-metadata", "album=Ingest Album",
                    "-metadata", "artist=Ingest Artist",
                    "-metadata", "track=2/5",
                    "-metadata", "date=2025-03-04"
                ],
                source,
                TimeSpan.FromSeconds(0.25)),
            new InlineProgress(),
            token);
        Assert.Equal(0, generated.ExitCode);
        Assert.InRange(
            new FileInfo(source).Length,
            1,
            MaximumGeneratedBytes);
        byte[] sourceBytes =
            await File.ReadAllBytesAsync(source, token);
        string sourceSha = Convert.ToHexString(
            SHA256.HashData(sourceBytes));

        var activity = new NoOpActivity();
        var exclusive = new InboxExclusiveWorkGate();
        var scanStore = new EfInboxScanStore(factory);
        var scanner = new ScanInboxService(
            new LocalInboxFileCatalog(),
            new CandidateGroupingService(
                [
                    new DirectMediaGroupingRule(),
                    new Mp4M4aGroupingRule()
                ]),
            settings,
            scanStore,
            activity,
            TimeProvider.System,
            new TestLifetime(token),
            NullLogger<ScanInboxService>.Instance,
            exclusiveWork: exclusive);
        Assert.Equal(
            ScanOutcome.Completed,
            (await scanner.ScanAsync(
                ScanTrigger.Manual,
                token)).Outcome);
        Assert.Equal(
            ScanOutcome.Completed,
            (await scanner.ScanAsync(
                ScanTrigger.Manual,
                token)).Outcome);
        Guid itemId;
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(token))
        {
            itemId = Assert.Single(
                await context.InboxItems
                    .AsNoTracking()
                    .Select(row => row.Id)
                    .ToArrayAsync(token));
        }

        var ingestStore = new EfIngestStore(factory);
        var hasher = new Sha256FileHasher();
        var storage = new ControlledMediaStorage(
            hasher,
            resolver);
        var processingStore = new EfProcessingStore(factory);
        var invalidation = new ProcessingInvalidationService(
            processingStore,
            new ProcessingExecutionController());
        var inputResolver = new IngestInputResolver(
            processingStore,
            hasher,
            invalidation);
        var conflictStore = new EfConflictCaseStore(
            factory,
            TimeProvider.System);
        var detector = new ConflictDetectionService(
            conflictStore,
            storage,
            tool);
        var cleanup = new IngestCleanupService(
            ingestStore,
            storage,
            NullLogger<IngestCleanupService>.Instance);
        var execution = new IngestExecutionService(
            ingestStore,
            storage,
            cleanup,
            new NoOpIngestFaultInjector(),
            NullLogger<IngestExecutionService>.Instance,
            new TestIngestLifecycleUseGate(),
            activity,
            mediaTool: tool);
        var ingest = new IngestService(
            scanner,
            ingestStore,
            settingsStore,
            inputResolver,
            detector,
            execution,
            new MediaOperationCoordinator(),
            NullLogger<IngestService>.Instance);
        IngestResult result = await ingest.IngestAsync(
            itemId,
            token);
        Assert.Equal(IngestOutcome.Completed, result.Outcome);
        Guid assetId = Assert.IsType<Guid>(result.AssetId);
        string libraryFile = Path.Combine(
            fixture.Library,
            "ingest-probe.flac");
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(libraryFile));
        Assert.Equal(
            sourceSha,
            Convert.ToHexString(
                SHA256.HashData(
                    await File.ReadAllBytesAsync(
                        libraryFile,
                        token))));

        var library = new LibraryQueryService(
            new EfLibraryQueryStore(factory),
            settingsStore,
            new LocalLibraryAvailabilityProbe());
        LibraryAssetDetailsDto details =
            Assert.IsType<LibraryAssetDetailsDto>(
                await library.GetDetailsAsync(assetId, token));
        Assert.Equal(MediaKind.Audio, details.Card.MediaKind);
        Assert.Equal(sourceBytes.LongLength, details.Size);
        Assert.Equal(sourceSha, details.Sha256);
        AudioTechnicalMetadata technical =
            Assert.IsType<AudioTechnicalMetadata>(
                details.AudioMetadata);
        Assert.Equal("flac", technical.CodecName, ignoreCase: true);
        Assert.Equal(44_100, technical.SampleRate);
        Assert.Equal(1, technical.Channels);
        Assert.NotNull(technical.Duration);
        Assert.InRange(
            technical.Duration.Value.TotalSeconds,
            0.1,
            1.25);
        Assert.Equal("Ingest Album", technical.Album?.Value);
        Assert.Equal("Ingest Artist", technical.Artist?.Value);
        Assert.Equal(
            0L,
            await databaseScalarAsync(
                fixture.DatabasePath,
                "SELECT metadata_version FROM media_assets WHERE upper(id)=upper($id)",
                assetId,
                token));
        Assert.Equal(
            FfmpegSha256,
            await FileSha256Async(location.FfmpegPath, token));
        Assert.Equal(
            FfprobeSha256,
            await FileSha256Async(location.FfprobePath, token));
        using var exclusiveDatabase = new FileStream(
            fixture.DatabasePath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);
        Assert.True(exclusiveDatabase.CanRead);
        Assert.True(Directory.Exists(fixture.Root));
    }

    private static async Task<long> databaseScalarAsync(
        string databasePath,
        string sql,
        Guid assetId,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", assetId);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string> FileSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        return Convert.ToHexString(
            await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static Fixture NewFixture(
        string configuredParent,
        string directoryName)
    {
        string parent = Path.GetFullPath(configuredParent)
            .TrimEnd(Path.DirectorySeparatorChar);
        Assert.True(
            Directory.Exists(parent),
            "The owned fixture parent must already exist.");
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle workspace =
            resolver.Resolve(WorkspaceRoot());
        using IRootIdentityHandle parentGuard =
            resolver.Resolve(parent);
        Assert.True(parentGuard.Snapshot.AncestryVerified);
        Assert.True(
            parentGuard.Snapshot.Identity
                == workspace.Snapshot.Identity
            || parentGuard.Snapshot.AncestorIdentities.Contains(
                workspace.Snapshot.Identity));
        string canonicalRoot =
            parentGuard.Snapshot.CanonicalPath.TrimEnd(
                Path.DirectorySeparatorChar);
        string[] allowed =
        [
            Path.Combine(
                workspace.Snapshot.CanonicalPath,
                ".cache",
                "tmp"),
            Path.Combine(
                workspace.Snapshot.CanonicalPath,
                "artifacts",
                "evidence")
        ];
        Assert.Contains(
            allowed,
            allowedParent =>
                Directory.Exists(allowedParent)
                && IsWithin(
                    canonicalRoot,
                    allowedParent));
        string root = Path.Combine(
            canonicalRoot,
            directoryName);
        Assert.False(
            File.Exists(root) || Directory.Exists(root));
        string inbox = Directory.CreateDirectory(
            Path.Combine(root, "inbox")).FullName;
        string library = Directory.CreateDirectory(
            Path.Combine(root, "library")).FullName;
        string work = Directory.CreateDirectory(
            Path.Combine(root, "work")).FullName;
        string database = Path.Combine(
            root,
            "media-desktop.db");
        using (var marker = new FileStream(
            Path.Combine(root, "owner.json"),
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None))
        {
            JsonSerializer.Serialize(
                marker,
                new
                {
                    schema = "tracefold-audio-ingest-flow-fixture",
                    effects =
                        "OwnedFilesystemSqliteAudioIngestAndFfprobeProcess",
                    retention = "retain-success-failure"
                });
            marker.Flush(flushToDisk: true);
        }
        return new Fixture(
            root,
            inbox,
            library,
            work,
            database);
    }

    private static bool IsWithin(
        string path,
        string parent)
    {
        string fullPath = Path.GetFullPath(path).TrimEnd(
            Path.DirectorySeparatorChar);
        string fullParent = Path.GetFullPath(parent).TrimEnd(
            Path.DirectorySeparatorChar);
        return StringComparer.OrdinalIgnoreCase.Equals(
                fullPath,
                fullParent)
            || fullPath.StartsWith(
                fullParent + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    private static string WorkspaceRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null
               && !Directory.Exists(
                   Path.Combine(current.FullName, ".git"))
               && !File.Exists(
                   Path.Combine(current.FullName, ".git")))
        {
            current = current.Parent;
        }
        return current?.FullName
            ?? throw new InvalidOperationException(
                "audio-ingest.workspace_required");
    }

    private sealed record Fixture(
        string Root,
        string Inbox,
        string Library,
        string Work,
        string DatabasePath);

    private sealed class ContextFactory(
        string databasePath)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    new SqliteConnectionStringBuilder
                    {
                        DataSource = databasePath,
                        Mode = SqliteOpenMode.ReadWrite,
                        Pooling = false
                    }.ToString())
                .Options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class TestLifetime(
        CancellationToken token)
        : IApplicationLifetimeToken
    {
        public CancellationToken ApplicationStopping => token;
    }

    private sealed class NoOpActivity : IInboxActivityNotifier
    {
        public event EventHandler<InboxActivityEventArgs>? Changed;

        public void Publish(
            InboxActivityKind kind,
            bool hasChanges = false,
            bool isFailure = false) =>
            Changed?.Invoke(
                this,
                new InboxActivityEventArgs(kind));

        public Task WaitForCandidateAsync(
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class InlineProgress : IProgress<int>
    {
        public void Report(int value)
        {
            _ = value;
        }
    }
}
