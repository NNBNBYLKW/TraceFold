using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Dispatching;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

/// <summary>
/// UNEXECUTED real FFmpeg/MediaPlayer codec definition. A future explicit runtime
/// grant must set TRACEFOLD_WINDOWS_MEDIA_PLAYER_CODEC_PROBE=1 and
/// TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT to an existing workspace .cache/tmp or
/// artifacts/evidence directory. Each case creates and retains a fresh GUID leaf.
/// </summary>
[Trait("Requires", "WindowsNativeFfmpegAndMediaPlayer")]
[Trait("Effects", "OwnedNativeSqliteAudioFfmpegWindowsMediaPlayerDevice")]
public sealed class WindowsMediaPlaybackCodecIntegrationTests(
    ITestOutputHelper output)
{
    private const string ProbeFlag =
        "TRACEFOLD_WINDOWS_MEDIA_PLAYER_CODEC_PROBE";
    private const string FixtureRootVariable =
        "TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT";
    private const string InstalledRoot =
        @"C:\Program Files\ffmpeg\bin";
    private const long FfmpegBytes = 153995264;
    private const long FfprobeBytes = 153799680;
    private const string FfmpegSha256 =
        "D5A3CDFF713F3DE9C3EC6CD0DD1BCD046BB0EB97712BD32D340E39D1F88DEF05";
    private const string FfprobeSha256 =
        "E6C17A4AE25E03275ADB00F664448D5D37ADDB88AE82372BAF1DC8BBDC7C3BB2";
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(35);
    private static readonly TimeSpan StateTimeout =
        TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SyntheticDuration =
        TimeSpan.FromSeconds(2);

    [Theory]
    [InlineData("mp3", "libmp3lame", ".mp3", "audio/mpeg", "mp3")]
    [InlineData("flac", "flac", ".flac", "audio/flac", "flac")]
    [InlineData("wav", "pcm_s16le", ".wav", "audio/wav", "pcm_s16le")]
    [InlineData("m4a-aac", "aac", ".m4a", "audio/mp4", "aac")]
    [InlineData("m4a-alac", "alac", ".m4a", "audio/mp4", "alac")]
    public async Task Real_ffmpeg_codec_sample_prepares_plays_seeks_and_ends(
        string format,
        string encoder,
        string extension,
        string expectedContentType,
        string expectedCodec)
    {
        string? enabled = Environment.GetEnvironmentVariable(ProbeFlag);
        string? configuredRoot = Environment.GetEnvironmentVariable(
            FixtureRootVariable);
        if (!StringComparer.Ordinal.Equals(enabled, "1"))
        {
            Assert.Skip(
                "Set TRACEFOLD_WINDOWS_MEDIA_PLAYER_CODEC_PROBE=1 and "
                + "TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT to run real codec "
                + "decode/play integration.");
        }
        Assert.False(
            string.IsNullOrWhiteSpace(configuredRoot),
            FixtureRootVariable + " is required when the probe is enabled.");

        var resolver = new Win32RootIdentityResolver();
        FixtureParentProof parent = await VerifyFixtureParentAsync(
            configuredRoot!,
            resolver);
        IRootIdentityHandle? workspaceGuard = parent.WorkspaceGuard;
        IRootIdentityHandle? parentGuard = parent.ParentGuard;
        IRootIdentityHandle? fixtureGuard = null;
        WindowsIdentity? user = null;
        ILegacyStartupSession? legacy = null;
        AudioSourceAccessFactory? sourceFactory = null;
        DispatcherQueueController? dispatcherController = null;
        IAudioSourceAccess? access = null;
        IAudioSourceLease? lease = null;
        CodecPlaybackObserver? adapter = null;
        var failures = new FailureTracker();
        bool retainOwnedResources = false;
        string fixtureRoot = Path.Combine(
            parent.CanonicalPath,
            $"windows-player-{format}-{Guid.NewGuid():N}");

        CancellationToken testToken =
            TestContext.Current.CancellationToken;
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(testToken);
        timeout.CancelAfter(OperationTimeout);
        CancellationToken token = timeout.Token;
        try
        {
            Assert.False(Directory.Exists(fixtureRoot));
            Directory.CreateDirectory(fixtureRoot);
            fixtureGuard = resolver.Resolve(fixtureRoot);
            Assert.True(fixtureGuard.Snapshot.AncestryVerified);
            Assert.Contains(
                parentGuard.Snapshot.Identity,
                fixtureGuard.Snapshot.AncestorIdentities);
            user = WindowsIdentity.GetCurrent();
            string sid = user.User?.Value
                ?? throw new InvalidOperationException(
                    "audio.codec.sid_required");
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(
                    Path.Combine(fixtureRoot, "control"),
                    sid),
                resolver,
                Guid.NewGuid());
            legacy = await coordinator.BeginLegacyStartupAsync(
                Path.Combine(fixtureRoot, "data"),
                token);
            foreach (string leaf in new[] { "inbox", "library" })
            {
                if (!Directory.Exists(
                        Path.Combine(
                            legacy.StartupPaths.RootDirectory,
                            leaf)))
                {
                    ILegacyCreatedRootUse? created = null;
                    var rootUseFailures = new FailureTracker();
                    try
                    {
                        created = await legacy.CreateContainedRootAsync(
                            legacy.StartupPaths.RootDirectory,
                            leaf,
                            token);
                    }
                    catch (Exception failure)
                    {
                        rootUseFailures.CapturePrimary(failure);
                        throw;
                    }
                    finally
                    {
                        bool confirmed = created is not null;
                        if (created is not null)
                        {
                            ILegacyCreatedRootUse useToDispose = created;
                            confirmed =
                                await rootUseFailures.TryCleanupAsync(
                                    "codec.legacy.created_root.dispose",
                                    () =>
                                    {
                                        useToDispose.Dispose();
                                        return Task.CompletedTask;
                                    });
                        }
                        if (!confirmed)
                            rootUseFailures.Retain(
                                "codec.legacy.created_root",
                                created,
                                legacy);
                        rootUseFailures.Complete();
                    }
                }
            }

            AppDataPaths paths = legacy.StartupPaths;
            string library =
                Path.Combine(paths.RootDirectory, "library");
            var contexts = new ContextFactory(paths.DatabasePath);
            Guid assetId = Guid.NewGuid();
            string relativePath =
                $"codec-{format}{extension}";
            string sourcePath = Path.Combine(library, relativePath);
            string expectedSha;
            long expectedLength;
            TimeSpan probedDuration;
            IDisposable? setupUse = null;
            var setupFailures = new FailureTracker();
            try
            {
                setupUse = await legacy.BeginUseAsync(
                    [paths.RootDirectory],
                    token);
                using (new FileStream(
                    paths.DatabasePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                }
                await using (MediaDesktopDbContext database =
                    await contexts.CreateDbContextAsync(token))
                {
                    await database.Database.MigrateAsync(token);
                    await new EfDirectorySettingsStore(contexts).SaveAsync(
                        new LibraryFolders(
                            Path.Combine(paths.RootDirectory, "inbox"),
                            library,
                            paths.DefaultWorkDirectory),
                        token);
                }

                var locator = new BundledMediaToolLocator(
                    new MediaToolOptions(InstalledRoot));
                MediaToolLocation location = Assert.IsType<MediaToolLocation>(
                    locator.TryResolve());
                Assert.Equal(
                    Path.Combine(InstalledRoot, "ffmpeg.exe"),
                    location.FfmpegPath);
                Assert.Equal(
                    Path.Combine(InstalledRoot, "ffprobe.exe"),
                    location.FfprobePath);
                Assert.Equal(
                    FfmpegBytes,
                    new FileInfo(location.FfmpegPath).Length);
                Assert.Equal(
                    FfprobeBytes,
                    new FileInfo(location.FfprobePath).Length);
                string ffmpegSha = await FileSha256Async(
                    location.FfmpegPath,
                    token);
                string ffprobeSha = await FileSha256Async(
                    location.FfprobePath,
                    token);
                Assert.Equal(FfmpegSha256, ffmpegSha);
                Assert.Equal(FfprobeSha256, ffprobeSha);
                var tool = new FfmpegMediaTool(locator);
                MediaToolAvailability availability =
                    await tool.CheckAvailabilityAsync(token);
                Assert.True(availability.Available);
                Assert.False(string.IsNullOrWhiteSpace(availability.Version));
                IReadOnlyList<string> arguments =
                    GenerationArguments(encoder, SyntheticDuration);
                output.WriteLine(
                    "audio-codec.generate format={0} ffmpeg={1} bytes={2} "
                    + "version={3} output={4} argv={5}",
                    format,
                    location.FfmpegPath,
                    FfmpegBytes,
                    availability.Version ?? "Unknown",
                    sourcePath,
                    string.Join(' ', arguments));
                output.WriteLine(
                    "audio-codec.tools ffmpegSha={0} ffprobe={1} "
                    + "ffprobeSha={2}",
                    ffmpegSha,
                    location.FfprobePath,
                    ffprobeSha);
                FfmpegResult generated = await tool.RunFfmpegAsync(
                    new FfmpegRequest(
                        arguments,
                        sourcePath,
                        SyntheticDuration),
                    new InlineProgress(),
                    token);
                Assert.Equal(0, generated.ExitCode);
                var sourceFile = new FileInfo(sourcePath);
                Assert.True(sourceFile.Exists);
                Assert.InRange(sourceFile.Length, 1, 2 * 1024 * 1024);
                MediaProbeResult probe =
                    await tool.ProbeAsync(sourcePath, token);
                Assert.True(probe.HasAudio);
                Assert.False(probe.HasVideo);
                AudioTechnicalMetadata audio =
                    Assert.IsType<AudioTechnicalMetadata>(
                        probe.AudioMetadata);
                Assert.Equal(
                    expectedCodec,
                    audio.CodecName,
                    ignoreCase: true);
                Assert.InRange(
                    probe.Duration.TotalSeconds,
                    SyntheticDuration.TotalSeconds * 0.75,
                    SyntheticDuration.TotalSeconds + 0.75);
                probedDuration = probe.Duration;
                Assert.Equal(44_100, audio.SampleRate);
                Assert.Equal(1, audio.Channels);
                Assert.Equal(
                    FfmpegSha256,
                    await FileSha256Async(
                        location.FfmpegPath,
                        token));
                Assert.Equal(
                    FfprobeSha256,
                    await FileSha256Async(
                        location.FfprobePath,
                        token));
                output.WriteLine(
                    "audio-codec.probe format={0} codec={1} "
                    + "duration={2} sampleRate={3} channels={4}",
                    format,
                    audio.CodecName ?? "Unknown",
                    probe.Duration,
                    audio.SampleRate?.ToString() ?? "Unknown",
                    audio.Channels?.ToString() ?? "Unknown");

                byte[] fileBytes =
                    await File.ReadAllBytesAsync(sourcePath, token);
                expectedLength = fileBytes.LongLength;
                expectedSha = Convert.ToHexString(
                    SHA256.HashData(fileBytes));
                string mediaKind =
                    MediaKind.Audio.ToString().ToLowerInvariant();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                await using MediaDesktopDbContext seed =
                    await contexts.CreateDbContextAsync(token);
                await seed.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO media_assets
                        (id, media_kind, actual_filename, relative_path,
                         normalized_relative_path, display_name, size, sha256,
                         series_id, metadata_version, created_at_utc,
                         updated_at_utc)
                    VALUES
                        ({assetId}, {mediaKind}, {relativePath},
                         {relativePath}, {relativePath.ToUpperInvariant()},
                         {"Codec " + format}, {expectedLength}, {expectedSha},
                         NULL, {0L}, {now}, {now})
                    """,
                    token);
            }
            catch (Exception failure)
            {
                setupFailures.CapturePrimary(failure);
                throw;
            }
            finally
            {
                bool confirmed = setupUse is not null;
                if (setupUse is not null)
                {
                    IDisposable useToDispose = setupUse;
                    confirmed = await setupFailures.TryCleanupAsync(
                        "codec.legacy.setup_use.dispose",
                        () =>
                        {
                            useToDispose.Dispose();
                            return Task.CompletedTask;
                        });
                }
                if (!confirmed)
                    setupFailures.Retain(
                        "codec.legacy.setup_use",
                        setupUse,
                        legacy);
                setupFailures.Complete();
            }

            var settings = new DirectorySettingsService(
                new LocalDirectoryProbe(),
                new EfDirectorySettingsStore(contexts),
                currentLibraryRootRoleBinder:
                    legacy as ICurrentLibraryRootRoleBinder);
            sourceFactory = new AudioSourceAccessFactory(
                contexts,
                paths,
                settings,
                coordinator,
                managedSpaceLease: null,
                legacyWriterSession: legacy,
                identityProbe: resolver);
            dispatcherController =
                DispatcherQueueController.CreateOnDedicatedThread();
            var dispatcher = new DispatcherQueueAdapter(
                dispatcherController.DispatcherQueue);
            access = await sourceFactory.CreateAsync(token);
            lease = await access.OpenAsync(
                new AudioAssetReference(assetId, 0),
                token);
            Assert.True(access.Binding.Matches(lease.Binding));
            Assert.Equal(assetId, lease.Version.AssetId);
            Assert.Equal(0, lease.Version.MetadataVersion);
            Assert.Equal(expectedSha, lease.Version.SourceSha256);
            Assert.Equal(expectedLength, lease.Version.SourceLength);
            Assert.Equal(expectedContentType, lease.ContentType);
            Assert.True(lease.Content.CanRead);
            Assert.True(lease.Content.CanSeek);
            Assert.False(lease.Content.CanWrite);

            adapter = new CodecPlaybackObserver(
                new WindowsMediaPlaybackAdapter(dispatcher),
                format,
                output);
            Guid playbackId = Guid.NewGuid();
            AudioPlaybackObservation prepared =
                await adapter.PrepareAsync(
                    playbackId,
                    lease,
                    resumePosition: null,
                    token);
            Assert.Equal(AudioPlaybackState.Paused, prepared.State);
            Assert.NotNull(prepared.Duration);
            TimeSpan runtimeDuration = prepared.Duration.Value;
            Assert.True(runtimeDuration > TimeSpan.FromSeconds(1));
            Assert.Equal(
                0,
                adapter.PlayingOrBufferingBeforeExplicitPlay);

            await adapter.PlayAsync(playbackId, token);
            AudioPlaybackObservation? moving =
                await adapter.WaitForPositionAsync(
                    TimeSpan.FromMilliseconds(50),
                    token);
            Assert.NotNull(moving);
            Assert.True(moving.Position > TimeSpan.Zero);

            AudioPlaybackObservation paused =
                await adapter.PauseAsync(playbackId, token);
            Assert.Equal(AudioPlaybackState.Paused, paused.State);
            Assert.NotNull(paused.Position);
            Assert.NotNull(paused.Duration);
            TimeSpan pausedPosition = paused.Position!.Value;
            TimeSpan seekTarget = TimeSpan.FromTicks(
                paused.Duration!.Value.Ticks * 3 / 4);
            Assert.True(
                seekTarget - pausedPosition
                    >= TimeSpan.FromMilliseconds(300),
                "Seek target must be distinct from the measured "
                + "pause position.");
            AudioPlaybackObservation sought =
                await adapter.SeekAsync(
                    playbackId,
                    seekTarget,
                    token);
            Assert.NotNull(sought.Position);
            Assert.InRange(
                Math.Abs(
                    (sought.Position!.Value - seekTarget).TotalMilliseconds),
                0,
                250);
            Assert.True(
                sought.Position.Value - pausedPosition
                    >= TimeSpan.FromMilliseconds(250),
                "Seek must change the measured playback position.");

            await adapter.PlayAsync(playbackId, token);
            await adapter.EndedObserved.WaitAsync(
                StateTimeout,
                token);
            Assert.Contains(
                format + ".observation.Ended",
                adapter.Journal);
            output.WriteLine(
                "audio-codec.play format={0} moving={1} paused={2} "
                + "seek={3} ended=true contentSha={4}",
                format,
                moving.Position?.ToString() ?? "Unknown",
                paused.Position?.ToString() ?? "Unknown",
                sought.Position?.ToString() ?? "Unknown",
                expectedSha);
            output.WriteLine(
                "audio-codec.duration format={0} probe={1} runtime={2}",
                format,
                probedDuration,
                runtimeDuration);
        }
        catch (Exception failure)
        {
            retainOwnedResources =
                failure is RetainedOwnershipException;
            failures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            bool confirmed = !retainOwnedResources;
            if (confirmed && adapter is not null)
            {
                CodecPlaybackObserver adapterToStop = adapter;
                confirmed = await failures.TryCleanupAsync(
                    "codec.adapter.stop",
                    () => adapterToStop.StopAsync(
                        CancellationToken.None));
            }
            if (confirmed && lease is not null)
            {
                IAudioSourceLease leaseToDispose = lease;
                confirmed = await failures.TryCleanupAsync(
                    "codec.lease.dispose",
                    () => leaseToDispose.DisposeAsync().AsTask());
            }
            if (confirmed && adapter is not null)
            {
                CodecPlaybackObserver adapterToDispose = adapter;
                confirmed = await failures.TryCleanupAsync(
                    "codec.adapter.dispose",
                    () => adapterToDispose.DisposeAsync().AsTask());
            }
            if (confirmed && access is not null)
            {
                IAudioSourceAccess accessToDispose = access;
                confirmed = await failures.TryCleanupAsync(
                    "codec.access.dispose",
                    () => DisposeAccessAsync(accessToDispose).AsTask());
            }
            if (confirmed && sourceFactory is not null)
            {
                AudioSourceAccessFactory factoryToDispose =
                    sourceFactory;
                confirmed = await failures.TryCleanupAsync(
                    "codec.source_factory.dispose",
                    () => factoryToDispose.DisposeAsync().AsTask());
            }
            if (confirmed && dispatcherController is not null)
            {
                DispatcherQueueController controllerToShutdown =
                    dispatcherController;
                confirmed = await failures.TryCleanupAsync(
                    "codec.dispatcher.shutdown",
                    () => controllerToShutdown.ShutdownQueueAsync().AsTask());
            }
            if (confirmed && legacy is not null)
            {
                ILegacyStartupSession legacyToClose = legacy;
                confirmed = await failures.TryCleanupAsync(
                    "codec.legacy.complete_drain",
                    () => legacyToClose.CompleteDrainAsync(
                        CancellationToken.None).AsTask());
                if (confirmed)
                {
                    confirmed = await failures.TryCleanupAsync(
                        "codec.legacy.dispose",
                        () => legacyToClose.DisposeAsync().AsTask());
                }
            }
            if (confirmed && fixtureGuard is not null)
            {
                IRootIdentityHandle guard = fixtureGuard;
                confirmed = await failures.TryCleanupAsync(
                    "codec.fixture_guard.dispose",
                    () =>
                    {
                        guard.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (confirmed && parentGuard is not null)
            {
                IRootIdentityHandle guard = parentGuard;
                confirmed = await failures.TryCleanupAsync(
                    "codec.parent_guard.dispose",
                    () =>
                    {
                        guard.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (confirmed && workspaceGuard is not null)
            {
                IRootIdentityHandle guard = workspaceGuard;
                confirmed = await failures.TryCleanupAsync(
                    "codec.workspace_guard.dispose",
                    () =>
                    {
                        guard.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (confirmed && user is not null)
            {
                WindowsIdentity identity = user;
                confirmed = await failures.TryCleanupAsync(
                    "codec.identity.dispose",
                    () =>
                    {
                        identity.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (!confirmed)
            {
                failures.Retain(
                    "codec.cleanup_chain",
                    adapter,
                    lease,
                    access,
                    sourceFactory,
                    dispatcherController,
                    legacy,
                    fixtureGuard,
                    parentGuard,
                    workspaceGuard,
                    user);
            }
            failures.Complete();
        }
    }

    private static IReadOnlyList<string> GenerationArguments(
        string encoder,
        TimeSpan duration) =>
    [
        "-nostdin",
        "-hide_banner",
        "-loglevel", "error",
        "-threads", "1",
        "-filter_threads", "1",
        "-n",
        "-f", "lavfi",
        "-i", "anullsrc=r=44100:cl=mono",
        "-t",
        duration.TotalSeconds.ToString(
            "0.###",
            System.Globalization.CultureInfo.InvariantCulture),
        "-ac", "1",
        "-ar", "44100",
        "-c:a", encoder
    ];

    private static async Task<FixtureParentProof>
        VerifyFixtureParentAsync(
            string root,
            Win32RootIdentityResolver resolver)
    {
        string candidatePath = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar);
        Assert.True(
            Directory.Exists(candidatePath),
            "The explicit fixture parent must already exist: "
            + candidatePath);
        IRootIdentityHandle? workspaceGuard = null;
        IRootIdentityHandle? parentGuard = null;
        var failures = new FailureTracker();
        bool handedOff = false;
        try
        {
            workspaceGuard = resolver.Resolve(WorkspaceRoot());
            Assert.True(workspaceGuard.Snapshot.AncestryVerified);
            parentGuard = resolver.Resolve(candidatePath);
            Assert.True(parentGuard.Snapshot.AncestryVerified);
            string canonical = parentGuard.Snapshot.CanonicalPath;
            Assert.True(
                parentGuard.Snapshot.Identity
                    == workspaceGuard.Snapshot.Identity
                || parentGuard.Snapshot.AncestorIdentities.Contains(
                    workspaceGuard.Snapshot.Identity),
                "The fixture parent is outside the physical workspace.");
            string[] allowed =
            [
                Path.Combine(
                    workspaceGuard.Snapshot.CanonicalPath,
                    ".cache",
                    "tmp"),
                Path.Combine(
                    workspaceGuard.Snapshot.CanonicalPath,
                    "artifacts",
                    "evidence")
            ];
            Assert.Contains(allowed, path =>
                Directory.Exists(path)
                && IsWithin(canonical, path));
            var proof = new FixtureParentProof(
                canonical,
                parentGuard,
                workspaceGuard);
            handedOff = true;
            return proof;
        }
        catch (Exception failure)
        {
            failures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            if (!handedOff)
            {
                bool confirmed = true;
                if (parentGuard is not null)
                {
                    IRootIdentityHandle guard = parentGuard;
                    confirmed = await failures.TryCleanupAsync(
                        "codec.parent_proof.dispose",
                        () =>
                        {
                            guard.Dispose();
                            return Task.CompletedTask;
                        });
                }
                if (confirmed && workspaceGuard is not null)
                {
                    IRootIdentityHandle guard = workspaceGuard;
                    confirmed = await failures.TryCleanupAsync(
                        "codec.workspace_proof.dispose",
                        () =>
                        {
                            guard.Dispose();
                            return Task.CompletedTask;
                        });
                }
                if (!confirmed)
                    failures.Retain(
                        "codec.fixture_parent_proof",
                        parentGuard,
                        workspaceGuard);
                failures.Complete();
            }
        }
    }

    private static bool IsWithin(string path, string parent)
    {
        string fullPath = Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar);
        string fullParent = Path.GetFullPath(parent)
            .TrimEnd(Path.DirectorySeparatorChar);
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
            && !Directory.Exists(Path.Combine(current.FullName, ".git"))
            && !File.Exists(Path.Combine(current.FullName, ".git")))
        {
            current = current.Parent;
        }
        return current?.FullName
            ?? throw new InvalidOperationException(
                "audio.codec.workspace_required");
    }

    private static async ValueTask DisposeAccessAsync(
        IAudioSourceAccess access)
    {
        if (access is not IAsyncDisposable disposable)
        {
            throw new AudioException(
                AudioErrorCode.ReleaseUnknown,
                new InvalidOperationException(
                    "audio.codec.access_dispose_unavailable"));
        }
        await disposable.DisposeAsync();
    }

    private static async Task<string> FileSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(
            await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private sealed record FixtureParentProof(
        string CanonicalPath,
        IRootIdentityHandle ParentGuard,
        IRootIdentityHandle WorkspaceGuard);

    private sealed class ContextFactory(string databasePath)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder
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

    private sealed class InlineProgress : IProgress<int>
    {
        public void Report(int value) => _ = value;
    }

    private sealed class CodecPlaybackObserver : IAudioPlaybackAdapter
    {
        private readonly IAudioPlaybackAdapter _inner;
        private readonly string _prefix;
        private readonly ITestOutputHelper _output;
        private readonly TaskCompletionSource _ended = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<AudioPlaybackObservation>
            _observations = new();
        private int _playRequested;
        private int _playingOrBufferingBeforePlay;

        public CodecPlaybackObserver(
            IAudioPlaybackAdapter inner,
            string prefix,
            ITestOutputHelper output)
        {
            _inner = inner;
            _prefix = prefix;
            _output = output;
            _inner.PlaybackChanged += observation =>
            {
                _observations.Enqueue(observation);
                _output.WriteLine(
                    "{0}.observation state={1} position={2} duration={3} error={4}",
                    _prefix,
                    observation.State,
                    observation.Position?.ToString() ?? "Unknown",
                    observation.Duration?.ToString() ?? "Unknown",
                    observation.ErrorCode ?? "Unknown");
                if (Volatile.Read(ref _playRequested) == 0
                    && observation.State is AudioPlaybackState.Playing
                        or AudioPlaybackState.Buffering)
                {
                    Interlocked.Increment(
                        ref _playingOrBufferingBeforePlay);
                }
                if (observation.State == AudioPlaybackState.Ended)
                    _ended.TrySetResult();
                PlaybackChanged?.Invoke(observation);
            };
        }

        public event Action<AudioPlaybackObservation>? PlaybackChanged;
        public Task EndedObserved => _ended.Task;
        public int PlayingOrBufferingBeforeExplicitPlay =>
            Volatile.Read(ref _playingOrBufferingBeforePlay);
        public IReadOnlyList<string> Journal =>
        [
            .. _observations.Select(item =>
                _prefix + ".observation." + item.State)
        ];

        public async Task<AudioPlaybackObservation?> WaitForPositionAsync(
            TimeSpan minimum,
            CancellationToken cancellationToken)
        {
            DateTimeOffset deadline =
                DateTimeOffset.UtcNow + StateTimeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                AudioPlaybackObservation? advancing = _observations
                    .LastOrDefault(item =>
                        item.Position > minimum
                        && item.State is AudioPlaybackState.Playing
                            or AudioPlaybackState.Buffering);
                if (advancing is not null)
                    return advancing;
                await Task.Delay(
                    TimeSpan.FromMilliseconds(40),
                    cancellationToken);
            }
            return null;
        }

        public async Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken) =>
            await _inner.PrepareAsync(
                playbackId,
                source,
                resumePosition,
                cancellationToken);

        public async Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            Volatile.Write(ref _playRequested, 1);
            return await _inner.PlayAsync(
                playbackId,
                cancellationToken);
        }

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            _inner.PauseAsync(playbackId, cancellationToken);

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            _inner.SeekAsync(
                playbackId,
                position,
                cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) =>
            _inner.StopAsync(cancellationToken);

        public ValueTask DisposeAsync() =>
            _inner.DisposeAsync();
    }

    private sealed class FailureTracker
    {
        private static readonly ConcurrentQueue<RetainedResource>
            Retained = new();
        private readonly List<Exception> _cleanupFailures = [];
        private readonly List<RetainedResource> _retained = [];
        private Exception? _primaryFailure;

        public void CapturePrimary(Exception failure) =>
            _primaryFailure ??= failure;

        public async Task<bool> TryCleanupAsync(
            string stage,
            Func<Task> cleanup)
        {
            try
            {
                await cleanup();
                return true;
            }
            catch (Exception failure)
            {
                failure.Data["audio.codec.cleanup_stage"] = stage;
                _cleanupFailures.Add(failure);
                return false;
            }
        }

        public void Retain(
            string stage,
            params object?[] resources)
        {
            foreach (object? resource in resources)
            {
                if (resource is not null)
                {
                    _retained.Add(new(
                        stage,
                        resource.GetType().FullName ?? "Unknown",
                        resource));
                }
            }
        }

        public void Complete()
        {
            if (_cleanupFailures.Count == 0 && _retained.Count == 0)
                return;
            IEnumerable<Exception> ordered = _primaryFailure is null
                ? _cleanupFailures
                : new[] { _primaryFailure }.Concat(_cleanupFailures);
            var failure = new AggregateException(
                "audio.codec.primary_and_cleanup",
                ordered);
            if (_retained.Count == 0)
                throw failure;
            foreach (RetainedResource retained in _retained)
                Retained.Enqueue(retained);
            throw new RetainedOwnershipException(
                failure,
                _retained.ToArray());
        }
    }

    private sealed record RetainedResource(
        string Stage,
        string TypeName,
        object Resource);

    private sealed class RetainedOwnershipException(
        AggregateException failures,
        IReadOnlyList<RetainedResource> retained)
        : AggregateException(
            "audio.codec.retained_ownership: "
                + string.Join(
                    ", ",
                    retained.Select(item =>
                        item.Stage + "=" + item.TypeName)),
            failures.InnerExceptions)
    {
    }
}
