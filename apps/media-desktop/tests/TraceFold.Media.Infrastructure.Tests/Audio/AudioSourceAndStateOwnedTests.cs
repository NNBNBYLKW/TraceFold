using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Audio;

/// <summary>
/// UNEXECUTED OWNED DEFINITIONS. Separate Main effect authorization required:
/// body-only SID/Win32/private JSON/owned SQLite+migrations/file reads+mutation.
/// Existing workspace.cache/tmp only, fresh exclusive GUID leaf, all retained.
/// Source/store are real; the player is a no-play sentinel only. No decoder,
/// playback/device, Host/GUI/process, user roots, production factory or D1 run.
/// </summary>
[Trait("Effects", "OwnedNativeSqliteAudioSourceAndState")]
public sealed class AudioSourceAndStateOwnedTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_selected_host_source_and_revision_store_reopen_paused_without_opening_source(bool managed)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("audio.fixture_windows_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle workspace = resolver.Resolve(ComicFixtures.WorkspaceRoot());
        using IRootIdentityHandle cache = resolver.Resolve(Path.Combine(ComicFixtures.WorkspaceRoot(), ".cache", "tmp"));
        Assert.True(cache.Snapshot.AncestryVerified);
        Assert.Contains(workspace.Snapshot.Identity, cache.Snapshot.AncestorIdentities);
        string fixture = Path.Combine(cache.Snapshot.CanonicalPath, "audio-owned-" + Guid.NewGuid().ToString("N"));
        Assert.True(OwnedSpaceDirectory.TryCreate(fixture, new List<string>()));
        using IRootIdentityHandle fixtureGuard = resolver.Resolve(fixture);
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value ?? throw new InvalidOperationException("audio.fixture_sid_required");
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(Path.Combine(fixture, "control"), sid),
            resolver, Guid.NewGuid());
        await using Host first = await StartAsync(coordinator, resolver, fixture, managed, null, token);
        var contexts = new Contexts(first.Paths.DatabasePath);
        byte[] wave = Wave();
        string source = Path.Combine(first.Library, "source.wav");
        Guid assetId = Guid.NewGuid();
        string sha = Convert.ToHexString(SHA256.HashData(wave));
        IDisposable? setup = first.Legacy is null ? null : await first.Legacy.BeginUseAsync([first.Paths.RootDirectory], token);
        using (setup)
        {
            if (!managed)
            {
                using (var ownedDb = new FileStream(first.Paths.DatabasePath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                await using MediaDesktopDbContext migration = await contexts.CreateDbContextAsync(token);
                await migration.Database.MigrateAsync(token);
            }
            await new EfDirectorySettingsStore(contexts).SaveAsync(new LibraryFolders(first.Inbox, first.Library,
                first.Paths.DefaultWorkDirectory), token);
            await WriteNewAsync(source, wave, token);
            await WriteNewAsync(Path.Combine(fixture, "before-change.bin"), wave, token);
            await using (MediaDesktopDbContext seed = await contexts.CreateDbContextAsync(token))
            {
                seed.MediaAssets.Add(new MediaAssetRow { Id = assetId, MediaKind = MediaKind.Audio, ActualFilename = "source.wav",
                    RelativePath = "source.wav", NormalizedRelativePath = "SOURCE.WAV", Size = wave.Length, Sha256 = sha,
                    MetadataVersion = 0, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow });
                await seed.SaveChangesAsync(token);
            }
        }
        AudioPersistentSnapshot snapshot;
        await using (var factory = Factory(contexts, first, coordinator, resolver))
        {
            IAudioSourceAccess access = await factory.CreateAsync(token);
            await using IAsyncDisposable accessOwner = Assert.IsAssignableFrom<IAsyncDisposable>(access);
            Assert.Equal(managed ? SpaceIdentityState.Assigned : SpaceIdentityState.LegacyUnassigned, access.Binding.IdentityState);
            Assert.Equal(first.Managed?.Context.SpaceId, access.Binding.ManagedSpaceId);
            IAudioQueueProgressStore store = await new AudioQueueProgressStoreFactory(factory).CreateAsync(token);
            Assert.True(access.Binding.Matches(store.Binding));
            Assert.Null(await store.LoadAsync(token));
            var asset = new AudioAssetReference(assetId, 0);
            AudioSourceVersion version;
            await using (IAudioSourceLease lease = await access.OpenAsync(asset, token))
            {
                Assert.True(access.Binding.Matches(lease.Binding));
                version = lease.Version;
                Assert.Equal(assetId, version.AssetId);
                Assert.Equal(0, version.MetadataVersion);
                Assert.Equal(sha, version.SourceSha256);
                Assert.Equal(wave.Length, version.SourceLength);
                Assert.True(lease.Content.CanRead);
                Assert.True(lease.Content.CanSeek);
                Assert.False(lease.Content.CanWrite);
                Assert.Equal("audio/wav", lease.ContentType);
                using var measured = new MemoryStream();
                await lease.Content.CopyToAsync(measured, token);
                Assert.Equal(wave, measured.ToArray());
                lease.Content.Position = 0;
                Assert.Throws<IOException>(() =>
                {
                    using var forbiddenWriter = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.None);
                });
            }
            AudioException stale = await Assert.ThrowsAsync<AudioException>(() => access.OpenAsync(new AudioAssetReference(assetId, 1), token));
            Assert.Equal(AudioErrorCode.SourceChanged, stale.Code);
            AudioException missing = await Assert.ThrowsAsync<AudioException>(() => access.OpenAsync(new AudioAssetReference(Guid.NewGuid(), 0), token));
            Assert.Equal(AudioErrorCode.SourceUnavailable, missing.Code);
            Guid entryId = Guid.NewGuid();
            snapshot = new AudioPersistentSnapshot(AudioPersistentSnapshot.CurrentSchemaVersion,
                AudioPersistentSpaceKey.FromBinding(access.Binding), [new AudioQueueEntry(entryId, asset)], entryId,
                new Dictionary<Guid, AudioSavedProgress> { [entryId] = new(version, TimeSpan.Zero, null, false) },
                AudioRepeatMode.Off, false, [entryId]);
            AudioStateSaveResult saved = await store.SaveAsync(0, snapshot, token);
            Assert.Equal(AudioStateSaveStatus.Saved, saved.Status);
            Assert.Equal(1, saved.Revision);
            AudioStateSaveResult conflict = await store.SaveAsync(0, snapshot, token);
            Assert.Equal(AudioStateSaveStatus.VersionConflict, conflict.Status);
            Assert.Equal(1, conflict.Revision);
            AudioStoredSession loaded = Assert.IsType<AudioStoredSession>(await store.LoadAsync(token));
            Assert.Equal(1, loaded.Revision);
            Assert.Equal(snapshot.Entries, loaded.Snapshot.Entries);
            var wrongKey = new AudioPersistentSpaceKey(snapshot.Space.Kind, snapshot.Space.ManagedSpaceId,
                workspace.Snapshot.Identity, snapshot.Space.DatabasePath, snapshot.Space.LibraryRoot);
            Assert.Equal(AudioStateCodec.RestoreMappingRequiredCode, (await Assert.ThrowsAsync<AudioException>(() =>
                store.SaveAsync(1, snapshot with { Space = wrongKey }, token))).Code);
        }
        await first.DrainAsync(token);
        Assert.Empty(Registry(fixture).WriterSessions);

        await using Host reopened = await StartAsync(coordinator, resolver, fixture, managed, first.Managed?.Context.SpaceId, token);
        byte[] changed = wave.ToArray(); changed[^1] ^= 1;
        using (IDisposable? edit = reopened.Legacy is null ? null : await reopened.Legacy.BeginUseAsync([reopened.Paths.RootDirectory], token))
        {
            await WriteNewAsync(Path.Combine(fixture, "changed-content.bin"), changed, token);
            await File.WriteAllBytesAsync(source, changed, token); // Exact new editable fixture; before-image is retained.
        }
        await using var secondFactory = Factory(new Contexts(reopened.Paths.DatabasePath), reopened, coordinator, resolver);
        IAudioSourceAccess restoredAccess = await secondFactory.CreateAsync(token);
        IAudioQueueProgressStore restoredStore = await new AudioQueueProgressStoreFactory(secondFactory).CreateAsync(token);
        AudioStoredSession restored;
        using (var lockedSource = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            restored = Assert.IsType<AudioStoredSession>(await restoredStore.LoadAsync(token));
            Assert.Equal(1, restored.Revision); // Load does not open source content.
            var noPlayer = new NoPlaySentinel();
            await using var session = new AudioPlaybackSession(restoredAccess, noPlayer, restoredStore);
            await session.RestoreSavedAsync(token);
            Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
            Assert.Equal(0, noPlayer.PrepareCalls);
            Assert.Equal(snapshot.Entries, session.GetState().Queue.Entries);
            Assert.Equal(snapshot.Progress, session.GetState().Queue.Progress);
            await session.CloseAsync(token);
        }
        IAudioSourceAccess check = await secondFactory.CreateAsync(token);
        await using IAsyncDisposable checkOwner = Assert.IsAssignableFrom<IAsyncDisposable>(check);
        Assert.Equal(AudioErrorCode.SourceChanged, (await Assert.ThrowsAsync<AudioException>(() =>
            check.OpenAsync(new AudioAssetReference(assetId, 0), token))).Code);
        using (IDisposable? edit = reopened.Legacy is null ? null : await reopened.Legacy.BeginUseAsync([reopened.Paths.RootDirectory], token))
            await File.WriteAllBytesAsync(source, wave, token); // Both distinct mutation images remain retained above.
        IAudioSourceLease held = await check.OpenAsync(new AudioAssetReference(assetId, 0), token);
        if (reopened.Legacy is not null)
        {
            SpaceClaimException active = await Assert.ThrowsAsync<SpaceClaimException>(async () => await reopened.Legacy.CompleteDrainAsync(token));
            Assert.Equal("writer.outstanding_uses", active.Code);
        }
        else
        {
            AggregateException active = Assert.ThrowsAny<AggregateException>(() => reopened.Managed!.Dispose());
            Assert.True(SpacesFailureFacts.TryRead(active, out SpacesFailureFacts? facts));
            Assert.Contains(facts.CleanupFailures, failure => failure is SpaceClaimException known && known.Code == "writer.operations_not_drained");
        }
        Assert.Equal(AudioErrorCode.ContextMismatch, Assert.Throws<AudioException>(() => held.Content).Code);
        await held.DisposeAsync();
        await checkOwner.DisposeAsync();
        await secondFactory.DisposeAsync();
        if (reopened.Legacy is not null)
        {
            await reopened.DrainAsync(token);
            Assert.Empty(Registry(fixture).WriterSessions);
        }
        else
        {
            Assert.Equal(WriterSessionState.CrashedUnconfirmed, Assert.Single(Registry(fixture).WriterSessions).State);
            Assert.Single(Registry(fixture).Ownerships); // Forced parent close is explicitly not successful drain.
        }
    }

    private static AudioSourceAccessFactory Factory(Contexts contexts, Host host, JsonRootClaimCoordinator coordinator,
        Win32RootIdentityResolver resolver) => new(contexts, host.Paths,
        new DirectorySettingsService(new LocalDirectoryProbe(), new EfDirectorySettingsStore(contexts),
            currentLibraryRootRoleBinder: host.Legacy as ICurrentLibraryRootRoleBinder), coordinator,
        host.Managed, host.Legacy, resolver);

    private static async Task<Host> StartAsync(JsonRootClaimCoordinator coordinator, Win32RootIdentityResolver resolver,
        string fixture, bool managed, SpaceId? existingId, CancellationToken token)
    {
        if (managed)
        {
            SpaceId id = existingId ?? (await new ManagedSpaceCreationService(coordinator, resolver).CreateAsync(
                new ManagedSpaceCreationRequest("Audio", fixture, "data", ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token)).SpaceId;
            SpaceContext selected = await coordinator.ResolveRegisteredReadyAsync(id, token);
            IRootClaimLease lease = await coordinator.AcquireAsync(new RootClaimRequest(selected, RootClaimOperation.OpenExistingSpace,
                RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
            string root = selected.DataRoot.CanonicalPath;
            return new Host(new AppDataPaths(root, Path.Combine(root, "database", "space.db"), Path.Combine(root, "logs"), Path.Combine(root, "work")),
                Path.Combine(root, "inbox"), Path.Combine(root, "library"), lease, null);
        }
        ILegacyStartupSession legacy = await coordinator.BeginLegacyStartupAsync(Path.Combine(fixture, "data"), token);
        string data = legacy.StartupPaths.RootDirectory;
        foreach (string leaf in new[] { "inbox", "library" })
            if (!Directory.Exists(Path.Combine(data, leaf)))
            {
                using ILegacyCreatedRootUse created = await legacy.CreateContainedRootAsync(data, leaf, token);
            }
        return new Host(legacy.StartupPaths, Path.Combine(data, "inbox"), Path.Combine(data, "library"), null, legacy);
    }

    private sealed record Host(AppDataPaths Paths, string Inbox, string Library, IRootClaimLease? Managed,
        ILegacyStartupSession? Legacy) : IAsyncDisposable
    {
        public async Task DrainAsync(CancellationToken token)
        {
            if (Legacy is not null) await Legacy.CompleteDrainAsync(token);
            else await Managed!.DisposeAsync();
        }
        public async ValueTask DisposeAsync()
        { if (Legacy is not null) await Legacy.DisposeAsync(); else await Managed!.DisposeAsync(); }
    }
    private sealed class Contexts(string database) : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()).Options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(CreateDbContext()); }
    }
    private static byte[] Wave() => [82,73,70,70,40,0,0,0,87,65,86,69,102,109,116,32,16,0,0,0,1,0,1,0,
        64,31,0,0,128,62,0,0,2,0,16,0,100,97,116,97,4,0,0,0,0,0,0,0];
    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    { await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); await file.WriteAsync(bytes, token); }
    private static SpaceRegistryDocument Registry(string root) => SpaceRegistryCodec.Deserialize(File.ReadAllBytes(Path.Combine(root, "control", "spaces-registry.json")));
    private sealed class NoPlaySentinel : IAudioPlaybackAdapter
    {
        public int PrepareCalls;
        public event Action<AudioPlaybackObservation>? PlaybackChanged { add { } remove { } }
        public Task<AudioPlaybackObservation> PrepareAsync(Guid id, IAudioSourceLease source, TimeSpan? resume, CancellationToken ct)
        { PrepareCalls++; throw new InvalidOperationException("test.restore_must_not_prepare"); }
        public Task<AudioPlaybackObservation> PlayAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("test.restore_must_not_play");
        public Task<AudioPlaybackObservation> PauseAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("test.restore_must_not_pause_player");
        public Task<AudioPlaybackObservation> SeekAsync(Guid id, TimeSpan position, CancellationToken ct) => throw new InvalidOperationException("test.restore_must_not_seek");
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
