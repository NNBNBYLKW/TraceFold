using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Dispatching;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

/// <summary>
/// UNEXECUTED real MediaPlayer definition. A future explicit runtime grant must
/// provide a fresh fixture root and expect real audio output:
/// TRACEFOLD_WINDOWS_MEDIA_PLAYER_PROBE=1 and
/// TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT=&lt;new directory under workspace
/// .cache/tmp or artifacts/evidence&gt;.
///
/// The body generates a short PCM WAV without invoking FFmpeg, creates a private
/// legacy root/SQLite/library, uses the production source/store factories and a
/// dedicated WinUI DispatcherQueue, then drives one real production adapter and
/// one Application-owned session. Fixtures are retained. System volume, SMTC,
/// GUI, cancellation fault injection and ReleaseUnknown recovery are not asserted
/// by this definition.
/// </summary>
[Trait("Requires", "WindowsNativeMediaPlayer")]
[Trait("Effects", "OwnedNativeSqliteWindowsMediaPlayerAudio")]
public sealed class WindowsMediaPlaybackIntegrationTests(
    ITestOutputHelper output)
{
    private static readonly ConcurrentQueue<RetainedIntegrationResource>
        RetainedResources = new();
    private const string ProbeFlag =
        "TRACEFOLD_WINDOWS_MEDIA_PLAYER_PROBE";
    private const string FixtureRootVariable =
        "TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT";
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StateWaitTimeout =
        TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Real_wav_prepare_transport_end_and_cleanup_follow_app_ownership()
    {
        string? enabled = Environment.GetEnvironmentVariable(ProbeFlag);
        string? configuredRoot = Environment.GetEnvironmentVariable(
            FixtureRootVariable);
        if (!StringComparer.Ordinal.Equals(enabled, "1"))
        {
            Assert.Skip(
                "Set TRACEFOLD_WINDOWS_MEDIA_PLAYER_PROBE=1 and "
                + "TRACEFOLD_AUDIO_PLAYER_FIXTURE_ROOT to run the real "
                + "Windows MediaPlayer integration.");
        }
        Assert.False(
            string.IsNullOrWhiteSpace(configuredRoot),
            FixtureRootVariable + " is required when the probe is enabled.");
        var resolver = new Win32RootIdentityResolver();
        FixtureParentProof parentProof = await VerifiedFixtureParentAsync(
            configuredRoot!,
            resolver);
        IRootIdentityHandle? workspaceGuard = null;
        IRootIdentityHandle? fixtureParentGuard = null;
        IRootIdentityHandle? fixtureGuard = null;
        WindowsIdentity? user = null;
        workspaceGuard = parentProof.WorkspaceGuard;
        fixtureParentGuard = parentProof.Guard;
        string fixtureParent = parentProof.CanonicalPath;
        string fixtureRoot = Path.Combine(
            fixtureParent,
            "windows-player-audio-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(fixtureRoot));
        Directory.CreateDirectory(fixtureRoot);
        output.WriteLine(
            "windows-media-player.scope fixtureRoot={0} "
            + "audioOutput=real systemVolume=unchanged smtc=not-used",
            fixtureRoot);

        CancellationToken testToken =
            TestContext.Current.CancellationToken;
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(testToken);
        timeout.CancelAfter(OperationTimeout);
        CancellationToken token = timeout.Token;
        fixtureGuard = resolver.Resolve(fixtureRoot);
        Assert.True(fixtureGuard.Snapshot.AncestryVerified);
        Assert.Contains(
            fixtureParentGuard.Snapshot.Identity,
            fixtureGuard.Snapshot.AncestorIdentities);
        user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value
            ?? throw new InvalidOperationException(
                "windows-media-player.sid_required");
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                Path.Combine(fixtureRoot, "control"),
                sid),
            resolver,
            Guid.NewGuid());
        ILegacyStartupSession? legacy = null;
        var outerFailures = new FailureTracker();
        bool retainAllOwned = false;
        try
        {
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
                    bool confirmed = true;
                    if (created is not null)
                    {
                        ILegacyCreatedRootUse useToDispose = created;
                        confirmed = await rootUseFailures.TryCleanupAsync(
                            "legacy.created_root.dispose",
                            () =>
                            {
                                useToDispose.Dispose();
                                return Task.CompletedTask;
                            });
                    }
                    if (!confirmed)
                        rootUseFailures.Retain(
                            "legacy.created_root",
                            created);
                    rootUseFailures.Complete();
                }
            }
        }

        AppDataPaths paths = legacy.StartupPaths;
        string library = Path.Combine(paths.RootDirectory, "library");
        var contexts = new ContextFactory(paths.DatabasePath);
        byte[] wave = SilentWave(
            sampleRate: 8_000,
            duration: TimeSpan.FromSeconds(3));
        string sourcePath = Path.Combine(library, "player-probe.wav");
        string sourceSha =
            Convert.ToHexString(SHA256.HashData(wave));
        Guid assetId = Guid.NewGuid();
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
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string mediaKind =
                    MediaKind.Audio.ToString().ToLowerInvariant();
                await database.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO media_assets
                        (id, media_kind, actual_filename, relative_path,
                         normalized_relative_path, display_name, size, sha256,
                         series_id, metadata_version, created_at_utc,
                         updated_at_utc)
                    VALUES
                        ({assetId}, {mediaKind}, {"player-probe.wav"},
                         {"player-probe.wav"}, {"PLAYER-PROBE.WAV"},
                         {"Player probe"}, {wave.LongLength}, {sourceSha},
                         NULL, {0L}, {now}, {now})
                    """,
                    token);
            }
            await using (var source = new FileStream(
                sourcePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                await source.WriteAsync(wave, token);
            }
        }
        catch (Exception failure)
        {
            setupFailures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            bool confirmed = true;
            if (setupUse is not null)
            {
                IDisposable useToDispose = setupUse;
                confirmed = await setupFailures.TryCleanupAsync(
                    "legacy.setup_use.dispose",
                    () =>
                    {
                        useToDispose.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (!confirmed)
                setupFailures.Retain(
                    "legacy.setup_use",
                    setupUse);
            setupFailures.Complete();
        }

        var settings = new DirectorySettingsService(
            new LocalDirectoryProbe(),
            new EfDirectorySettingsStore(contexts),
            currentLibraryRootRoleBinder:
                legacy as ICurrentLibraryRootRoleBinder);
        var sourceFactory = new AudioSourceAccessFactory(
            contexts,
            paths,
            settings,
            coordinator,
            managedSpaceLease: null,
            legacyWriterSession: legacy,
            identityProbe: resolver);
        var journal = new ConcurrentQueue<string>();
        DispatcherQueueController? dispatcherController =
            DispatcherQueueController.CreateOnDedicatedThread();
        var operationFailures = new FailureTracker();
        try
        {
            var dispatcher = new DispatcherQueueAdapter(
                dispatcherController.DispatcherQueue);
            await AssertDirectPrepareDoesNotAutoPlayAsync(
                sourceFactory,
                dispatcher,
                assetId,
                sourceSha,
                wave.LongLength,
                journal,
                token);
            AssertSubsequence(
                journal.ToArray(),
                "direct.adapter.stop",
                "direct.lease.dispose",
                "direct.adapter.dispose",
                "direct.access.dispose");
            await AssertApplicationSessionPlaybackAsync(
                sourceFactory,
                dispatcher,
                assetId,
                sourceSha,
                wave.LongLength,
                journal,
                token);
            string[] events = journal.ToArray();
            AssertSubsequence(
                events,
                "session.adapter.stop",
                "session.lease.dispose",
                "session.adapter.dispose",
                "session.access.dispose");
            output.WriteLine(
                "windows-media-player.events {0}",
                string.Join(" | ", events));
        }
        catch (Exception failure)
        {
            retainAllOwned =
                failure is RetainedOwnershipException;
            operationFailures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            bool confirmed = !retainAllOwned;
            if (confirmed)
            {
                confirmed = await operationFailures.TryCleanupAsync(
                    "source_factory.dispose",
                    () => sourceFactory.DisposeAsync().AsTask());
            }
            if (confirmed && dispatcherController is not null)
            {
                DispatcherQueueController controllerToShutdown =
                    dispatcherController;
                confirmed = await operationFailures.TryCleanupAsync(
                    "dispatcher.shutdown",
                    () => controllerToShutdown.ShutdownQueueAsync().AsTask());
                if (confirmed)
                    dispatcherController = null;
            }
            if (!confirmed)
            {
                operationFailures.Retain(
                    "operation.cleanup_chain",
                    sourceFactory,
                    dispatcherController);
            }
            operationFailures.Complete();
        }
        }
        catch (Exception failure)
        {
            retainAllOwned |=
                failure is RetainedOwnershipException;
            outerFailures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            bool confirmed = !retainAllOwned;
            if (confirmed && legacy is not null)
            {
                ILegacyStartupSession legacyToClose = legacy;
                confirmed = await outerFailures.TryCleanupAsync(
                    "legacy.complete_drain",
                    () => legacyToClose.CompleteDrainAsync(
                        CancellationToken.None).AsTask());
                if (confirmed)
                {
                    confirmed = await outerFailures.TryCleanupAsync(
                        "legacy.dispose",
                        () => legacyToClose.DisposeAsync().AsTask());
                }
            }
            if (confirmed && fixtureGuard is not null)
            {
                IRootIdentityHandle guardToDispose = fixtureGuard;
                confirmed = await outerFailures.TryCleanupAsync(
                    "fixture.guard.dispose",
                    () =>
                    {
                        guardToDispose.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (confirmed && fixtureParentGuard is not null)
            {
                IRootIdentityHandle guardToDispose = fixtureParentGuard;
                confirmed = await outerFailures.TryCleanupAsync(
                    "fixture.parent_guard.dispose",
                    () =>
                    {
                        guardToDispose.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (confirmed && workspaceGuard is not null)
            {
                IRootIdentityHandle guardToDispose = workspaceGuard;
                confirmed = await outerFailures.TryCleanupAsync(
                    "fixture.workspace_guard.dispose",
                    () =>
                    {
                        guardToDispose.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (confirmed && user is not null)
            {
                WindowsIdentity identityToDispose = user;
                confirmed = await outerFailures.TryCleanupAsync(
                    "fixture.identity.dispose",
                    () =>
                    {
                        identityToDispose.Dispose();
                        return Task.CompletedTask;
                    });
            }
            if (!confirmed)
            {
                retainAllOwned = true;
                outerFailures.Retain(
                    "outer.cleanup_chain",
                    legacy,
                    fixtureGuard,
                    fixtureParentGuard,
                    workspaceGuard,
                    user);
            }
            outerFailures.Complete();
        }
    }

    private static async Task AssertDirectPrepareDoesNotAutoPlayAsync(
        IAudioSourceAccessFactory sourceFactory,
        IUiDispatcher dispatcher,
        Guid assetId,
        string expectedSha,
        long expectedLength,
        ConcurrentQueue<string> journal,
        CancellationToken token)
    {
        var source = new RecordingSourceFactory(
            sourceFactory,
            "direct",
            journal);
        IAudioSourceAccess? access = null;
        IAudioSourceLease? lease = null;
        IAudioPlaybackAdapter? adapter = null;
        var failures = new FailureTracker();
        try
        {
            access = await source.CreateAsync(token);
            var recordingAccess = Assert.IsType<RecordingAccess>(access);
            lease = await access.OpenAsync(
                new AudioAssetReference(assetId, 0),
                token);
            Assert.Equal(1, recordingAccess.OpenCalls);
            Assert.True(access.Binding.Matches(lease.Binding));
            Assert.Equal(assetId, lease.Version.AssetId);
            Assert.Equal(0, lease.Version.MetadataVersion);
            Assert.Equal(expectedSha, lease.Version.SourceSha256);
            Assert.Equal(expectedLength, lease.Version.SourceLength);
            Assert.Equal("audio/wav", lease.ContentType);
            Assert.True(lease.Content.CanRead);
            Assert.True(lease.Content.CanSeek);
            Assert.False(lease.Content.CanWrite);

            adapter = new RecordingAdapter(
                "direct",
                new WindowsMediaPlaybackAdapter(dispatcher),
                journal);
            Guid playbackId = Guid.NewGuid();
            AudioPlaybackObservation prepared = await adapter.PrepareAsync(
                playbackId,
                lease,
                resumePosition: null,
                token);
            Assert.Equal(AudioPlaybackState.Paused, prepared.State);
            Assert.NotNull(prepared.Position);
            Assert.True(prepared.Duration > TimeSpan.FromSeconds(2));
            TimeSpan preparedPosition = prepared.Position!.Value;

            await Task.Delay(TimeSpan.FromMilliseconds(300), token);
            AudioPlaybackObservation paused = await adapter.PauseAsync(
                playbackId,
                token);
            Assert.Equal(AudioPlaybackState.Paused, paused.State);
            Assert.NotNull(paused.Position);
            TimeSpan positionDelta =
                paused.Position!.Value - preparedPosition;
            Assert.InRange(
                positionDelta,
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(200));
            var recordingAdapter = Assert.IsType<RecordingAdapter>(adapter);
            Assert.Equal(
                0,
                recordingAdapter.PlayingObservationsBeforeExplicitPlay);
            Assert.Equal(
                0,
                recordingAdapter.BufferingObservationsBeforeExplicitPlay);

        }
        catch (Exception failure)
        {
            failures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            bool confirmed = true;
            if (adapter is not null)
            {
                IAudioPlaybackAdapter adapterToStop = adapter;
                confirmed = await failures.TryCleanupAsync(
                    "direct.adapter.stop",
                    () => adapterToStop.StopAsync(CancellationToken.None));
            }
            if (confirmed && lease is not null)
            {
                IAudioSourceLease leaseToDispose = lease;
                confirmed = await failures.TryCleanupAsync(
                    "direct.lease.dispose",
                    () => leaseToDispose.DisposeAsync().AsTask());
            }
            if (confirmed && adapter is not null)
            {
                IAudioPlaybackAdapter adapterToDispose = adapter;
                confirmed = await failures.TryCleanupAsync(
                    "direct.adapter.dispose",
                    () => adapterToDispose.DisposeAsync().AsTask());
            }
            if (confirmed && access is not null)
            {
                IAudioSourceAccess accessToDispose = access;
                confirmed = await failures.TryCleanupAsync(
                    "direct.access.dispose",
                    () => DisposeAccessAsync(accessToDispose).AsTask());
            }
            if (!confirmed)
            {
                failures.Retain(
                    "direct.cleanup_chain",
                    adapter,
                    lease,
                    access);
            }
            failures.Complete();
        }
    }

    private static async Task AssertApplicationSessionPlaybackAsync(
        IAudioSourceAccessFactory sourceFactory,
        IUiDispatcher dispatcher,
        Guid assetId,
        string expectedSha,
        long expectedLength,
        ConcurrentQueue<string> journal,
        CancellationToken token)
    {
        var source = new RecordingSourceFactory(
            sourceFactory,
            "session",
            journal);
        IAudioSourceAccess? access = null;
        AudioPlaybackSession? session = null;
        RecordingAccess? recordingAccess = null;
        RecordingAdapter? adapter = null;
        IAudioQueueProgressStore? store = null;
        var hub = new AudioSessionHub();
        var failures = new FailureTracker();
        bool closeAttempted = false;
        bool closeConfirmed = false;
        try
        {
            access = await source.CreateAsync(token);
            recordingAccess = Assert.IsType<RecordingAccess>(access);
            store =
                await new AudioQueueProgressStoreFactory(sourceFactory)
                    .CreateAsync(token);
            Assert.True(access.Binding.Matches(store.Binding));
            adapter = new RecordingAdapter(
                "session",
                new WindowsMediaPlaybackAdapter(dispatcher),
                journal);
            Guid entryId = Guid.NewGuid();
            var entry = new AudioQueueEntry(
                entryId,
                new AudioAssetReference(assetId, 0));
            session = hub.GetOrCreate(
                access,
                () => adapter,
                out bool sourceOwnedBySession,
                store);
            access = null;
            Assert.True(sourceOwnedBySession);

            await session.SetQueueAsync([entry], entryId, token);
            Assert.Equal(0, recordingAccess.OpenCalls);
            Assert.Equal(
                entryId,
                session.GetState().Queue.CurrentEntryId);
            await session.PlayAsync(token);
            AudioSessionState moving = await WaitForSessionAsync(
                session,
                state => state.Position > TimeSpan.FromMilliseconds(50)
                    && (state.State is AudioPlaybackState.Playing
                        or AudioPlaybackState.Buffering),
                token);
            Assert.Equal(1, recordingAccess.OpenCalls);
            Assert.True(moving.Duration > TimeSpan.FromSeconds(2));
            Assert.NotNull(moving.Source);
            Assert.Equal(assetId, moving.Source!.AssetId);
            Assert.Equal(expectedSha, moving.Source.SourceSha256);
            Assert.Equal(expectedLength, moving.Source.SourceLength);

            await session.PauseAsync(token);
            AudioSessionState paused = session.GetState();
            Assert.Equal(AudioPlaybackState.Paused, paused.State);
            Assert.True(
                paused.Position >= moving.Position,
                "Measured playback position must not move backwards on Pause.");

            TimeSpan seekTarget = TimeSpan.FromMilliseconds(250);
            await session.SeekAsync(seekTarget, token);
            AudioSessionState sought = session.GetState();
            Assert.NotNull(sought.Position);
            Assert.InRange(
                Math.Abs(
                    (sought.Position!.Value - seekTarget).TotalMilliseconds),
                0,
                200);

            await session.PlayAsync(token);
            await adapter.EndedObserved.WaitAsync(
                StateWaitTimeout,
                token);
            AudioSessionState ended = await WaitForSessionAsync(
                session,
                state => state.State == AudioPlaybackState.Stopped
                    && state.Queue.CurrentEntryId is null,
                token);
            Assert.Equal(AudioPlaybackState.Stopped, ended.State);
            Assert.Contains(
                "session.adapter.observation.Ended",
                journal);

            closeAttempted = true;
            await session.CloseAsync(token);
            AudioSessionState closed = session.GetState();
            if (!closed.IsClosed)
            {
                throw new AudioException(
                    AudioErrorCode.ReleaseUnknown,
                    new InvalidOperationException(
                        "audio.integration.close_not_confirmed"));
            }
            closeConfirmed = true;
            session = null;
        }
        catch (Exception failure)
        {
            failures.CapturePrimary(failure);
            throw;
        }
        finally
        {
            bool confirmed = true;
            if (session is not null && !closeAttempted)
            {
                AudioPlaybackSession sessionToClose = session;
                AudioSessionState state = sessionToClose.GetState();
                if (state.IsClosing
                    || state.State == AudioPlaybackState.ReleaseUnknown)
                {
                    failures.RecordCleanupFailure(
                        "session.close_prerequisite_unknown",
                        new AudioException(
                            AudioErrorCode.ReleaseUnknown,
                            new InvalidOperationException(
                                "audio.integration.close_prerequisite_unknown")));
                    confirmed = false;
                }
                else
                {
                    closeAttempted = true;
                    confirmed = await failures.TryCleanupAsync(
                        "session.close",
                        () => sessionToClose.CloseAsync(
                            CancellationToken.None));
                    closeConfirmed =
                        confirmed && sessionToClose.GetState().IsClosed;
                    if (confirmed && !closeConfirmed)
                    {
                        failures.RecordCleanupFailure(
                            "session.close_identity",
                            new AudioException(
                                AudioErrorCode.ReleaseUnknown,
                                new InvalidOperationException(
                                    "audio.integration.close_not_confirmed")));
                        confirmed = false;
                    }
                }
            }
            else if (session is not null && !closeConfirmed)
            {
                confirmed = false;
            }
            if (confirmed && access is not null)
            {
                IAudioSourceAccess accessToDispose = access;
                confirmed = await failures.TryCleanupAsync(
                    "session.unadopted_access.dispose",
                    () => DisposeAccessAsync(accessToDispose).AsTask());
            }
            if (confirmed)
            {
                confirmed = await failures.TryCleanupAsync(
                    "session.hub.dispose",
                    () => hub.DisposeAsync().AsTask());
            }
            if (!confirmed)
            {
                failures.Retain(
                    "session.cleanup_chain",
                    session,
                    adapter,
                    recordingAccess,
                    hub,
                    store,
                    access);
            }
            failures.Complete();
        }
    }

    private static async Task<AudioSessionState> WaitForSessionAsync(
        AudioPlaybackSession session,
        Func<AudioSessionState, bool> condition,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline =
            DateTimeOffset.UtcNow + StateWaitTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            AudioSessionState state = session.GetState();
            if (condition(state))
                return state;
            if (state.State is AudioPlaybackState.Failed
                or AudioPlaybackState.CodecUnknown
                or AudioPlaybackState.Unsupported
                or AudioPlaybackState.ReleaseUnknown)
            {
                throw new Xunit.Sdk.XunitException(
                    "MediaPlayer reached " + state.State
                    + " with error " + (state.ErrorCode ?? "Unknown") + ".");
            }
            await Task.Delay(
                TimeSpan.FromMilliseconds(40),
                cancellationToken);
        }
        throw new Xunit.Sdk.XunitException(
            "Timed out waiting for MediaPlayer session state.");
    }

    private static async ValueTask DisposeAccessAsync(
        IAudioSourceAccess access)
    {
        if (access is not IAsyncDisposable disposable)
        {
            throw new AudioException(
                AudioErrorCode.ReleaseUnknown,
                new InvalidOperationException(
                    "audio.access_dispose_unavailable"));
        }
        await disposable.DisposeAsync();
    }

    private static async Task<FixtureParentProof> VerifiedFixtureParentAsync(
        string root,
        Win32RootIdentityResolver resolver)
    {
        string candidatePath = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar);
        Assert.True(
            Directory.Exists(candidatePath),
            "The explicit owned fixture parent must already exist: "
            + candidatePath);
        IRootIdentityHandle? workspaceGuard = null;
        IRootIdentityHandle? candidateGuard = null;
        var failures = new FailureTracker();
        bool handedOff = false;
        try
        {
            workspaceGuard = resolver.Resolve(WorkspaceRoot());
            Assert.True(workspaceGuard.Snapshot.AncestryVerified);
            candidateGuard = resolver.Resolve(candidatePath);
            string canonical = candidateGuard.Snapshot.CanonicalPath;
            Assert.True(candidateGuard.Snapshot.AncestryVerified);
            Assert.True(
                candidateGuard.Snapshot.Identity
                    == workspaceGuard.Snapshot.Identity
                || candidateGuard.Snapshot.AncestorIdentities.Contains(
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
            Assert.Contains(allowed, parent =>
                Directory.Exists(parent)
                && IsWithin(canonical, parent));
            var proof = new FixtureParentProof(
                canonical,
                candidateGuard,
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
                if (candidateGuard is not null)
                {
                    IRootIdentityHandle guardToDispose = candidateGuard;
                    confirmed = await failures.TryCleanupAsync(
                        "fixture.parent_proof.dispose",
                        () =>
                        {
                            guardToDispose.Dispose();
                            return Task.CompletedTask;
                        });
                }
                if (confirmed && workspaceGuard is not null)
                {
                    IRootIdentityHandle guardToDispose = workspaceGuard;
                    confirmed = await failures.TryCleanupAsync(
                        "fixture.workspace_proof.dispose",
                        () =>
                        {
                            guardToDispose.Dispose();
                            return Task.CompletedTask;
                        });
                }
                if (!confirmed)
                    failures.Retain(
                        "fixture.parent_proof",
                        candidateGuard,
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
                "windows-media-player.workspace_required");
    }

    private sealed record FixtureParentProof(
        string CanonicalPath,
        IRootIdentityHandle Guard,
        IRootIdentityHandle WorkspaceGuard);

    private sealed class FailureTracker
    {
        private readonly List<Exception> _cleanupFailures = [];
        private readonly List<RetainedIntegrationResource> _retained = [];
        private Exception? _primaryFailure;

        public bool HasRetainedResources => _retained.Count != 0;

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
                failure.Data["audio.integration.cleanup_stage"] = stage;
                _cleanupFailures.Add(failure);
                return false;
            }
        }

        public void RecordCleanupFailure(
            string stage,
            Exception failure)
        {
            failure.Data["audio.integration.cleanup_stage"] = stage;
            _cleanupFailures.Add(failure);
        }

        public void Retain(string stage, params object?[] resources)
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
                "audio.integration.primary_and_cleanup",
                ordered);
            if (_retained.Count == 0)
                throw failure;
            foreach (RetainedIntegrationResource retained in _retained)
                RetainedResources.Enqueue(retained);
            throw new RetainedOwnershipException(
                failure,
                _retained.ToArray());
        }
    }

    private sealed record RetainedIntegrationResource(
        string Stage,
        string TypeName,
        object Resource);

    private sealed class RetainedOwnershipException(
        AggregateException failures,
        IReadOnlyList<RetainedIntegrationResource> retained)
        : AggregateException(
            "audio.integration.retained_ownership: "
                + string.Join(
                    ", ",
                    retained.Select(item =>
                        item.Stage + "=" + item.TypeName)),
            failures.InnerExceptions)
    {
        public IReadOnlyList<RetainedIntegrationResource> Retained
        {
            get;
        } = retained;
    }

    private static byte[] SilentWave(int sampleRate, TimeSpan duration)
    {
        int sampleCount = checked(
            (int)Math.Round(duration.TotalSeconds * sampleRate));
        int dataLength = checked(sampleCount * sizeof(short));
        var bytes = new byte[44 + dataLength];
        ReadOnlySpan<byte> riff = "RIFF"u8;
        ReadOnlySpan<byte> wave = "WAVEfmt "u8;
        ReadOnlySpan<byte> data = "data"u8;
        riff.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(
            bytes.AsSpan(4),
            36 + dataLength);
        wave.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(
            bytes.AsSpan(24),
            sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(
            bytes.AsSpan(28),
            sampleRate * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(
            bytes.AsSpan(32),
            sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        data.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(
            bytes.AsSpan(40),
            dataLength);
        return bytes;
    }

    private static void AssertSubsequence(
        IReadOnlyList<string> events,
        params string[] expected)
    {
        int cursor = 0;
        foreach (string item in events)
        {
            if (cursor < expected.Length && item == expected[cursor])
                cursor++;
        }
        Assert.Equal(expected.Length, cursor);
    }

    private sealed class RecordingSourceFactory(
        IAudioSourceAccessFactory inner,
        string prefix,
        ConcurrentQueue<string> journal)
        : IAudioSourceAccessFactory
    {
        public async Task<IAudioSourceAccess> CreateAsync(
            CancellationToken cancellationToken)
        {
            IAudioSourceAccess access =
                await inner.CreateAsync(cancellationToken);
            journal.Enqueue(prefix + ".access.create");
            return new RecordingAccess(access, prefix, journal);
        }
    }

    private sealed class RecordingAccess(
        IAudioSourceAccess inner,
        string prefix,
        ConcurrentQueue<string> journal)
        : IAudioSourceAccess, IAsyncDisposable
    {
        public AudioSpaceBinding Binding => inner.Binding;
        public int OpenCalls { get; private set; }

        public async Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            IAudioSourceLease lease =
                await inner.OpenAsync(asset, cancellationToken);
            OpenCalls++;
            journal.Enqueue(prefix + ".access.open");
            return new RecordingLease(lease, prefix, journal);
        }

        public async ValueTask DisposeAsync()
        {
            if (inner is not IAsyncDisposable disposable)
            {
                throw new AudioException(
                    AudioErrorCode.ReleaseUnknown,
                    new InvalidOperationException(
                        "audio.genuine_access_not_disposable"));
            }
            await disposable.DisposeAsync();
            journal.Enqueue(prefix + ".access.dispose");
        }
    }

    private sealed class RecordingLease(
        IAudioSourceLease inner,
        string prefix,
        ConcurrentQueue<string> journal)
        : IAudioSourceLease
    {
        private bool _released;

        public AudioSpaceBinding Binding => inner.Binding;
        public AudioSourceVersion Version => inner.Version;
        public Stream Content => inner.Content;
        public string? ContentType => inner.ContentType;

        public async ValueTask DisposeAsync()
        {
            if (_released)
                return;
            await inner.DisposeAsync();
            _released = true;
            journal.Enqueue(prefix + ".lease.dispose");
        }
    }

    private sealed class RecordingAdapter : IAudioPlaybackAdapter
    {
        private readonly IAudioPlaybackAdapter _inner;
        private readonly string _prefix;
        private readonly ConcurrentQueue<string> _journal;
        private readonly TaskCompletionSource _ended = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private int _playingBeforeExplicitPlay;
        private int _bufferingBeforeExplicitPlay;
        private int _playRequested;

        public RecordingAdapter(
            string prefix,
            IAudioPlaybackAdapter inner,
            ConcurrentQueue<string> journal)
        {
            _prefix = prefix;
            _inner = inner;
            _journal = journal;
            _inner.PlaybackChanged += observation =>
            {
                _journal.Enqueue(
                    _prefix + ".adapter.observation."
                    + observation.State);
                if (observation.State == AudioPlaybackState.Ended)
                    _ended.TrySetResult();
                if (Volatile.Read(ref _playRequested) == 0)
                {
                    if (observation.State == AudioPlaybackState.Playing)
                        Interlocked.Increment(
                            ref _playingBeforeExplicitPlay);
                    else if (observation.State == AudioPlaybackState.Buffering)
                        Interlocked.Increment(
                            ref _bufferingBeforeExplicitPlay);
                }
                PlaybackChanged?.Invoke(observation);
            };
        }

        public event Action<AudioPlaybackObservation>? PlaybackChanged;
        public Task EndedObserved => _ended.Task;
        public int PlayingObservationsBeforeExplicitPlay =>
            Volatile.Read(ref _playingBeforeExplicitPlay);
        public int BufferingObservationsBeforeExplicitPlay =>
            Volatile.Read(ref _bufferingBeforeExplicitPlay);

        public async Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken)
        {
            AudioPlaybackObservation result = await _inner.PrepareAsync(
                playbackId,
                source,
                resumePosition,
                cancellationToken);
            _journal.Enqueue(
                _prefix + ".adapter.prepare." + result.State);
            return result;
        }

        public async Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            Volatile.Write(ref _playRequested, 1);
            AudioPlaybackObservation result = await _inner.PlayAsync(
                playbackId,
                cancellationToken);
            _journal.Enqueue(
                _prefix + ".adapter.play." + result.State);
            return result;
        }

        public async Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            AudioPlaybackObservation result = await _inner.PauseAsync(
                playbackId,
                cancellationToken);
            _journal.Enqueue(
                _prefix + ".adapter.pause." + result.State);
            return result;
        }

        public async Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken)
        {
            AudioPlaybackObservation result = await _inner.SeekAsync(
                playbackId,
                position,
                cancellationToken);
            _journal.Enqueue(
                _prefix + ".adapter.seek." + result.State);
            return result;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            await _inner.StopAsync(cancellationToken);
            _journal.Enqueue(_prefix + ".adapter.stop");
        }

        public async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync();
            _journal.Enqueue(_prefix + ".adapter.dispose");
        }
    }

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
}
