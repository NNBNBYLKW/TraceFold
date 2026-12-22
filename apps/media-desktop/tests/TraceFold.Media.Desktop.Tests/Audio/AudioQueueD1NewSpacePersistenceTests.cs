using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

public sealed class AudioQueueD1NewSpacePersistenceTests(
    ITestOutputHelper output)
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task New_space_restore_reopens_persisted_queue_without_playing()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string fixtureRoot = Directory
            .CreateTempSubdirectory("tracefold-audio-d1-")
            .FullName;
        output.WriteLine($"fixtureRoot={fixtureRoot}");

        var resolver = new Win32RootIdentityResolver();
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value
            ?? throw new InvalidOperationException(
                "audio-d1.windows_user_scope_required");
        string namespaceDirectory =
            Path.Combine(fixtureRoot, "registry");
        string spacesParent =
            Path.Combine(fixtureRoot, "spaces");
        string backupParent =
            Path.Combine(fixtureRoot, "backups");
        string restoreParent =
            Path.Combine(fixtureRoot, "restore");
        Directory.CreateDirectory(spacesParent);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);

        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, sid),
            resolver,
            Guid.NewGuid());
        ManagedSpaceCreationResult source =
            await new ManagedSpaceCreationService(
                coordinator,
                resolver).CreateAsync(
                new ManagedSpaceCreationRequest(
                    "Audio source",
                    spacesParent,
                    "source",
                    ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                token);
        Assert.True(source.Ready);
        SpaceContext sourceContext =
            await coordinator.ResolveRegisteredReadyAsync(
                source.SpaceId,
                token);

        Guid currentAssetId = Guid.NewGuid();
        Guid otherAssetId = Guid.NewGuid();
        Guid currentEntryId = Guid.NewGuid();
        Guid otherEntryId = Guid.NewGuid();
        byte[] currentBytes = [1, 3, 5, 7, 9, 11];
        byte[] otherBytes = [2, 4, 6, 8, 10, 12, 14];
        string currentSha = Convert.ToHexString(
            SHA256.HashData(currentBytes));
        string otherSha = Convert.ToHexString(
            SHA256.HashData(otherBytes));
        string sourceLibrary = Path.Combine(
            sourceContext.DataRoot.CanonicalPath,
            SpaceDescriptorContract.LibraryDirectory);
        string sourceInbox = Path.Combine(
            sourceContext.DataRoot.CanonicalPath,
            "inbox");
        string sourceWork = Path.Combine(
            sourceContext.DataRoot.CanonicalPath,
            "work");
        Directory.CreateDirectory(sourceLibrary);
        Directory.CreateDirectory(sourceInbox);
        Directory.CreateDirectory(sourceWork);
        string currentPath =
            Path.Combine(sourceLibrary, "same-current.wav");
        string otherPath =
            Path.Combine(sourceLibrary, "same-other.wav");
        await File.WriteAllBytesAsync(currentPath, currentBytes, token);
        await File.WriteAllBytesAsync(otherPath, otherBytes, token);

        AudioPersistentSnapshot original;
        long sourceRevision;
        await using (IRootClaimLease sourceLease =
            await coordinator.AcquireAsync(
                Open(sourceContext),
                token))
        {
            var contexts =
                new ContextFactory(source.Paths.DatabasePath);
            await new EfDirectorySettingsStore(contexts).SaveAsync(
                new LibraryFolders(
                    sourceInbox,
                    sourceLibrary,
                    sourceWork),
                token);
            await using (MediaDesktopDbContext database =
                await contexts.CreateDbContextAsync(token))
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                database.MediaAssets.AddRange(
                    AudioAsset(
                        currentAssetId,
                        "same-current.wav",
                        currentBytes.Length,
                        currentSha,
                        now),
                    AudioAsset(
                        otherAssetId,
                        "same-other.wav",
                        otherBytes.Length,
                        otherSha,
                        now));
                await database.SaveChangesAsync(token);
                database.AudioMetadata.AddRange(
                    new AudioMetadataRow
                    {
                        MediaAssetId = currentAssetId,
                        Title = "Current Lantern",
                        TitleOrigin =
                            TraceFold.Media.Application.Metadata
                                .AudioMetadataOrigin.FfprobeFormatTags
                    },
                    new AudioMetadataRow
                    {
                        MediaAssetId = otherAssetId,
                        Title = "Other Beacon",
                        TitleOrigin =
                            TraceFold.Media.Application.Metadata
                                .AudioMetadataOrigin.FfprobeStreamTags
                    });
                await database.SaveChangesAsync(token);
            }

            var settings = new DirectorySettingsService(
                new LocalDirectoryProbe(),
                new EfDirectorySettingsStore(contexts));
            await using (var sourceFactory =
                new AudioSourceAccessFactory(
                    contexts,
                    source.Paths,
                    settings,
                    coordinator,
                    managedSpaceLease: sourceLease,
                    identityProbe: resolver))
            {
                IAudioSourceAccess access =
                    await sourceFactory.CreateAsync(token);
                await using IAsyncDisposable accessOwner =
                    Assert.IsAssignableFrom<IAsyncDisposable>(access);
                IAudioQueueProgressStore store =
                    await new AudioQueueProgressStoreFactory(
                        sourceFactory).CreateAsync(token);
                original = Snapshot(access.Binding);
                AudioStateSaveResult saved =
                    await store.SaveAsync(0, original, token);
                Assert.Equal(AudioStateSaveStatus.Saved, saved.Status);
                sourceRevision = saved.Revision;
            }

            var reopenedSettings = new DirectorySettingsService(
                new LocalDirectoryProbe(),
                new EfDirectorySettingsStore(contexts));
            await using (var reopenedFactory =
                new AudioSourceAccessFactory(
                    contexts,
                    source.Paths,
                    reopenedSettings,
                    coordinator,
                    managedSpaceLease: sourceLease,
                    identityProbe: resolver))
            {
                IAudioQueueProgressStore reopenedStore =
                    await new AudioQueueProgressStoreFactory(
                        reopenedFactory).CreateAsync(token);
                AudioStoredSession stored =
                    Assert.IsType<AudioStoredSession>(
                        await reopenedStore.LoadAsync(token));
                Assert.Equal(sourceRevision, stored.Revision);
                Assert.Equal(
                    currentEntryId,
                    stored.Snapshot.CurrentEntryId);
                Assert.Equal(
                    [currentEntryId, otherEntryId],
                    stored.Snapshot.Entries.Select(entry =>
                        entry.EntryId));
            }
        }

        byte[] sourceBefore = await File.ReadAllBytesAsync(
            source.Paths.DatabasePath,
            token);
        var backupService = new SqliteUserDataBackupService(
            rootIdentityProbe: resolver);
        UserDataBackupCreationResult backup =
            await backupService.CreateAsync(
                new UserDataBackupCreateRequest(
                    source.Paths.DatabasePath,
                    sourceContext.DataRoot.CanonicalPath,
                    backupParent,
                    "audio-queue-d1",
                    UserDataBackupSourceSpaceState.Assigned,
                    source.SpaceId.Value.ToString("D"),
                    "desktop-tests",
                    Array.Empty<UserDataBackupRootReference>(),
                    IncludeOriginals: true,
                    OriginalSelections:
                    [
                        Selection(
                            "same-current.wav",
                            currentBytes,
                            currentSha),
                        Selection(
                            "same-other.wav",
                            otherBytes,
                            otherSha)
                    ]),
                token);
        UserDataBackupInspection inspection =
            await backupService.InspectAsync(
                backup.ManifestPath,
                token);
        Assert.Equal(
            UserDataBackupCompleteness.CompleteWithOriginals,
            inspection.Manifest.Completeness);

        var stager = new UserDataRestoreStager(
            backupService,
            rootIdentityProbe: resolver);
        UserDataRestorePreview staged = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "audio-queue"),
            token);
        var preparer = new UserDataRestoreNewSpacePreparer(
            coordinator,
            rootIdentityProbe: resolver);
        UserDataRestorePreparedNewSpace prepared =
            await preparer.PrepareAsync(
                new UserDataRestoreNewSpaceRequest(
                    staged,
                    new SpaceDescriptor(
                        source.SpaceId,
                        "Audio target"),
                    spacesParent,
                    "target",
                    UserDataRestoreNewSpaceCreationMode
                        .CreateInExistingNamespace),
                token);
        UserDataRestoreAppliedNewSpace applied =
            await preparer.ApplyNewAsync(prepared, token);
        Assert.Equal(
            UserDataRestoreNewSpaceState.Applied,
            applied.State);
        Assert.NotEqual(source.SpaceId, applied.SpaceId);

        var reopenedCoordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, sid),
            new Win32RootIdentityResolver(),
            Guid.NewGuid());
        SpaceContext targetContext =
            await reopenedCoordinator.ResolveRegisteredReadyAsync(
                applied.SpaceId,
                token);
        Assert.NotEqual(
            sourceContext.DataRoot.Identity,
            targetContext.DataRoot.Identity);
        string targetLibrary = Path.Combine(
            targetContext.DataRoot.CanonicalPath,
            SpaceDescriptorContract.LibraryDirectory);
        string targetCurrent =
            Path.Combine(targetLibrary, "same-current.wav");
        string targetOther =
            Path.Combine(targetLibrary, "same-other.wav");
        Assert.Equal(
            currentBytes,
            await File.ReadAllBytesAsync(targetCurrent, token));
        Assert.Equal(
            otherBytes,
            await File.ReadAllBytesAsync(targetOther, token));

        await using IRootClaimLease targetLease =
            await reopenedCoordinator.AcquireAsync(
                Open(targetContext),
                token);
        var targetPaths = new AppDataPaths(
            targetContext.DataRoot.CanonicalPath,
            applied.DatabasePath,
            Path.Combine(
                targetContext.DataRoot.CanonicalPath,
                "logs"),
            Path.Combine(
                targetContext.DataRoot.CanonicalPath,
                "work"));
        var targetContexts =
            new ContextFactory(targetPaths.DatabasePath);
        var targetSettings = new DirectorySettingsService(
            new LocalDirectoryProbe(),
            new EfDirectorySettingsStore(targetContexts));
        await using var targetFactory =
            new AudioSourceAccessFactory(
                targetContexts,
                targetPaths,
                targetSettings,
                reopenedCoordinator,
                managedSpaceLease: targetLease,
                identityProbe: resolver);
        IAudioQueueProgressStore targetStore =
            await new AudioQueueProgressStoreFactory(
                targetFactory).CreateAsync(token);
        AudioStoredSession restored =
            Assert.IsType<AudioStoredSession>(
                await targetStore.LoadAsync(token));
        Assert.Equal(sourceRevision + 1, restored.Revision);
        Assert.True(restored.Snapshot.Space.Matches(
            targetStore.Binding));
        Assert.Equal(
            applied.SpaceId.Value,
            restored.Snapshot.Space.ManagedSpaceId);
        Assert.Equal(
            currentEntryId,
            restored.Snapshot.CurrentEntryId);
        Assert.Equal(
            [currentEntryId, otherEntryId],
            restored.Snapshot.Entries.Select(entry =>
                entry.EntryId));
        Assert.Equal(
            [currentAssetId, otherAssetId],
            restored.Snapshot.Entries.Select(entry =>
                entry.Asset.AssetId));
        Assert.Equal(
            TimeSpan.FromSeconds(3),
            restored.Snapshot.Progress[currentEntryId].Position);
        Assert.False(
            restored.Snapshot.Progress[currentEntryId].Completed);
        Assert.Equal(
            [otherEntryId, currentEntryId],
            restored.Snapshot.PlaybackOrder);

        await using MediaDesktopDbContext targetDatabase =
            await targetContexts.CreateDbContextAsync(token);
        MediaAssetRow[] restoredAssets =
            await targetDatabase.MediaAssets
                .AsNoTracking()
                .Where(row =>
                    row.Id == currentAssetId
                    || row.Id == otherAssetId)
                .OrderBy(row => row.ActualFilename)
                .ToArrayAsync(token);
        Assert.Collection(
            restoredAssets,
            row =>
            {
                Assert.Equal(currentAssetId, row.Id);
                Assert.Equal(
                    "Same displayed title",
                    row.DisplayName);
            },
            row =>
            {
                Assert.Equal(otherAssetId, row.Id);
                Assert.Equal(
                    "Same displayed title",
                    row.DisplayName);
            });
        AudioMetadataRow[] restoredTitles =
            await targetDatabase.AudioMetadata
                .AsNoTracking()
                .Where(row =>
                    row.MediaAssetId == currentAssetId
                    || row.MediaAssetId == otherAssetId)
                .OrderBy(row => row.MediaAssetId)
                .ToArrayAsync(token);
        Assert.Equal(2, restoredTitles.Length);
        Assert.Contains(
            restoredTitles,
            row =>
                row.MediaAssetId == currentAssetId
                && row.Title == "Current Lantern"
                && row.TitleOrigin
                    == TraceFold.Media.Application.Metadata
                        .AudioMetadataOrigin.FfprobeFormatTags);
        Assert.Contains(
            restoredTitles,
            row =>
                row.MediaAssetId == otherAssetId
                && row.Title == "Other Beacon"
                && row.TitleOrigin
                    == TraceFold.Media.Application.Metadata
                        .AudioMetadataOrigin.FfprobeStreamTags);

        IAudioSourceAccess targetAccess =
            await targetFactory.CreateAsync(token);
        await using IAsyncDisposable targetAccessOwner =
            Assert.IsAssignableFrom<IAsyncDisposable>(targetAccess);
        var player = new NoPlayAudioAdapter();
        using (new FileStream(
            targetCurrent,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            await using var session = new AudioPlaybackSession(
                targetAccess,
                player,
                targetStore);
            await session.RestoreSavedAsync(token);
            AudioSessionState paused = session.GetState();
            Assert.Equal(AudioPlaybackState.Paused, paused.State);
            Assert.Null(paused.Source);
            Assert.Equal(
                currentEntryId,
                paused.Queue.CurrentEntryId);
            Assert.Equal(
                [currentEntryId, otherEntryId],
                paused.Queue.Entries.Select(entry =>
                    entry.EntryId));
            Assert.Equal(0, player.PrepareCalls);
            Assert.Equal(0, player.PlayCalls);
            await session.CloseAsync(token);
        }

        Assert.Equal(
            sourceBefore,
            await File.ReadAllBytesAsync(
                source.Paths.DatabasePath,
                token));
        await File.WriteAllBytesAsync(
            targetOther,
            [99, 98, 97],
            token);
        Assert.Equal(
            otherBytes,
            await File.ReadAllBytesAsync(otherPath, token));

        AudioPersistentSnapshot Snapshot(AudioSpaceBinding binding)
        {
            var current = new AudioQueueEntry(
                currentEntryId,
                new AudioAssetReference(currentAssetId, 1));
            var other = new AudioQueueEntry(
                otherEntryId,
                new AudioAssetReference(otherAssetId, 1));
            return new AudioPersistentSnapshot(
                AudioPersistentSnapshot.CurrentSchemaVersion,
                AudioPersistentSpaceKey.FromBinding(binding),
                [current, other],
                currentEntryId,
                new Dictionary<Guid, AudioSavedProgress>
                {
                    [currentEntryId] = new(
                        new AudioSourceVersion(
                            currentAssetId,
                            1,
                            currentSha,
                            currentBytes.Length),
                        TimeSpan.FromSeconds(3),
                        TimeSpan.FromSeconds(120),
                        false),
                    [otherEntryId] = new(
                        new AudioSourceVersion(
                            otherAssetId,
                            1,
                            otherSha,
                            otherBytes.Length),
                        TimeSpan.FromSeconds(7),
                        TimeSpan.FromSeconds(90),
                        false)
                },
                AudioRepeatMode.All,
                Shuffle: true,
                PlaybackOrder:
                    [otherEntryId, currentEntryId]);
        }
    }

    private static UserDataBackupOriginalSelection Selection(
        string relativePath,
        byte[] bytes,
        string sha256) =>
        new(
            UserDataBackupOriginalRootKey.Library,
            relativePath,
            Version: "1",
            bytes.LongLength,
            sha256);

    private static MediaAssetRow AudioAsset(
        Guid assetId,
        string filename,
        long length,
        string sha256,
        DateTimeOffset now) =>
        new()
        {
            Id = assetId,
            MediaKind = MediaKind.Audio,
            ActualFilename = filename,
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            StorageRoot = LibraryStorageRoot.Library,
            DisplayName = "Same displayed title",
            Size = length,
            Sha256 = sha256,
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

    private static RootClaimRequest Open(SpaceContext context) =>
        new(
            context,
            RootClaimOperation.OpenExistingSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly,
            []);

    private sealed class NoPlayAudioAdapter : IAudioPlaybackAdapter
    {
        public int PrepareCalls;
        public int PlayCalls;

        public event Action<AudioPlaybackObservation>?
            PlaybackChanged
        {
            add { }
            remove { }
        }

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid id,
            IAudioSourceLease source,
            TimeSpan? resume,
            CancellationToken ct)
        {
            PrepareCalls++;
            throw new InvalidOperationException(
                "audio-d1.restore_must_not_prepare");
        }

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid id,
            CancellationToken ct)
        {
            PlayCalls++;
            throw new InvalidOperationException(
                "audio-d1.restore_must_not_play");
        }

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid id,
            CancellationToken ct) =>
            throw new InvalidOperationException(
                "audio-d1.restore_must_not_pause_player");

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid id,
            TimeSpan position,
            CancellationToken ct) =>
            throw new InvalidOperationException(
                "audio-d1.restore_must_not_seek");

        public Task StopAsync(CancellationToken ct) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() =>
            ValueTask.CompletedTask;
    }

    private sealed class ContextFactory(
        string databasePath) :
        IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(
                new DbContextOptionsBuilder<
                    MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Mode = SqliteOpenMode.ReadWrite,
                            Pooling = false
                        }.ToString())
                    .Options);

        public Task<MediaDesktopDbContext>
            CreateDbContextAsync(
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }
}
