using System.Security.Principal;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

/// <summary>
/// SOURCE DEFINITIONS ONLY. Body-only actual SID/Win32 identity/session/JSON and
/// SQLite migrations/backup/sanitize/rebase/reopen. No production factory,
/// LocalAppData namespace, Host/UI/process/user DB. Fresh explicit workspace
/// cache fixture only. Failure/success leaves retained; only product exact-child
/// cleanup may remove its own staging contents. This class needs separate run authority.
/// </summary>
[Trait("Effects", "OwnedNativeFilesystemSqliteLiveSessions")]
public sealed class UserDataProtectionLiveSessionOwnedIntegrationTests
{
    /// <summary>
    /// New SelectedOriginals cross-root D1 definition only. Real target source
    /// access is explicit; App RestoreSaved uses a no-play sentinel. Not covered
    /// by old live-session3 or same-root Audio2 authorization/results.
    /// </summary>
    [Fact]
    public async Task Managed_service_restore_with_originals_rebinds_audio_to_real_new_target_and_blocks_changed_or_missing_sources()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        ManagedSpaceCreationResult source = await new ManagedSpaceCreationService(fixture.Coordinator, fixture.Resolver)
            .CreateAsync(new ManagedSpaceCreationRequest("Audio source", fixture.Root, "audio-source",
                ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        SpaceContext sourceContext = await fixture.Coordinator.ResolveRegisteredReadyAsync(source.SpaceId, token);
        SpaceId restoredSpaceId;
        await using (IRootClaimLease sourceLease = await fixture.Coordinator.AcquireAsync(Open(sourceContext), token))
        {
        IManagedSpaceOperations operations = Assert.IsAssignableFrom<IManagedSpaceOperations>(sourceLease);
        var contexts = new ContextFactory(source.Paths.DatabasePath);
        Guid assetA = Guid.NewGuid(), assetB = Guid.NewGuid(), assetC = Guid.NewGuid();
        Guid entryA = Guid.NewGuid(), entryB = Guid.NewGuid(), entryC = Guid.NewGuid();
        byte[] bytesA = [1, 2, 3, 4], bytesBOld = [8, 9], bytesBCurrent = [8, 9, 10];
        string shaA = Convert.ToHexString(SHA256.HashData(bytesA));
        string shaBOld = Convert.ToHexString(SHA256.HashData(bytesBOld));
        string shaBCurrent = Convert.ToHexString(SHA256.HashData(bytesBCurrent));
        string shaC = Convert.ToHexString(SHA256.HashData(new byte[] { 5, 6 }));
        string sourceLibrary = Path.Combine(sourceContext.DataRoot.CanonicalPath, SpaceDescriptorContract.LibraryDirectory);
        await using (var fileA = new FileStream(Path.Combine(sourceLibrary, "a.wav"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await fileA.WriteAsync(bytesA, token);
        await using (var fileB = new FileStream(Path.Combine(sourceLibrary, "b.wav"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await fileB.WriteAsync(bytesBCurrent, token);
        await using (MediaDesktopDbContext seed = await contexts.CreateDbContextAsync(token))
        {
            seed.MediaAssets.Add(new MediaAssetRow { Id = assetA, MediaKind = MediaKind.Audio, ActualFilename = "a.wav",
                RelativePath = "a.wav", NormalizedRelativePath = "A.WAV", Size = bytesA.Length, Sha256 = shaA,
                MetadataVersion = 2, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow });
            seed.MediaAssets.Add(new MediaAssetRow { Id = assetB, MediaKind = MediaKind.Audio, ActualFilename = "b.wav",
                RelativePath = "b.wav", NormalizedRelativePath = "B.WAV", Size = bytesBCurrent.Length, Sha256 = shaBCurrent,
                MetadataVersion = 7, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow });
            await seed.SaveChangesAsync(token);
        }
        AudioPersistentSnapshot original;
        long sourceRevision;
        await using (var audio = new AudioSourceAccessFactory(contexts, source.Paths,
            new DirectorySettingsService(new LocalDirectoryProbe(), new EfDirectorySettingsStore(contexts)),
            fixture.Coordinator, managedSpaceLease: sourceLease, identityProbe: fixture.Resolver))
        {
            IAudioSourceAccess access = await audio.CreateAsync(token);
            await using IAsyncDisposable accessOwner = Assert.IsAssignableFrom<IAsyncDisposable>(access);
            IAudioQueueProgressStore store = await new AudioQueueProgressStoreFactory(audio).CreateAsync(token);
            original = new AudioPersistentSnapshot(AudioPersistentSnapshot.CurrentSchemaVersion,
                AudioPersistentSpaceKey.FromBinding(access.Binding),
                [new(entryA, new(assetA, 2)), new(entryB, new(assetB, 6)), new(entryC, new(assetC, 4))], entryA,
                new Dictionary<Guid, AudioSavedProgress>
                {
                    [entryA] = new(new AudioSourceVersion(assetA, 2, shaA, bytesA.Length), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30), false),
                    [entryB] = new(new AudioSourceVersion(assetB, 6, shaBOld, bytesBOld.Length), TimeSpan.FromSeconds(7), null, false),
                    [entryC] = new(new AudioSourceVersion(assetC, 4, shaC, 2), TimeSpan.FromSeconds(5), null, false)
                }, AudioRepeatMode.All, true, [entryB, entryC, entryA]); // Versioned metadata, not player observations.
            AudioStateSaveResult first = await store.SaveAsync(0, original, token);
            Assert.Equal(AudioStateSaveStatus.Saved, first.Status);
            AudioStateSaveResult next = await store.SaveAsync(first.Revision, original, token);
            Assert.Equal(AudioStateSaveStatus.Saved, next.Status);
            sourceRevision = next.Revision;
            Assert.Equal(first.Revision + 1, sourceRevision);
        }
        using (var exclusive = new FileStream(source.Paths.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(exclusive.CanRead);
        byte[] sourceBefore = await File.ReadAllBytesAsync(source.Paths.DatabasePath, token);
        using UserDataProtectionService service = Service(fixture, source.Paths,
            UserDataProtectionSourceContext.ForManagedSpace(sourceContext, "owned-audio-restore", fixture.Hint),
            new ManagedUserDataProtectionRestoreOperationFactory(operations),
            new ManagedUserDataProtectionBackupOperationFactory(
                operations,
                fixture.Resolver));
        UserDataBackupCreationResult backup = await service.CreateBackupAsync(new UserDataProtectionBackupRequest(
            fixture.Exports, "audio-originals-backup", UserDataBackupIntent.SelectedOriginals, [assetA, assetB]), token);
        await AssertServiceInspectionBeforeRestoreAsync(service, backup, token);
        UserDataProtectionRestoreReview review = await service.PrepareRestoreToNewSpaceAsync(new UserDataProtectionRestorePreviewRequest(
            backup.ManifestPath, fixture.Root, "audio-target", "Audio restored", UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace), token);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "audio-target")));
        UserDataProtectionRestoreResult applied = await service.ApplyReviewedRestoreToNewSpaceAsync(review,
            review.CreateConfirmation(confirmRestore: true), token);
        Assert.Equal(UserDataRestoreNewSpaceState.Applied, applied.State);
        Assert.NotEqual(source.SpaceId, applied.SpaceId);
        SpaceContext targetContext = await fixture.Coordinator.ResolveRegisteredReadyAsync(applied.SpaceId, token);
        Assert.NotEqual(sourceContext.DataRoot.Identity, targetContext.DataRoot.Identity);
        string targetLibrary = Path.Combine(targetContext.DataRoot.CanonicalPath, SpaceDescriptorContract.LibraryDirectory);
        string targetA = Path.Combine(targetLibrary, "a.wav");
        string targetB = Path.Combine(targetLibrary, "b.wav");
        Assert.Equal(bytesA, await File.ReadAllBytesAsync(targetA, token));
        Assert.Equal(bytesBCurrent, await File.ReadAllBytesAsync(targetB, token));
        Assert.Equal(shaA, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(targetA, token))));
        Assert.Equal(shaBCurrent, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(targetB, token))));
        byte[] targetBytes = await File.ReadAllBytesAsync(applied.Applied.DatabasePath, token);
        Assert.Equal(applied.Applied.DatabaseSha256, Convert.ToHexString(SHA256.HashData(targetBytes)));
        Assert.Equal(applied.Applied.DatabaseByteLength, targetBytes.LongLength);
        AudioSpaceBinding firstTargetBinding;
        await using (IRootClaimLease targetLease = await fixture.Coordinator.AcquireAsync(Open(targetContext), token))
        {
            var targetPaths = new AppDataPaths(targetContext.DataRoot.CanonicalPath, applied.Applied.DatabasePath,
                Path.Combine(targetContext.DataRoot.CanonicalPath, "logs"), Path.Combine(targetContext.DataRoot.CanonicalPath, "work"));
            await using var targetFactory = new AudioSourceAccessFactory(new ContextFactory(targetPaths.DatabasePath), targetPaths,
                new DirectorySettingsService(new LocalDirectoryProbe(), new EfDirectorySettingsStore(new ContextFactory(targetPaths.DatabasePath))),
                fixture.Coordinator, managedSpaceLease: targetLease, identityProbe: fixture.Resolver);
            IAudioQueueProgressStore targetStore = await new AudioQueueProgressStoreFactory(targetFactory).CreateAsync(token);
            firstTargetBinding = targetStore.Binding;
            Assert.False(original.Space.Matches(firstTargetBinding));
            AudioStoredSession rebound = Assert.IsType<AudioStoredSession>(await targetStore.LoadAsync(token));
            Assert.Equal(sourceRevision + 1, rebound.Revision);
            AudioPersistentSnapshot state = rebound.Snapshot;
            Assert.True(state.Space.Matches(firstTargetBinding));
            Assert.Equal(applied.SpaceId.Value, state.Space.ManagedSpaceId);
            Assert.Equal(entryA, state.CurrentEntryId);
            Assert.Equal(original.RepeatMode, state.RepeatMode);
            Assert.Equal(original.Shuffle, state.Shuffle);
            Assert.Equal(original.PlaybackOrder, state.PlaybackOrder);
            Assert.Equal(original.Entries.Select(entry => entry.EntryId), state.Entries.Select(entry => entry.EntryId));
            Assert.Equal(original.Entries[0], state.Entries[0]);
            Assert.Equal(7, state.Entries[1].Asset.ExpectedMetadataVersion);
            Assert.Equal(original.Entries[2], state.Entries[2]);
            Assert.Equal(original.Progress[entryA], state.Progress[entryA]);
            IReadOnlyDictionary<Guid, string> blocked = Assert.IsAssignableFrom<IReadOnlyDictionary<Guid, string>>(state.BlockedEntries);
            Assert.False(blocked.ContainsKey(entryA));
            Assert.Equal(AudioErrorCode.RestoreSourceChanged, blocked[entryB]);
            Assert.Equal(AudioErrorCode.RestoreUnmapped, blocked[entryC]);
            Assert.Equal(2, blocked.Count);
            Assert.Equal(7, state.Progress[entryB].Source.MetadataVersion);
            Assert.Equal(shaBOld, state.Progress[entryB].Source.SourceSha256);
            Assert.Equal(bytesBOld.LongLength, state.Progress[entryB].Source.SourceLength);
            Assert.Equal(original.Progress[entryB].Position, state.Progress[entryB].Position);
            Assert.Equal(original.Progress[entryC], state.Progress[entryC]);
            Assert.Equal(AudioStateCodec.RestoreMappingRequiredCode, (await Assert.ThrowsAsync<AudioException>(() =>
                targetStore.SaveAsync(rebound.Revision, state with { Space = original.Space }, token))).Code);
            Assert.Equal(rebound.Revision, Assert.IsType<AudioStoredSession>(await targetStore.LoadAsync(token)).Revision);
            IAudioSourceAccess targetAccess = await targetFactory.CreateAsync(token);
            await using IAsyncDisposable targetAccessOwner = Assert.IsAssignableFrom<IAsyncDisposable>(targetAccess);
            await using (IAudioSourceLease sourceA = await targetAccess.OpenAsync(new AudioAssetReference(assetA, 2), token))
            {
                Assert.True(sourceA.Binding.Matches(targetStore.Binding));
                Assert.Equal(shaA, sourceA.Version.SourceSha256);
                Assert.Equal(bytesA.LongLength, sourceA.Version.SourceLength);
                Assert.True(sourceA.Content.CanRead);
                Assert.True(sourceA.Content.CanSeek);
                Assert.False(sourceA.Content.CanWrite);
                using var actual = new MemoryStream();
                await sourceA.Content.CopyToAsync(actual, token);
                Assert.Equal(bytesA, actual.ToArray());
                Assert.Equal(shaA, Convert.ToHexString(SHA256.HashData(actual.ToArray())));
            }
            // The content is exclusively locked during RestoreSaved: an accidental
            // source Open would fail. Only the explicit genuine Open above reads it.
            using (var noImplicitOpen = new FileStream(targetA, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var noPlayer = new AudioRestoreNoPlaySentinel();
                await using var session = new AudioPlaybackSession(targetAccess, noPlayer, targetStore);
                await session.RestoreSavedAsync(token);
                AudioSessionState paused = session.GetState();
                Assert.Equal(AudioPlaybackState.Paused, paused.State);
                Assert.Null(paused.Source);
                Assert.Equal(state.Entries, paused.Queue.Entries);
                Assert.Equal(state.Progress, paused.Queue.Progress);
                AudioPersistentSnapshot pausedMetadata = session.GetPersistentSnapshot();
                IReadOnlyDictionary<Guid, string> stillBlocked =
                    Assert.IsAssignableFrom<IReadOnlyDictionary<Guid, string>>(pausedMetadata.BlockedEntries);
                Assert.False(stillBlocked.ContainsKey(entryA));
                Assert.Equal(AudioErrorCode.RestoreSourceChanged, stillBlocked[entryB]);
                Assert.Equal(AudioErrorCode.RestoreUnmapped, stillBlocked[entryC]);
                Assert.Equal(original.RepeatMode, pausedMetadata.RepeatMode);
                Assert.Equal(original.Shuffle, pausedMetadata.Shuffle);
                Assert.Equal(original.PlaybackOrder, pausedMetadata.PlaybackOrder);
                Assert.Equal(0, noPlayer.PrepareCalls);
                Assert.Equal(0, noPlayer.PlayCalls);
                await session.CloseAsync(token);
            }
        }
        await using (IRootClaimLease reopened = await fixture.Coordinator.AcquireAsync(Open(targetContext), token))
        {
            Assert.NotEqual(firstTargetBinding.Session.LeaseId, reopened.Reference.ClaimId);
            var binding = new AudioSpaceBinding(WriterSessionReference.ForManaged(applied.SpaceId,
                reopened.Reference.ProcessEpoch, reopened.Reference.ClaimId), targetContext.DataRoot.Identity,
                applied.Applied.DatabasePath, Path.Combine(targetContext.DataRoot.CanonicalPath, SpaceDescriptorContract.LibraryDirectory));
            await using MediaDesktopDbContext context = await new ContextFactory(applied.Applied.DatabasePath).CreateDbContextAsync(token);
            AudioSessionStateRow row = Assert.Single(await context.AudioSessionState.AsNoTracking().ToArrayAsync(token));
            Assert.Equal(sourceRevision + 1, row.Revision);
            Assert.True(AudioStateCodec.Decode(row.PayloadJson, binding).Space.Matches(binding));
        }
        Assert.Equal(sourceBefore, await File.ReadAllBytesAsync(source.Paths.DatabasePath, token));
        restoredSpaceId = applied.SpaceId;
        }
        Assert.Empty(fixture.ReadRegistry().WriterSessions);
        Assert.Equal(2, fixture.ReadRegistry().Ownerships.Count);
        Assert.Contains(fixture.ReadRegistry().Ownerships, owner => owner.SpaceId == source.SpaceId);
        Assert.Contains(fixture.ReadRegistry().Ownerships, owner => owner.SpaceId == restoredSpaceId);
        // Retain every tree and raw source/target DB; only explicit OpenA reads content, never Play or actor cleanup.
    }

    [Fact]
    public async Task Managed_service_backup_review_apply_uses_real_same_lease_and_reopens_target_data()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        var creation = new ManagedSpaceCreationService(fixture.Coordinator, fixture.Resolver);
        ManagedSpaceCreationResult source = await creation.CreateAsync(new ManagedSpaceCreationRequest(
            "Live managed source", fixture.Root, "managed-source", ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        Assert.True(source.Ready);
        Assert.True(source.Facts.DatabaseWritersClosed);
        Assert.True(source.Facts.LeaseReleased);
        SpaceContext selected = await fixture.Coordinator.ResolveRegisteredReadyAsync(source.SpaceId, token);
        await using IRootClaimLease live = await fixture.Coordinator.AcquireAsync(Open(selected), token);
        IManagedSpaceOperations operations = Assert.IsAssignableFrom<IManagedSpaceOperations>(live);
        await SeedSettingsAsync(source.Paths.DatabasePath, null, token);
        byte[] sourceDescriptor = File.ReadAllBytes(Path.Combine(selected.DataRoot.CanonicalPath, SpaceDescriptorContract.RelativeFileName));
        using UserDataProtectionService service = Service(fixture, source.Paths,
            UserDataProtectionSourceContext.ForManagedSpace(selected, "owned-live-fixture", fixture.Hint),
            new ManagedUserDataProtectionRestoreOperationFactory(operations),
            new ManagedUserDataProtectionBackupOperationFactory(
                operations,
                fixture.Resolver));

        UserDataBackupCreationResult backup = await service.CreateBackupAsync(new UserDataProtectionBackupRequest(
            fixture.Exports, "managed-backup", UserDataBackupIntent.MetadataOnly), token);
        AssertBackupCapability(fixture, backup, live.Context.SpaceId, live.Reference.ClaimId,
            live.Reference.ProcessEpoch, WriterRootPurpose.ManagedBackupDestination);
        await AssertServiceInspectionBeforeRestoreAsync(service, backup, token);
        UserDataProtectionRestoreReview review = await service.PrepareRestoreToNewSpaceAsync(new UserDataProtectionRestorePreviewRequest(
            backup.ManifestPath, fixture.Root, "managed-target", "Managed restored",
            UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace), token);
        Assert.True(Directory.Exists(review.Stage.StagingDirectory));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "managed-target"))); // Review/preparer never creates target.
        AssertStagingCapability(fixture, review, live.Reference.ClaimId, live.Reference.ProcessEpoch,
            WriterRootPurpose.ManagedRestoreStaging);
        UserDataProtectionRestoreResult applied = await service.ApplyReviewedRestoreToNewSpaceAsync(review,
            review.CreateConfirmation(confirmRestore: true), token);
        Assert.Equal(UserDataRestoreNewSpaceState.Applied, applied.State);
        Assert.NotEqual(source.SpaceId, applied.SpaceId);
        UserDataRestoreSourceDescriptorProvenance provenance =
            Assert.IsType<UserDataRestoreSourceDescriptorProvenance>(applied.Applied.SourceDescriptor);
        Assert.Equal(source.SpaceId.ToString(), provenance.SourceSpaceId);
        Assert.Equal(SpaceDescriptorCodec.ComputeRawSha256(sourceDescriptor), provenance.Sha256);
        Assert.Equal(Path.Combine(applied.Applied.DataRoot, "database", "space.db"), applied.Applied.DatabasePath);
        Assert.False(Directory.Exists(review.Stage.StagingDirectory)); // Actual product exact child cleanup.
        Assert.True(Directory.Exists(Path.GetDirectoryName(review.Stage.StagingDirectory)!)); // Outer admission leaf stays.
        await AssertDataReopensAsync(applied.Applied.DatabasePath, applied.Applied.DataRoot, token);
        SpaceContext restored = await fixture.Coordinator.ResolveRegisteredReadyAsync(applied.SpaceId, token);
        await using (IRootClaimLease target = await fixture.Coordinator.AcquireAsync(Open(restored), token))
            Assert.Equal(applied.SpaceId, target.Context.SpaceId);
        Assert.Equal(live.Reference.ClaimId, Assert.Single(fixture.ReadRegistry().WriterSessions).Reference.LeaseId);
        Assert.Equal(sourceDescriptor, File.ReadAllBytes(Path.Combine(selected.DataRoot.CanonicalPath, SpaceDescriptorContract.RelativeFileName)));
        await live.DisposeAsync();
        Assert.Empty(fixture.ReadRegistry().WriterSessions);
        Assert.Collection(fixture.ReadRegistry().Ownerships,
            owner => Assert.Equal(source.SpaceId, owner.SpaceId), owner => Assert.Equal(applied.SpaceId, owner.SpaceId));
        await AssertDataReopensAsync(source.Paths.DatabasePath, source.Context.DataRoot.CanonicalPath, token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_real_startup_service_backup_prepare_cancel_or_apply_then_drains_and_reopens(bool apply)
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyStartupSession startup = await fixture.Coordinator.BeginLegacyStartupAsync(
            Path.Combine(fixture.Root, "legacy-parent", "legacy-source"), token);
        AppDataPaths paths = startup.StartupPaths;
        Assert.Null(startup.Reference.ManagedSpaceId);
        Assert.Equal(Path.Combine(paths.RootDirectory, "media-desktop.db"), paths.DatabasePath);
        using (ILegacyWriterUse setup = await startup.BeginUseAsync([paths.RootDirectory], token))
        {
            using ILegacyCreatedRootUse inbox = await startup.CreateContainedRootAsync(paths.RootDirectory, "inbox", token);
            using ILegacyCreatedRootUse library = await startup.CreateContainedRootAsync(paths.RootDirectory, "library", token);
            await SeedSettingsAsync(paths.DatabasePath,
                new LibraryPaths(inbox.Root.CanonicalPath, library.Root.CanonicalPath, paths.DefaultWorkDirectory), token);
        }
        using UserDataProtectionService service = Service(fixture, paths,
            UserDataProtectionSourceContext.ForLegacy(paths, "owned-live-fixture", fixture.Hint),
            new LegacyUserDataProtectionRestoreOperationFactory(startup),
            new LegacyUserDataProtectionBackupOperationFactory(
                startup,
                fixture.Resolver));
        UserDataBackupCreationResult backup = await service.CreateBackupAsync(new UserDataProtectionBackupRequest(
            fixture.Exports, "legacy-backup", UserDataBackupIntent.MetadataOnly), token);
        AssertBackupCapability(fixture, backup, null, startup.Reference.LeaseId,
            startup.Reference.ProcessEpoch, WriterRootPurpose.LegacyBackupDestination);
        await AssertServiceInspectionBeforeRestoreAsync(service, backup, token);
        string targetLeaf = apply ? "legacy-applied-target" : "legacy-cancelled-target";
        UserDataProtectionRestoreReview review = await service.PrepareRestoreToNewSpaceAsync(new UserDataProtectionRestorePreviewRequest(
            backup.ManifestPath, fixture.Root, targetLeaf, "Restored legacy",
            UserDataRestoreNewSpaceCreationMode.BootstrapNamespaceAndCreate), token);
        Assert.Equal(WriterCatalogState.NotInitialized, fixture.ReadRegistry().CatalogState);
        AssertStagingCapability(fixture, review, startup.Reference.LeaseId, startup.Reference.ProcessEpoch,
            WriterRootPurpose.LegacyRestoreStaging);
        Assert.True(Directory.Exists(review.Stage.StagingDirectory));
        if (apply)
        {
            UserDataProtectionRestoreResult result = await service.ApplyReviewedRestoreToNewSpaceAsync(review,
                review.CreateConfirmation(confirmRestore: true), token);
            Assert.Equal(UserDataRestoreNewSpaceState.Applied, result.State);
            Assert.Null(result.Applied.SourceDescriptor); // Legacy provenance never invents a source SpaceId.
            await AssertDataReopensAsync(result.Applied.DatabasePath, result.Applied.DataRoot, token);
            Assert.Equal(result.SpaceId, Assert.Single(fixture.ReadRegistry().Ownerships).SpaceId);
            SpaceContext restored = await fixture.Coordinator.ResolveRegisteredReadyAsync(result.SpaceId, token);
            await using IRootClaimLease acquired = await fixture.Coordinator.AcquireAsync(Open(restored), token);
            Assert.Equal(result.SpaceId, acquired.Context.SpaceId);
        }
        else
        {
            UserDataProtectionRestoreCleanupFailure? cleanup = await service.CancelRestoreToNewSpaceAsync(review, token);
            Assert.Null(cleanup);
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, targetLeaf)));
            Assert.Empty(fixture.ReadRegistry().Ownerships);
            Assert.Equal(WriterCatalogState.NotInitialized, fixture.ReadRegistry().CatalogState);
        }
        Assert.False(Directory.Exists(review.Stage.StagingDirectory));
        Assert.True(Directory.Exists(Path.GetDirectoryName(review.Stage.StagingDirectory)!));
        Assert.Equal(startup.Reference, Assert.Single(fixture.ReadRegistry().WriterSessions).Reference);
        await AssertDataReopensAsync(paths.DatabasePath, paths.RootDirectory, token);
        service.Dispose(); // Service exact-ticket close before the actual parent session drains.
        await startup.CompleteDrainAsync(token);
        Assert.Empty(fixture.ReadRegistry().WriterSessions);
        Assert.False(File.Exists(Path.Combine(paths.RootDirectory, SpaceDescriptorContract.RelativeFileName)));
        await AssertDataReopensAsync(paths.DatabasePath, paths.RootDirectory, token);
    }

    private static UserDataProtectionService Service(Fixture fixture, AppDataPaths paths,
        UserDataProtectionSourceContext source, IUserDataProtectionRestoreOperationFactory restore,
        IUserDataProtectionBackupOperationFactory backup)
    {
        var engine = new SqliteUserDataBackupService(rootIdentityProbe: fixture.Resolver);
        var stager = new UserDataRestoreStager(engine, rootIdentityProbe: fixture.Resolver);
        var preparer = new UserDataRestoreNewSpacePreparer(fixture.Coordinator, rootIdentityProbe: fixture.Resolver);
        var originalStore = new EfUserDataBackupOriginalCandidateStore(new ContextFactory(paths.DatabasePath));
        return new UserDataProtectionService(
            engine,
            originalStore,
            stager,
            preparer,
            new FixedContext(source),
            restore,
            backup,
            new ReadySoftwareLaunchAdmissionGate());
    }

    private sealed class AudioRestoreNoPlaySentinel : IAudioPlaybackAdapter
    {
        public int PrepareCalls;
        public int PlayCalls;
        public event Action<AudioPlaybackObservation>? PlaybackChanged { add { } remove { } }
        public Task<AudioPlaybackObservation> PrepareAsync(Guid id, IAudioSourceLease source, TimeSpan? resume, CancellationToken ct)
        { PrepareCalls++; throw new InvalidOperationException("live.audio_restore_must_not_prepare"); }
        public Task<AudioPlaybackObservation> PlayAsync(Guid id, CancellationToken ct)
        { PlayCalls++; throw new InvalidOperationException("live.audio_restore_must_not_play"); }
        public Task<AudioPlaybackObservation> PauseAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("live.audio_restore_must_not_pause_player");
        public Task<AudioPlaybackObservation> SeekAsync(Guid id, TimeSpan position, CancellationToken ct) => throw new InvalidOperationException("live.audio_restore_must_not_seek");
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task AssertServiceInspectionBeforeRestoreAsync(UserDataProtectionService service,
        UserDataBackupCreationResult backup, CancellationToken token)
    {
        UserDataBackupManifest manifest = UserDataBackupManifestJson.Deserialize(
            await File.ReadAllBytesAsync(backup.ManifestPath, token));
        string parent = Path.GetDirectoryName(backup.ManifestPath)
            ?? throw new InvalidOperationException("live.backup_manifest_parent_required");
        // Manifest paths are portable '/' paths; resolve them for filesystem I/O,
        // including native extended-length canonical roots. Never rewrite the manifest.
        string database = Path.Combine(parent, manifest.Database.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(database),
            $"Returned backup database missing before restore acquisition: manifest={backup.ManifestPath}; relative={manifest.Database.RelativePath}; database={database}");
        UserDataBackupInspection inspected = await service.InspectBackupAsync(backup.ManifestPath, token);
        Assert.Equal(backup.ManifestSha256, inspected.ManifestSha256);
        Assert.Equal(manifest.Database.Sha256, inspected.Database.Sha256);
        Assert.Equal(backup.BackupDirectory, inspected.BackupDirectory);
    }

    private static void AssertBackupCapability(Fixture fixture, UserDataBackupCreationResult result, SpaceId? managedId,
        Guid leaseId, Guid processEpoch, WriterRootPurpose purpose)
    {
        string outer = Path.GetDirectoryName(result.BackupDirectory)!;
        Assert.Equal(fixture.Exports, Path.GetDirectoryName(outer));
        WriterRootRegistration root = Assert.Single(fixture.ReadRegistry().WriterSessions.SelectMany(s => s.Roots),
            reference => reference.Purpose == purpose && reference.AnchorPath == outer);
        Assert.False(root.IsProspective);
        Assert.NotEqual(Guid.Empty, root.OperationId);
        Assert.Equal(fixture.Exports, root.OriginParentPath);
        WriterSessionRegistration owner = Assert.Single(fixture.ReadRegistry().WriterSessions,
            session => session.Roots.Any(reference => reference.OperationId == root.OperationId));
        Assert.Equal(managedId, owner.Reference.ManagedSpaceId);
        Assert.Equal(leaseId, owner.Reference.LeaseId);
        Assert.Equal(processEpoch, owner.Reference.ProcessEpoch);
        Assert.True(File.Exists(result.ManifestPath));
    }

    private static void AssertStagingCapability(Fixture fixture, UserDataProtectionRestoreReview review,
        Guid leaseId, Guid processEpoch, WriterRootPurpose purpose)
    {
        string outer = Path.GetDirectoryName(review.Stage.StagingDirectory)!;
        Assert.Equal("contents", Path.GetFileName(review.Stage.StagingDirectory));
        WriterRootRegistration root = Assert.Single(fixture.ReadRegistry().WriterSessions.SelectMany(s => s.Roots),
            reference => reference.Purpose == purpose && reference.AnchorPath == outer);
        Assert.False(root.IsProspective);
        Assert.NotEqual(Guid.Empty, root.OperationId);
        WriterSessionRegistration owner = Assert.Single(fixture.ReadRegistry().WriterSessions,
            session => session.Roots.Any(reference => reference.OperationId == root.OperationId));
        Assert.Equal(leaseId, owner.Reference.LeaseId);
        Assert.Equal(processEpoch, owner.Reference.ProcessEpoch);
        // Staging alone never grants Apply; only the reviewed new-space flow below can create a target.
        Assert.True(review.Preview.ApplyBlocked);
        Assert.False(review.Preview.RequiresSanitization);
        Assert.False(review.Preview.RequiresReconfirmation);
        Assert.Equal(0, review.ReconfirmationCount);
        Assert.Equal(UserDataRestoreStageState.PreviewReady, review.Preview.State);
        Assert.Equal(UserDataRestoreSanitizationState.Sanitized, review.Stage.SanitizationState);
    }

    private static async Task SeedSettingsAsync(string database, LibraryPaths? folders, CancellationToken token)
    {
        var factory = new ContextFactory(database, allowCreate: folders is not null);
        await using (MediaDesktopDbContext db = await factory.CreateDbContextAsync(token))
        {
            if (folders is not null)
            {
                await db.Database.MigrateAsync(token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO app_settings (Id,InboxDirectory,LibraryDirectory,WorkDirectory,UpdatedAtUtc)
                    VALUES (1,{folders.Inbox},{folders.Library},{folders.Work},{DateTimeOffset.UtcNow})
                    """, token);
            }
            await db.Database.ExecuteSqlRawAsync("UPDATE app_settings SET auto_scan_interval_seconds=17, AutoScanEnabled=0, page_refresh_enabled=0 WHERE Id=1", token);
        }
        using var exclusive = new FileStream(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.CanWrite); // All setup writers/pools closed before service backup.
    }

    private static async Task AssertDataReopensAsync(string database, string root, CancellationToken token)
    {
        using (var exclusive = new FileStream(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(exclusive.CanRead);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT InboxDirectory,LibraryDirectory,WorkDirectory,auto_scan_interval_seconds,AutoScanEnabled,page_refresh_enabled FROM app_settings WHERE Id=1";
        await using var reader = await command.ExecuteReaderAsync(token);
        Assert.True(await reader.ReadAsync(token));
        Assert.Equal(Path.Combine(root, "inbox"), reader.GetString(0));
        Assert.Equal(Path.Combine(root, "library"), reader.GetString(1));
        Assert.Equal(Path.Combine(root, "work"), reader.GetString(2));
        Assert.Equal(17L, reader.GetInt64(3));
        Assert.Equal(0L, reader.GetInt64(4));
        Assert.Equal(0L, reader.GetInt64(5));
        Assert.False(await reader.ReadAsync(token));
    }

    private static RootClaimRequest Open(SpaceContext context) => new(context, RootClaimOperation.OpenExistingSpace,
        RootWriterBoundary.CooperatingManagedWritersOnly, []);
    private sealed record LibraryPaths(string Inbox, string Library, string Work);
    private sealed class FixedContext(UserDataProtectionSourceContext source) : IUserDataProtectionContextAccessor
    { public UserDataProtectionSourceContext GetRequiredContext() => source; } // Data only, never a cap/fake creator.
    private sealed class ContextFactory(string database, bool allowCreate = false) : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(
            new SqliteConnectionStringBuilder { DataSource = database, Mode = allowCreate ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
                Pooling = false }.ToString()).Options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(CreateDbContext()); }
    }

    private static Fixture NewFixture()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("live.windows_required");
        string parent = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("live.explicit_fresh_owned_parent_required");
        if (!Path.IsPathFullyQualified(parent)) throw new InvalidOperationException("live.absolute_parent_required");
        DirectoryInfo? workspace = new(AppContext.BaseDirectory);
        while (workspace is not null && !Directory.Exists(Path.Combine(workspace.FullName, ".git"))
            && !File.Exists(Path.Combine(workspace.FullName, ".git"))) workspace = workspace.Parent;
        if (workspace is null) throw new InvalidOperationException("live.workspace_required");
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle workspaceProof = resolver.Resolve(workspace.FullName);
        using IRootIdentityHandle tempProof = resolver.Resolve(Path.Combine(workspace.FullName, ".cache", "tmp"));
        IRootIdentityHandle parentProof = resolver.Resolve(parent);
        try
        {
            if (!workspaceProof.Snapshot.AncestryVerified || !tempProof.Snapshot.AncestryVerified || !parentProof.Snapshot.AncestryVerified
                || !tempProof.Snapshot.AncestorIdentities.Contains(workspaceProof.Snapshot.Identity)
                || !parentProof.Snapshot.AncestorIdentities.Contains(tempProof.Snapshot.Identity))
                throw new InvalidOperationException("live.parent_outside_workspace_cache_tmp");
            string nonce = Guid.NewGuid().ToString("N");
            string root = Path.Combine(parentProof.Snapshot.CanonicalPath, "live-d1-" + nonce);
            if (File.Exists(root) || Directory.Exists(root)) throw new IOException("live.unknown_nonce_exists");
            Directory.CreateDirectory(root);
            using (var marker = new FileStream(Path.Combine(root, "owner.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(marker, new { schema = "tracefold-live-session-d1-fixture", fixtureId = nonce,
                    retention = "retain-success-failure-except-product-exact-staging-child-cleanup", effects = "OwnedNativeFilesystemSqliteLiveSessions" });
                marker.Flush(flushToDisk: true);
            }
            string exports = Path.Combine(root, "exports");
            Directory.CreateDirectory(exports);
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            string sid = user.User?.Value ?? throw new InvalidOperationException("live.sid_required");
            var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(Path.Combine(root, "registry"), sid), resolver, Guid.NewGuid());
            return new Fixture(root, exports, resolver, coordinator, parentProof);
        }
        catch { parentProof.Dispose(); throw; }
    }

    private sealed record Fixture(string Root, string Exports, Win32RootIdentityResolver Resolver,
        JsonRootClaimCoordinator Coordinator, IRootIdentityHandle ParentProof) : IDisposable
    {
        public string Hint => Path.Combine(Root, "inert-context-staging-hint");
        public SpaceRegistryDocument ReadRegistry() => SpaceRegistryCodec.Deserialize(File.ReadAllBytes(Path.Combine(Root, "registry", "spaces-registry.json")));
        public void Dispose() => ParentProof.Dispose(); // No sweep/DB deletion or cleanup of prior fixtures.
    }
}
