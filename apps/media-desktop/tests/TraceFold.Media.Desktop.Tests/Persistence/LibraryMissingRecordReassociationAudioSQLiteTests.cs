using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

[Trait("Effects", "OwnedNativeFilesystemSqliteAudioReassociation")]
public sealed class LibraryMissingRecordReassociationAudioSQLiteTests
{
    private static readonly DateTimeOffset SeedTime =
        DateTimeOffset.Parse("2026-12-18T12:00:00Z");

    [Fact]
    public async Task Real_audio_reassociation_preserves_identity_tags_embedded_metadata_live_queue_and_reopen_playback()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(
            cancellationToken);
        byte[] movingBytes = Wave(0x17);
        byte[] bystanderBytes = Wave(0x53);
        AssetSeed moving = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Audio,
            "missing-alpha.wav",
            "renamed-alpha.wav",
            movingBytes,
            "Shared Audio Display",
            "Embedded Alpha",
            TimeSpan.FromSeconds(30),
            includeTaxonomy: true,
            cancellationToken);
        AssetSeed bystander = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Audio,
            "bystander-beta.wav",
            "bystander-beta.wav",
            bystanderBytes,
            "Shared Audio Display",
            "Embedded Beta",
            TimeSpan.FromSeconds(10),
            includeTaxonomy: true,
            cancellationToken);
        Guid entryB = Guid.NewGuid();
        Guid entryA = Guid.NewGuid();
        var progressA = new AudioSavedProgress(
            new AudioSourceVersion(
                moving.AssetId,
                moving.MetadataVersion,
                moving.Sha256,
                moving.Size),
            TimeSpan.FromSeconds(11),
            TimeSpan.FromSeconds(30),
            Completed: false);
        var progressB = new AudioSavedProgress(
            new AudioSourceVersion(
                bystander.AssetId,
                bystander.MetadataVersion,
                bystander.Sha256,
                bystander.Size),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(10),
            Completed: false);
        AudioQueueEntry movingEntry = new(
            entryA,
            new AudioAssetReference(moving.AssetId, moving.MetadataVersion));
        AudioQueueEntry bystanderEntry = new(
            entryB,
            new AudioAssetReference(
                bystander.AssetId,
                bystander.MetadataVersion));

        var rawQuery = new EfLibraryQueryStore(fixture.Contexts);
        LibraryAssetDetailsDto beforeDetails =
            Assert.IsType<LibraryAssetDetailsDto>(
                await rawQuery.GetDetailsAsync(
                    moving.AssetId,
                    cancellationToken));
        Assert.Equal(moving.AssetId, beforeDetails.Card.Id);
        Assert.Equal(moving.OldFilename, beforeDetails.Card.ActualFilename);
        Assert.Equal(moving.DisplayName, beforeDetails.Card.DisplayName);
        Assert.Equal(moving.MetadataVersion, beforeDetails.Card.MetadataVersion);
        Assert.Equal(moving.EmbeddedMetadata, beforeDetails.AudioMetadata);
        AssertMetadata(beforeDetails, moving, moving.MetadataVersion);

        LibraryQueryService beforeLibrary = fixture.CreateLibraryQueryService();
        Assert.Null(await beforeLibrary.GetDetailsAsync(
            moving.AssetId,
            cancellationToken));
        Assert.DoesNotContain(
            await beforeLibrary.SearchAsync(
                LibraryQuery.Default,
                cancellationToken),
            item => item.Id == moving.AssetId);
        IReadOnlyList<LibraryAudioQueueMetadataDto> queueBefore =
            await beforeLibrary.GetAudioQueueMetadataAsync(
                [moving.AssetId, bystander.AssetId],
                cancellationToken);
        AssertQueueMetadata(queueBefore, moving, bystander, moving.MetadataVersion);

        Guid operationId = Guid.NewGuid();
        Guid[] expectedEntryOrder = [entryB, entryA];
        Guid[] expectedPlaybackOrder = [entryB, entryA];

        await using (Runtime runtime = fixture.CreateRuntime())
        {
            await using EfLibraryMissingRecordStore reassociationStore =
                fixture.CreateReassociationStore(runtime);
            var reassociationService =
                new LibraryMissingRecordReassociationService(
                    reassociationStore);
            IAudioQueueProgressStore queueStore =
                await runtime.StoreFactory.CreateAsync(cancellationToken);
            IAudioSourceAccess? access =
                await runtime.SourceFactory.CreateAsync(cancellationToken);
            AudioPersistentSnapshot initialSnapshot = new(
                AudioPersistentSnapshot.CurrentSchemaVersion,
                AudioPersistentSpaceKey.FromBinding(access.Binding),
                [bystanderEntry, movingEntry],
                entryA,
                new Dictionary<Guid, AudioSavedProgress>
                {
                    [entryA] = progressA,
                    [entryB] = progressB
                },
                AudioRepeatMode.Off,
                Shuffle: false,
                expectedPlaybackOrder);
            AudioStateSaveResult initialSave = await queueStore.SaveAsync(
                0,
                initialSnapshot,
                cancellationToken);
            Assert.Equal(AudioStateSaveStatus.Saved, initialSave.Status);
            Assert.Equal(1, initialSave.Revision);

            var hub = new AudioSessionHub();
            await using IAsyncDisposable hubLifetime = hub;
            var adapter = new RecordingAdapter(new Dictionary<Guid, TimeSpan>
            {
                [moving.AssetId] = TimeSpan.FromSeconds(30),
                [bystander.AssetId] = TimeSpan.FromSeconds(10)
            });
            await using AudioPlaybackSession session = hub.GetOrCreate(
                access,
                () => adapter,
                out bool sourceOwnedBySession,
                queueStore);
            access = null;
            Assert.True(sourceOwnedBySession);
            await session.RestoreSavedAsync(cancellationToken);

            AudioSessionState restored = session.GetState();
            Assert.Equal(AudioPlaybackState.Paused, restored.State);
            Assert.Null(restored.Source);
            Assert.Equal(0, adapter.PrepareCalls);
            Assert.Equal(
                expectedEntryOrder,
                restored.Queue.Entries.Select(entry => entry.EntryId));
            Assert.Equal(entryA, restored.Queue.CurrentEntryId);
            Assert.Equal(
                expectedPlaybackOrder,
                restored.Queue.PlaybackOrder);
            Assert.Equal(progressA, restored.Queue.Progress[entryA]);
            Assert.Equal(progressB, restored.Queue.Progress[entryB]);
            long queueRevisionBeforePlay = restored.QueueRevision;

            LibraryMissingRecordComparisonResult comparison =
                await fixture.CompareAsync(
                    moving,
                    moving.CandidateFilename,
                    cancellationToken);
            Assert.Equal(
                LibraryMissingCandidateComparisonStatus.Match,
                comparison.Status);
            Assert.True(comparison.ReassociationEligible);
            Assert.Null(comparison.ReassociationErrorCode);
            Assert.Equal(
                moving.CandidateFilename,
                comparison.CandidateRelativePath);
            Assert.NotNull(comparison.CandidatePath);

            LibraryMissingRecordReassociationRequest request =
                fixture.ReassociationRequest(
                    moving,
                    moving.CandidateFilename,
                    comparison.CandidatePath!,
                    operationId);
            LibraryMissingReassociationResult reassociated =
                await reassociationService.ReassociateAsync(
                    request,
                    cancellationToken);
            Assert.Equal(
                LibraryMissingReassociationStatus.Reassociated,
                reassociated.Status);
            Assert.True(reassociated.CleanupComplete);
            Assert.Null(reassociated.ErrorCode);
            Assert.Equal(
                moving.MetadataVersion + 1,
                reassociated.NewMetadataVersion);

            MediaAssetRow reassociatedRow = await fixture.ReadAssetAsync(
                moving.AssetId,
                cancellationToken);
            Assert.Equal(moving.AssetId, reassociatedRow.Id);
            Assert.Equal(MediaKind.Audio, reassociatedRow.MediaKind);
            Assert.Equal(
                moving.CandidateFilename,
                reassociatedRow.ActualFilename);
            Assert.Equal(
                moving.CandidateFilename,
                reassociatedRow.RelativePath);
            Assert.Equal(
                moving.CandidateFilename.ToUpperInvariant(),
                reassociatedRow.NormalizedRelativePath);
            Assert.Equal(moving.MetadataVersion + 1,
                reassociatedRow.MetadataVersion);
            Assert.Equal(moving.DisplayName, reassociatedRow.DisplayName);
            Assert.Equal(moving.Sha256, reassociatedRow.Sha256);
            Assert.Equal(moving.Size, reassociatedRow.Size);

            LibraryMissingReassociationOperationRow receipt =
                await fixture.ReadReceiptAsync(
                    operationId,
                    cancellationToken);
            Assert.Equal(moving.AssetId, receipt.AssetId);
            Assert.Equal(moving.OldFilename, receipt.OldRelativePath);
            Assert.Equal(moving.CandidateFilename, receipt.NewRelativePath);
            Assert.Equal(
                moving.MetadataVersion + 1,
                receipt.NewMetadataVersion);

            LibraryMissingReassociationResult replay =
                await reassociationService.ReassociateAsync(
                    request,
                    cancellationToken);
            Assert.Equal(
                LibraryMissingReassociationStatus.Reassociated,
                replay.Status);
            Assert.Equal(
                moving.MetadataVersion + 1,
                replay.NewMetadataVersion);
            Assert.Equal(1, await fixture.CountReceiptsAsync(cancellationToken));
            Assert.Equal(
                moving.MetadataVersion + 1,
                (await fixture.ReadAssetAsync(
                    moving.AssetId,
                    cancellationToken)).MetadataVersion);

            AudioStoredSession storedAfterReplay =
                Assert.IsType<AudioStoredSession>(
                    await queueStore.LoadAsync(cancellationToken));
            Assert.Equal(
                expectedEntryOrder,
                storedAfterReplay.Snapshot.Entries.Select(entry => entry.EntryId));
            Assert.Equal(entryA, storedAfterReplay.Snapshot.CurrentEntryId);
            Assert.Equal(
                expectedPlaybackOrder,
                storedAfterReplay.Snapshot.PlaybackOrder);
            Assert.Equal(
                progressA,
                storedAfterReplay.Snapshot.Progress[entryA]);
            Assert.Equal(
                progressB,
                storedAfterReplay.Snapshot.Progress[entryB]);
            Assert.Equal(0, adapter.PrepareCalls);

            LibraryQueryService afterLibrary =
                fixture.CreateLibraryQueryService();
            LibraryAssetDetailsDto afterDetails =
                Assert.IsType<LibraryAssetDetailsDto>(
                    await afterLibrary.GetDetailsAsync(
                        moving.AssetId,
                        cancellationToken));
            Assert.Equal(moving.AssetId, afterDetails.Card.Id);
            Assert.Equal(
                moving.CandidateFilename,
                afterDetails.Card.ActualFilename);
            Assert.Equal(moving.DisplayName, afterDetails.Card.DisplayName);
            Assert.Equal(moving.MetadataVersion + 1,
                afterDetails.Card.MetadataVersion);
            Assert.Equal(
                LibraryAssetAvailability.Available,
                afterDetails.Card.Availability);
            Assert.Equal(moving.EmbeddedMetadata, afterDetails.AudioMetadata);
            AssertMetadata(
                afterDetails,
                moving,
                moving.MetadataVersion + 1);
            LibraryAssetDto listed = Assert.Single(
                await afterLibrary.SearchAsync(
                    LibraryQuery.Default,
                    cancellationToken),
                item => item.Id == moving.AssetId);
            Assert.Equal(moving.CandidateFilename, listed.ActualFilename);
            Assert.Equal(moving.DisplayName, listed.DisplayName);
            Assert.Equal(
                LibraryAssetAvailability.Available,
                listed.Availability);
            Assert.Equal(
                moving.EmbeddedMetadata,
                await new EfAudioMetadataStore(fixture.Contexts).LoadAsync(
                    moving.AssetId,
                    cancellationToken));
            AssertQueueMetadata(
                await afterLibrary.GetAudioQueueMetadataAsync(
                    [moving.AssetId, bystander.AssetId],
                    cancellationToken),
                moving,
                bystander,
                moving.MetadataVersion + 1);
            Assert.False(File.Exists(fixture.LibraryPath(moving.OldFilename)));
            Assert.Equal(
                movingBytes,
                await File.ReadAllBytesAsync(
                    fixture.LibraryPath(moving.CandidateFilename),
                    cancellationToken));

            await session.PlayAsync(cancellationToken);
            Assert.Equal(1, adapter.PrepareCalls);
            PreparedAudioCall prepared = Assert.Single(adapter.Prepared);
            Assert.Equal(moving.AssetId, prepared.Version.AssetId);
            Assert.Equal(
                moving.MetadataVersion + 1,
                prepared.Version.MetadataVersion);
            Assert.Equal(TimeSpan.FromSeconds(11), prepared.ResumePosition);
            Assert.Equal(movingBytes, prepared.Content);
            AudioSessionState playing = session.GetState();
            Assert.Equal(AudioPlaybackState.Playing, playing.State);
            Assert.Equal(queueRevisionBeforePlay, playing.QueueRevision);
            Assert.Equal(
                expectedEntryOrder,
                playing.Queue.Entries.Select(entry => entry.EntryId));
            Assert.Equal(entryA, playing.Queue.CurrentEntryId);
            Assert.Equal(
                expectedPlaybackOrder,
                playing.Queue.PlaybackOrder);
            Assert.Equal(
                moving.MetadataVersion + 1,
                playing.Queue.Entries.Single(entry =>
                    entry.EntryId == entryA).Asset.ExpectedMetadataVersion);
            Assert.Equal(
                bystander.MetadataVersion,
                playing.Queue.Entries.Single(entry =>
                    entry.EntryId == entryB).Asset.ExpectedMetadataVersion);
            Assert.Equal(
                progressB,
                playing.Queue.Progress[entryB]);
            Assert.Equal(
                moving.MetadataVersion + 1,
                playing.Queue.Progress[entryA].Source.MetadataVersion);
            Assert.Equal(
                progressA.Position,
                playing.Queue.Progress[entryA].Position);
            Assert.Equal(
                progressA.Duration,
                playing.Queue.Progress[entryA].Duration);
            Assert.NotNull(playing.Source);
            Assert.Equal(moving.AssetId, playing.Source.AssetId);
            Assert.Equal(
                moving.MetadataVersion + 1,
                playing.Source.MetadataVersion);
            Assert.Equal(moving.Sha256, playing.Source.SourceSha256);
            Assert.Equal(moving.Size, playing.Source.SourceLength);

            string activeLeaseCandidate = "third-alpha.wav";
            await File.WriteAllBytesAsync(
                fixture.LibraryPath(activeLeaseCandidate),
                movingBytes,
                cancellationToken);
            LibraryMissingRecordReassociationRequest activeLeaseRequest =
                fixture.ReassociationRequest(
                    moving,
                    activeLeaseCandidate,
                    fixture.LibraryPath(activeLeaseCandidate),
                    Guid.NewGuid(),
                    metadataVersion: moving.MetadataVersion + 1,
                    expectedActualFilename: moving.CandidateFilename);
            LibraryMissingReassociationResult activeLeaseBlocked =
                await reassociationService.ReassociateAsync(
                    activeLeaseRequest,
                    cancellationToken);
            Assert.Equal(
                LibraryMissingReassociationStatus.Rejected,
                activeLeaseBlocked.Status);
            Assert.Equal(
                LibraryMissingReassociationErrorCodes.ActiveOperation,
                activeLeaseBlocked.ErrorCode);
            Assert.Equal(
                moving.CandidateFilename,
                (await fixture.ReadAssetAsync(
                    moving.AssetId,
                    cancellationToken)).ActualFilename);
            Assert.Equal(
                moving.MetadataVersion + 1,
                (await fixture.ReadAssetAsync(
                    moving.AssetId,
                    cancellationToken)).MetadataVersion);
            Assert.Equal(1, await fixture.CountReceiptsAsync(cancellationToken));
            AudioSessionState stillPlaying = session.GetState();
            Assert.Equal(AudioPlaybackState.Playing, stillPlaying.State);
            Assert.Equal(queueRevisionBeforePlay, stillPlaying.QueueRevision);
            Assert.Equal(
                expectedEntryOrder,
                stillPlaying.Queue.Entries.Select(entry => entry.EntryId));
            Assert.Equal(entryA, stillPlaying.Queue.CurrentEntryId);

            await session.CloseAsync(cancellationToken);
            Assert.True(session.GetState().IsClosed);
        }

        await fixture.ReopenLeaseAsync(cancellationToken);
        await using (Runtime reopened = fixture.CreateRuntime())
        {
            IAudioQueueProgressStore reopenedStore =
                await reopened.StoreFactory.CreateAsync(cancellationToken);
            IAudioSourceAccess? reopenedAccess =
                await reopened.SourceFactory.CreateAsync(cancellationToken);
            var reopenedAdapter = new RecordingAdapter(
                new Dictionary<Guid, TimeSpan>
                {
                    [moving.AssetId] = TimeSpan.FromSeconds(30),
                    [bystander.AssetId] = TimeSpan.FromSeconds(10)
                });
            var reopenedHub = new AudioSessionHub();
            await using IAsyncDisposable reopenedHubLifetime = reopenedHub;
            await using AudioPlaybackSession reopenedSession =
                reopenedHub.GetOrCreate(
                    reopenedAccess,
                    () => reopenedAdapter,
                    out bool reopenedSourceOwnedBySession,
                    reopenedStore);
            reopenedAccess = null;
            Assert.True(reopenedSourceOwnedBySession);
            await reopenedSession.RestoreSavedAsync(cancellationToken);

            AudioSessionState restoredAfterReopen =
                reopenedSession.GetState();
            Assert.Equal(
                AudioPlaybackState.Paused,
                restoredAfterReopen.State);
            Assert.Null(restoredAfterReopen.Source);
            Assert.Equal(0, reopenedAdapter.PrepareCalls);
            Assert.True(restoredAfterReopen.StoredRevision >= 2);
            Assert.Equal(
                expectedEntryOrder,
                restoredAfterReopen.Queue.Entries.Select(entry =>
                    entry.EntryId));
            Assert.Equal(
                entryA,
                restoredAfterReopen.Queue.CurrentEntryId);
            Assert.Equal(
                expectedPlaybackOrder,
                restoredAfterReopen.Queue.PlaybackOrder);
            Assert.Equal(
                moving.MetadataVersion + 1,
                restoredAfterReopen.Queue.Entries.Single(entry =>
                    entry.EntryId == entryA).Asset.ExpectedMetadataVersion);
            Assert.Equal(
                bystander.MetadataVersion,
                restoredAfterReopen.Queue.Entries.Single(entry =>
                    entry.EntryId == entryB).Asset.ExpectedMetadataVersion);
            Assert.Equal(
                moving.MetadataVersion + 1,
                restoredAfterReopen.Queue.Progress[entryA]
                    .Source.MetadataVersion);
            Assert.Equal(
                progressA.Position,
                restoredAfterReopen.Queue.Progress[entryA].Position);
            Assert.Equal(
                progressB,
                restoredAfterReopen.Queue.Progress[entryB]);

            await reopenedSession.PlayAsync(cancellationToken);
            Assert.Equal(1, reopenedAdapter.PrepareCalls);
            PreparedAudioCall reopenedPrepared =
                Assert.Single(reopenedAdapter.Prepared);
            Assert.Equal(
                moving.MetadataVersion + 1,
                reopenedPrepared.Version.MetadataVersion);
            Assert.Equal(
                progressA.Position,
                reopenedPrepared.ResumePosition);
            Assert.Equal(movingBytes, reopenedPrepared.Content);
            AudioSessionState reopenedPlaying =
                reopenedSession.GetState();
            Assert.Equal(
                AudioPlaybackState.Playing,
                reopenedPlaying.State);
            Assert.NotNull(reopenedPlaying.Source);
            Assert.Equal(
                moving.MetadataVersion + 1,
                reopenedPlaying.Source.MetadataVersion);
            Assert.Equal(
                expectedEntryOrder,
                reopenedPlaying.Queue.Entries.Select(entry =>
                    entry.EntryId));
            Assert.Equal(
                entryA,
                reopenedPlaying.Queue.CurrentEntryId);
            Assert.Equal(
                progressB,
                reopenedPlaying.Queue.Progress[entryB]);
            Assert.False(File.Exists(fixture.LibraryPath(moving.OldFilename)));
            Assert.True(File.Exists(fixture.LibraryPath(moving.CandidateFilename)));

            await reopenedSession.CloseAsync(cancellationToken);
            Assert.True(reopenedSession.GetState().IsClosed);
        }
    }


    [Fact]
    public async Task Audio_reassociation_rejects_occupied_target_and_reappeared_source_without_changing_persisted_audio_state()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(
            cancellationToken);
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Audio,
            "missing-guard.wav",
            "candidate-guard.wav",
            Wave(0x29),
            "Guard Audio",
            "Embedded Guard",
            TimeSpan.FromSeconds(13),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                seed.CandidateFilename,
                cancellationToken);
        Assert.True(comparison.ReassociationEligible);
        await using Runtime runtime = fixture.CreateRuntime();
        await using EfLibraryMissingRecordStore reassociationStore =
            fixture.CreateReassociationStore(runtime);
        var service = new LibraryMissingRecordReassociationService(
            reassociationStore);
        IAudioQueueProgressStore queueStore =
            await runtime.StoreFactory.CreateAsync(cancellationToken);
        IAudioSourceAccess access =
            await runtime.SourceFactory.CreateAsync(cancellationToken);
        await using IAsyncDisposable accessOwner =
            Assert.IsAssignableFrom<IAsyncDisposable>(access);
        Guid entryId = Guid.NewGuid();
        var progress = new AudioSavedProgress(
            new AudioSourceVersion(
                seed.AssetId,
                seed.MetadataVersion,
                seed.Sha256,
                seed.Size),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(13),
            Completed: false);
        AudioPersistentSnapshot snapshot = new(
            AudioPersistentSnapshot.CurrentSchemaVersion,
            AudioPersistentSpaceKey.FromBinding(access.Binding),
            [new AudioQueueEntry(
                entryId,
                new AudioAssetReference(seed.AssetId, seed.MetadataVersion))],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>
            {
                [entryId] = progress
            },
            AudioRepeatMode.Off,
            Shuffle: false,
            [entryId]);
        AudioStateSaveResult saved = await queueStore.SaveAsync(
            0,
            snapshot,
            cancellationToken);
        Assert.Equal(AudioStateSaveStatus.Saved, saved.Status);

        await fixture.InsertOccupiedTargetAsync(
            seed.CandidateFilename,
            cancellationToken);
        LibraryMissingReassociationResult occupied =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            occupied.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.TargetOccupied,
            occupied.ErrorCode);
        MediaAssetRow afterOccupied = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, afterOccupied.ActualFilename);
        Assert.Equal(seed.MetadataVersion, afterOccupied.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
        AudioStoredSession storedAfterOccupied =
            Assert.IsType<AudioStoredSession>(
                await queueStore.LoadAsync(cancellationToken));
        Assert.Equal(1, storedAfterOccupied.Revision);
        Assert.Equal(snapshot.Entries, storedAfterOccupied.Snapshot.Entries);
        Assert.Equal(entryId, storedAfterOccupied.Snapshot.CurrentEntryId);
        Assert.Equal(
            progress,
            storedAfterOccupied.Snapshot.Progress[entryId]);

        await fixture.DeleteOccupiedTargetAsync(
            seed.CandidateFilename,
            seed.AssetId,
            cancellationToken);
        await File.WriteAllBytesAsync(
            fixture.LibraryPath(seed.OldFilename),
            Wave(0x67),
            cancellationToken);
        LibraryMissingReassociationResult reappeared =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            reappeared.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.Reappeared,
            reappeared.ErrorCode);
        MediaAssetRow afterReappeared = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, afterReappeared.ActualFilename);
        Assert.Equal(seed.MetadataVersion, afterReappeared.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
        AudioStoredSession storedAfterReappeared =
            Assert.IsType<AudioStoredSession>(
                await queueStore.LoadAsync(cancellationToken));
        Assert.Equal(1, storedAfterReappeared.Revision);
        Assert.Equal(snapshot.Entries, storedAfterReappeared.Snapshot.Entries);
        Assert.Equal(entryId, storedAfterReappeared.Snapshot.CurrentEntryId);
        Assert.Equal(
            progress,
            storedAfterReappeared.Snapshot.Progress[entryId]);
    }


    [Fact]
    public async Task Audio_reassociation_rejects_mislabeled_and_cross_extension_records_without_writes()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(
            cancellationToken);
        AssetSeed mislabeled = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Image,
            "not-audio.wav",
            "not-audio-renamed.wav",
            Wave(0x31),
            "Mislabeled Audio",
            embeddedTitle: null,
            duration: null,
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult mislabeledComparison =
            await fixture.CompareAsync(
                mislabeled,
                mislabeled.CandidateFilename,
                cancellationToken);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            mislabeledComparison.Status);
        Assert.False(mislabeledComparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            mislabeledComparison.ReassociationErrorCode);

        AssetSeed crossExtension = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Audio,
            "cross-format.wav",
            "cross-format.mp3",
            Wave(0x43),
            "Cross Extension Audio",
            "Embedded Cross",
            TimeSpan.FromSeconds(7),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult crossComparison =
            await fixture.CompareAsync(
                crossExtension,
                crossExtension.CandidateFilename,
                cancellationToken);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            crossComparison.Status);
        Assert.False(crossComparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            crossComparison.ReassociationErrorCode);

        await using Runtime runtime = fixture.CreateRuntime();
        await using EfLibraryMissingRecordStore reassociationStore =
            fixture.CreateReassociationStore(runtime);
        var service = new LibraryMissingRecordReassociationService(
            reassociationStore);
        LibraryMissingReassociationResult mislabeledCommit =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    mislabeled,
                    mislabeled.CandidateFilename,
                    mislabeledComparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            mislabeledCommit.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            mislabeledCommit.ErrorCode);
        LibraryMissingReassociationResult crossCommit =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    crossExtension,
                    crossExtension.CandidateFilename,
                    crossComparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            crossCommit.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            crossCommit.ErrorCode);

        MediaAssetRow mislabeledAfter = await fixture.ReadAssetAsync(
            mislabeled.AssetId,
            cancellationToken);
        Assert.Equal(
            mislabeled.OldFilename,
            mislabeledAfter.ActualFilename);
        Assert.Equal(
            mislabeled.MetadataVersion,
            mislabeledAfter.MetadataVersion);
        MediaAssetRow crossAfter = await fixture.ReadAssetAsync(
            crossExtension.AssetId,
            cancellationToken);
        Assert.Equal(
            crossExtension.OldFilename,
            crossAfter.ActualFilename);
        Assert.Equal(
            crossExtension.MetadataVersion,
            crossAfter.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
    }


    [Fact]
    public async Task Audio_reassociation_rejects_changed_candidate_and_stale_metadata_version()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(
            cancellationToken);
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Audio,
            "missing-negative.wav",
            "candidate-negative.wav",
            Wave(0x4D),
            "Negative Audio",
            "Embedded Negative",
            TimeSpan.FromSeconds(18),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                seed.CandidateFilename,
                cancellationToken);
        Assert.True(comparison.ReassociationEligible);
        await using Runtime runtime = fixture.CreateRuntime();
        await using EfLibraryMissingRecordStore reassociationStore =
            fixture.CreateReassociationStore(runtime);
        var service = new LibraryMissingRecordReassociationService(
            reassociationStore);
        string candidatePath = fixture.LibraryPath(seed.CandidateFilename);
        byte[] changed = seed.Bytes.ToArray();
        changed[^1] ^= 0x80;
        await File.WriteAllBytesAsync(
            candidatePath,
            changed,
            cancellationToken);
        LibraryMissingRecordReassociationRequest request =
            fixture.ReassociationRequest(
                seed,
                seed.CandidateFilename,
                comparison.CandidatePath!,
                Guid.NewGuid());
        LibraryMissingReassociationResult changedResult =
            await service.ReassociateAsync(request, cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            changedResult.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ContentMismatch,
            changedResult.ErrorCode);
        MediaAssetRow afterChanged = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, afterChanged.ActualFilename);
        Assert.Equal(seed.MetadataVersion, afterChanged.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));

        await File.WriteAllBytesAsync(
            candidatePath,
            seed.Bytes,
            cancellationToken);
        await fixture.SetMetadataVersionAsync(
            seed.AssetId,
            seed.MetadataVersion + 1,
            cancellationToken);
        LibraryMissingReassociationResult staleResult =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            staleResult.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.VersionConflict,
            staleResult.ErrorCode);
        MediaAssetRow afterStale = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, afterStale.ActualFilename);
        Assert.Equal(seed.MetadataVersion + 1, afterStale.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
    }


    private static void AssertMetadata(
        LibraryAssetDetailsDto details,
        AssetSeed seed,
        long expectedVersion)
    {
        Assert.Equal(seed.DisplayName, details.Metadata.DisplayName);
        Assert.Equal(expectedVersion, details.Metadata.Version);
        if (seed.IncludeTaxonomy)
        {
            Assert.Equal(
                seed.AuthorId,
                Assert.Single(details.Metadata.Authors).Id);
            Assert.Equal(seed.SeriesId, details.Metadata.Series?.Id);
            Assert.Equal(
                seed.TagId,
                Assert.Single(details.Metadata.Tags).Id);
        }
        else
        {
            Assert.Empty(details.Metadata.Authors);
            Assert.Null(details.Metadata.Series);
            Assert.Empty(details.Metadata.Tags);
        }
    }

    private static void AssertQueueMetadata(
        IReadOnlyList<LibraryAudioQueueMetadataDto> rows,
        AssetSeed moving,
        AssetSeed bystander,
        long movingMetadataVersion)
    {
        Assert.Equal(2, rows.Count);
        LibraryAudioQueueMetadataDto movingRow = Assert.Single(
            rows,
            row => row.AssetId == moving.AssetId);
        LibraryAudioQueueMetadataDto bystanderRow = Assert.Single(
            rows,
            row => row.AssetId == bystander.AssetId);
        Assert.Equal("Shared Audio Display", movingRow.DisplayName);
        Assert.Equal("Shared Audio Display", bystanderRow.DisplayName);
        Assert.Equal(movingMetadataVersion, movingRow.MetadataVersion);
        Assert.Equal(bystander.MetadataVersion, bystanderRow.MetadataVersion);
        Assert.Equal(
            moving.EmbeddedMetadata!.Title?.Value,
            movingRow.SongTitle);
        Assert.Equal(
            "Embedded Beta",
            bystanderRow.SongTitle);
        Assert.Equal(
            moving.EmbeddedMetadata.Artist?.Value,
            movingRow.Artist);
        Assert.Equal(
            bystander.EmbeddedMetadata!.Artist?.Value,
            bystanderRow.Artist);
        Assert.Equal(
            moving.EmbeddedMetadata.Album?.Value,
            movingRow.Album);
        Assert.Equal(
            bystander.EmbeddedMetadata.Album?.Value,
            bystanderRow.Album);
        Assert.Equal(moving.EmbeddedMetadata.Duration, movingRow.Duration);
        Assert.Equal(
            bystander.EmbeddedMetadata.Duration,
            bystanderRow.Duration);
        Assert.True(movingRow.IsAvailable);
        Assert.True(bystanderRow.IsAvailable);
    }

    private static byte[] Wave(int marker)
    {
        const int sampleRate = 8000;
        const int sampleCount = 800;
        byte[] wav = new byte[44 + sampleCount];
        wav[0] = (byte)'R';
        wav[1] = (byte)'I';
        wav[2] = (byte)'F';
        wav[3] = (byte)'F';
        WriteInt32(wav, 4, 36 + sampleCount);
        wav[8] = (byte)'W';
        wav[9] = (byte)'A';
        wav[10] = (byte)'V';
        wav[11] = (byte)'E';
        wav[12] = (byte)'f';
        wav[13] = (byte)'m';
        wav[14] = (byte)'t';
        wav[15] = (byte)' ';
        WriteInt32(wav, 16, 16);
        wav[20] = 1;
        wav[22] = 1;
        WriteInt32(wav, 24, sampleRate);
        WriteInt32(wav, 28, sampleRate);
        wav[32] = 1;
        wav[34] = 8;
        wav[36] = (byte)'d';
        wav[37] = (byte)'a';
        wav[38] = (byte)'t';
        wav[39] = (byte)'a';
        WriteInt32(wav, 40, sampleCount);
        for (int index = 0; index < sampleCount; index++)
        {
            wav[44 + index] = (byte)((marker + index * 7) & 0xFF);
        }

        return wav;

        static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }
    }

    private static AudioTechnicalMetadata MakeMetadata(
        string title,
        TimeSpan duration) =>
        new(
            new AudioTagMetadata(
                "Shared Album",
                AudioMetadataOrigin.FfprobeFormatTags),
            new AudioTagMetadata(
                "Shared Album Artist",
                AudioMetadataOrigin.FfprobeFormatTags),
            new AudioTagMetadata(
                "Shared Audio Artist",
                AudioMetadataOrigin.FfprobeStreamTags),
            new AudioTagMetadata(
                "1/2",
                AudioMetadataOrigin.FfprobeStreamTags),
            new AudioTagMetadata(
                "1/1",
                AudioMetadataOrigin.FfprobeStreamTags),
            new AudioTagMetadata(
                "2026",
                AudioMetadataOrigin.FfprobeStreamTags),
            duration,
            128000,
            "pcm_s16le",
            8000,
            1,
            new AudioTagMetadata(
                title,
                AudioMetadataOrigin.FfprobeStreamTags));

    private sealed record AssetSeed(
        Guid AssetId,
        string OldFilename,
        string CandidateFilename,
        string DisplayName,
        long MetadataVersion,
        long LifecycleVersion,
        long Size,
        string Sha256,
        byte[] Bytes,
        DateTimeOffset CreatedAtUtc,
        Guid AuthorId,
        Guid SeriesId,
        Guid TagId,
        bool IncludeTaxonomy,
        AudioTechnicalMetadata? EmbeddedMetadata);

    private sealed record PreparedAudioCall(
        Guid PlaybackId,
        AudioSourceVersion Version,
        TimeSpan? ResumePosition,
        byte[] Content);

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            string root,
            Win32RootIdentityResolver resolver,
            JsonRootClaimCoordinator coordinator,
            SpaceContext spaceContext,
            AppDataPaths paths,
            string libraryDirectory,
            Contexts contexts,
            IRootClaimLease lease)
        {
            _root = root;
            Resolver = resolver;
            Coordinator = coordinator;
            _spaceContext = spaceContext;
            Paths = paths;
            LibraryDirectory = libraryDirectory;
            Contexts = contexts;
            _lease = lease;
        }

        private readonly string _root;
        private readonly SpaceContext _spaceContext;
        private IRootClaimLease _lease;

        public Win32RootIdentityResolver Resolver { get; }
        public JsonRootClaimCoordinator Coordinator { get; }
        public AppDataPaths Paths { get; }
        public string LibraryDirectory { get; }
        public Contexts Contexts { get; }
        public IRootClaimLease Lease => _lease;

        public static async Task<Fixture> CreateAsync(
            CancellationToken cancellationToken)
        {
            string root = Directory.CreateTempSubdirectory(
                "tf-p3b-d2audio-").FullName;
            IRootClaimLease? lease = null;
            try
            {
                var resolver = new Win32RootIdentityResolver();
                using WindowsIdentity user = WindowsIdentity.GetCurrent();
                string sid = user.User?.Value
                    ?? throw new InvalidOperationException(
                        "P3B fixture requires a Windows SID.");
                string spacesParent = Path.Combine(root, "spaces");
                Directory.CreateDirectory(spacesParent);
                var coordinator = new JsonRootClaimCoordinator(
                    new SpaceRegistryLocation(
                        Path.Combine(root, "registry"),
                        sid),
                    resolver,
                    Guid.NewGuid());
                ManagedSpaceCreationResult created =
                    await new ManagedSpaceCreationService(
                        coordinator,
                        resolver).CreateAsync(
                        new ManagedSpaceCreationRequest(
                            "P3B D2 audio reassociation",
                            spacesParent,
                            "space-a",
                            ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
                        cancellationToken);
                Assert.True(created.Ready);
                SpaceContext spaceContext =
                    await coordinator.ResolveRegisteredReadyAsync(
                        created.SpaceId,
                        cancellationToken);
                lease = await coordinator.AcquireAsync(
                    new RootClaimRequest(
                        spaceContext,
                        RootClaimOperation.OpenExistingSpace,
                        RootWriterBoundary.CooperatingManagedWritersOnly,
                        []),
                    cancellationToken);
                string library = Path.Combine(
                    created.Paths.RootDirectory,
                    SpaceDescriptorContract.LibraryDirectory);
                string inbox = Path.Combine(
                    created.Paths.RootDirectory,
                    SpaceDescriptorContract.InboxDirectory);
                Directory.CreateDirectory(library);
                Directory.CreateDirectory(inbox);
                var contexts = new Contexts(created.Paths.DatabasePath);
                await new EfDirectorySettingsStore(contexts).SaveAsync(
                    new LibraryFolders(
                        inbox,
                        library,
                        created.Paths.DefaultWorkDirectory),
                    cancellationToken);
                return new Fixture(
                    root,
                    resolver,
                    coordinator,
                    spaceContext,
                    created.Paths,
                    library,
                    contexts,
                    lease);
            }
            catch
            {
                if (lease is not null)
                {
                    await lease.DisposeAsync();
                }
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
                throw;
            }
        }

        public Runtime CreateRuntime() => new(this);

        public string LibraryPath(string filename) =>
            Path.Combine(LibraryDirectory, filename);

        public LibraryQueryService CreateLibraryQueryService() =>
            new(
                new EfLibraryQueryStore(Contexts),
                new EfDirectorySettingsStore(Contexts),
                new LocalLibraryAvailabilityProbe(Contexts));

        public LibraryMissingRecordComparisonService
            CreateComparisonService() =>
            new(
                new EfLibraryQueryStore(Contexts),
                new EfDirectorySettingsStore(Contexts),
                new LocalLibraryAvailabilityProbe(Contexts),
                new Win32LibraryPathIdentityComparer());

        public EfLibraryMissingRecordStore CreateReassociationStore(
            Runtime runtime) =>
            new(
                Contexts,
                new LocalLibraryAvailabilityProbe(Contexts),
                runtime.GrantFactory);

        public LibraryMissingRecordComparisonRequest ComparisonRequest(
            AssetSeed seed,
            string candidateFilename) =>
            new(
                seed.AssetId,
                seed.OldFilename,
                seed.DisplayName,
                seed.OldFilename,
                seed.MetadataVersion,
                seed.CreatedAtUtc,
                seed.LifecycleVersion,
                LibraryDirectory,
                LibraryPath(candidateFilename));

        public async Task<LibraryMissingRecordComparisonResult> CompareAsync(
            AssetSeed seed,
            string candidateFilename,
            CancellationToken cancellationToken) =>
            await CreateComparisonService().CompareAsync(
                ComparisonRequest(seed, candidateFilename),
                cancellationToken);

        public LibraryMissingRecordReassociationRequest ReassociationRequest(
            AssetSeed seed,
            string targetFilename,
            string candidatePath,
            Guid operationId,
            long? metadataVersion = null,
            string? expectedActualFilename = null)
        {
            string expectedActual =
                expectedActualFilename ?? seed.OldFilename;
            return new LibraryMissingRecordReassociationRequest(
                operationId,
                seed.AssetId,
                expectedActual,
                seed.DisplayName,
                LibraryDirectory,
                expectedActual,
                targetFilename,
                metadataVersion ?? seed.MetadataVersion,
                seed.LifecycleVersion,
                seed.Size,
                seed.Sha256,
                candidatePath,
                LibraryStorageRoot.Library);
        }

        public async Task<AssetSeed> SeedAssetAsync(
            Guid assetId,
            MediaKind mediaKind,
            string oldFilename,
            string candidateFilename,
            byte[] bytes,
            string displayName,
            string? embeddedTitle,
            TimeSpan? duration,
            bool includeTaxonomy,
            CancellationToken cancellationToken)
        {
            AudioTechnicalMetadata? embedded = null;
            if (mediaKind == MediaKind.Audio)
            {
                if (embeddedTitle is null || duration is null)
                {
                    throw new ArgumentException(
                        "Audio fixture metadata is required.");
                }
                embedded = MakeMetadata(embeddedTitle, duration.Value);
            }

            await File.WriteAllBytesAsync(
                LibraryPath(candidateFilename),
                bytes,
                cancellationToken);
            string sha256 = Convert.ToHexString(
                SHA256.HashData(bytes));
            Guid authorId = includeTaxonomy ? Guid.NewGuid() : Guid.Empty;
            Guid seriesId = includeTaxonomy ? Guid.NewGuid() : Guid.Empty;
            Guid tagId = includeTaxonomy ? Guid.NewGuid() : Guid.Empty;
            string suffix = assetId.ToString("N")[..8];
            await using (MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken))
            {
                if (includeTaxonomy)
                {
                    context.TaxonomyTerms.AddRange(
                        new TaxonomyTermRow
                        {
                            Id = authorId,
                            Kind = "author",
                            DisplayName = $"Audio Author {suffix}",
                            NormalizedName = $"AUDIO AUTHOR {suffix}",
                            CreatedAtUtc = SeedTime,
                            UpdatedAtUtc = SeedTime
                        },
                        new TaxonomyTermRow
                        {
                            Id = seriesId,
                            Kind = "series",
                            DisplayName = $"Audio Series {suffix}",
                            NormalizedName = $"AUDIO SERIES {suffix}",
                            CreatedAtUtc = SeedTime,
                            UpdatedAtUtc = SeedTime
                        },
                        new TaxonomyTermRow
                        {
                            Id = tagId,
                            Kind = "tag",
                            DisplayName = $"Audio Tag {suffix}",
                            NormalizedName = $"AUDIO TAG {suffix}",
                            CreatedAtUtc = SeedTime,
                            UpdatedAtUtc = SeedTime
                        });
                    await context.SaveChangesAsync(cancellationToken);
                }

                context.MediaAssets.Add(new MediaAssetRow
                {
                    Id = assetId,
                    MediaKind = mediaKind,
                    ActualFilename = oldFilename,
                    RelativePath = oldFilename,
                    NormalizedRelativePath = oldFilename.ToUpperInvariant(),
                    StorageRoot = LibraryStorageRoot.Library,
                    DisplayName = displayName,
                    Size = bytes.LongLength,
                    Sha256 = sha256,
                    SeriesId = includeTaxonomy ? seriesId : null,
                    MetadataVersion = 1,
                    LifecycleState = LibraryLifecycleState.Active,
                    LifecycleVersion = 1,
                    CreatedAtUtc = SeedTime,
                    UpdatedAtUtc = SeedTime
                });
                await context.SaveChangesAsync(cancellationToken);

                if (embedded is not null)
                {
                    context.AudioMetadata.Add(new AudioMetadataRow
                    {
                        MediaAssetId = assetId,
                        Album = embedded.Album?.Value,
                        AlbumOrigin = embedded.Album?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        AlbumArtist = embedded.AlbumArtist?.Value,
                        AlbumArtistOrigin = embedded.AlbumArtist?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        Artist = embedded.Artist?.Value,
                        ArtistOrigin = embedded.Artist?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        Track = embedded.Track?.Value,
                        TrackOrigin = embedded.Track?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        Disc = embedded.Disc?.Value,
                        DiscOrigin = embedded.Disc?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        Year = embedded.Year?.Value,
                        YearOrigin = embedded.Year?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        Title = embedded.Title?.Value,
                        TitleOrigin = embedded.Title?.Origin
                            ?? AudioMetadataOrigin.Unknown,
                        DurationTicks = embedded.Duration?.Ticks,
                        Bitrate = embedded.Bitrate,
                        CodecName = embedded.CodecName,
                        SampleRate = embedded.SampleRate,
                        Channels = embedded.Channels,
                        UpdatedAtUtc = SeedTime
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }

                if (includeTaxonomy)
                {
                    context.MediaAssetAuthors.Add(new MediaAssetAuthorRow
                    {
                        MediaAssetId = assetId,
                        AuthorId = authorId,
                        Ordinal = 0
                    });
                    context.MediaAssetTags.Add(new MediaAssetTagRow
                    {
                        MediaAssetId = assetId,
                        TagId = tagId,
                        Ordinal = 0
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }
            }

            return new AssetSeed(
                assetId,
                oldFilename,
                candidateFilename,
                displayName,
                MetadataVersion: 1,
                LifecycleVersion: 1,
                bytes.LongLength,
                sha256,
                bytes,
                SeedTime,
                authorId,
                seriesId,
                tagId,
                includeTaxonomy,
                embedded);
        }

        public async Task<MediaAssetRow> ReadAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken);
            return await context.MediaAssets
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == assetId,
                    cancellationToken);
        }

        public async Task<LibraryMissingReassociationOperationRow>
            ReadReceiptAsync(
                Guid operationId,
                CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken);
            return await context.LibraryMissingReassociationOperations
                .AsNoTracking()
                .SingleAsync(
                    item => item.OperationId == operationId,
                    cancellationToken);
        }

        public async Task<long> CountReceiptsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken);
            return await context.LibraryMissingReassociationOperations
                .LongCountAsync(cancellationToken);
        }

        public async Task InsertOccupiedTargetAsync(
            string targetFilename,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken);
            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = Guid.NewGuid(),
                MediaKind = MediaKind.Audio,
                ActualFilename = targetFilename,
                RelativePath = targetFilename,
                NormalizedRelativePath = targetFilename.ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Library,
                DisplayName = "Occupied target",
                Size = 1,
                Sha256 = new string('C', 64),
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task DeleteOccupiedTargetAsync(
            string targetFilename,
            Guid excludedAssetId,
            CancellationToken cancellationToken)
        {
            string normalized = targetFilename.ToUpperInvariant();
            await using MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken);
            await context.MediaAssets
                .Where(row =>
                    row.NormalizedRelativePath == normalized
                    && row.Id != excludedAssetId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        public async Task SetMetadataVersionAsync(
            Guid assetId,
            long metadataVersion,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Contexts.CreateDbContextAsync(cancellationToken);
            MediaAssetRow asset = await context.MediaAssets.SingleAsync(
                item => item.Id == assetId,
                cancellationToken);
            asset.MetadataVersion = metadataVersion;
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task ReopenLeaseAsync(
            CancellationToken cancellationToken)
        {
            await _lease.DisposeAsync();
            _lease = await Coordinator.AcquireAsync(
                new RootClaimRequest(
                    _spaceContext,
                    RootClaimOperation.OpenExistingSpace,
                    RootWriterBoundary.CooperatingManagedWritersOnly,
                    []),
                cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await _lease.DisposeAsync();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }

    private sealed class Runtime : IAsyncDisposable
    {
        private readonly LibraryLifecycleContentUseRegistry _contentUses = new();
        private readonly LibraryLifecycleContentUseRegistry.ProducerRegistration[]
            _supportProducers;

        public Runtime(Fixture fixture)
        {
            _supportProducers =
            [
                _contentUses.RegisterProducer(
                    LibraryLifecycleContentProducer.ComicReader,
                    new object()),
                _contentUses.RegisterProducer(
                    LibraryLifecycleContentProducer.Preview,
                    new object()),
                _contentUses.RegisterProducer(
                    LibraryLifecycleContentProducer.Thumbnail,
                    new object()),
                _contentUses.RegisterProducer(
                    LibraryLifecycleContentProducer.Ingest,
                    new object())
            ];
            var settingsStore = new EfDirectorySettingsStore(
                fixture.Contexts);
            var settings = new DirectorySettingsService(
                new LocalDirectoryProbe(),
                settingsStore);
            GrantFactory = new CurrentHostLibraryLifecycleGrantFactory(
                fixture.Contexts,
                fixture.Paths,
                settingsStore,
                fixture.Coordinator,
                _contentUses,
                managedLease: fixture.Lease);
            SourceFactory = new AudioSourceAccessFactory(
                fixture.Contexts,
                fixture.Paths,
                settings,
                fixture.Coordinator,
                managedSpaceLease: fixture.Lease,
                identityProbe: fixture.Resolver,
                lifecycleContentUses: _contentUses);
            StoreFactory = new AudioQueueProgressStoreFactory(SourceFactory);
        }

        public CurrentHostLibraryLifecycleGrantFactory GrantFactory
        {
            get;
        }
        public AudioSourceAccessFactory SourceFactory { get; }
        public AudioQueueProgressStoreFactory StoreFactory { get; }

        public async ValueTask DisposeAsync()
        {
            await SourceFactory.DisposeAsync();
            foreach (var registration in _supportProducers)
            {
                await registration.DisposeAsync();
            }
            await GrantFactory.DisposeAsync();
        }
    }

    private sealed class Contexts(string databasePath)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext> _options =
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadWrite,
                    Pooling = false
                }.ToString())
                .Options;

        public MediaDesktopDbContext CreateDbContext() =>
            new(_options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class RecordingAdapter(
        IReadOnlyDictionary<Guid, TimeSpan> durations)
        : IAudioPlaybackAdapter
    {
        private AudioPlaybackState _state = AudioPlaybackState.Stopped;
        private TimeSpan _position;
        private TimeSpan _duration;

        public List<PreparedAudioCall> Prepared { get; } = [];
        public int PrepareCalls => Prepared.Count;

        public event Action<AudioPlaybackObservation>? PlaybackChanged
        {
            add { }
            remove { }
        }

        public async Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken)
        {
            using var content = new MemoryStream();
            await source.Content.CopyToAsync(content, cancellationToken);
            _duration = durations.TryGetValue(
                source.Version.AssetId,
                out TimeSpan configured)
                    ? configured
                    : TimeSpan.Zero;
            _position = resumePosition ?? TimeSpan.Zero;
            _state = AudioPlaybackState.Paused;
            Prepared.Add(new PreparedAudioCall(
                playbackId,
                source.Version,
                resumePosition,
                content.ToArray()));
            return new AudioPlaybackObservation(
                playbackId,
                _state,
                _position,
                _duration);
        }

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _state = AudioPlaybackState.Playing;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                _state,
                _position,
                _duration));
        }

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _state = AudioPlaybackState.Paused;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                _state,
                _position,
                _duration));
        }

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _position = position;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                _state,
                _position,
                _duration));
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _state = AudioPlaybackState.Stopped;
            _position = TimeSpan.Zero;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
