using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

public sealed class EfLibraryLifecycleStoreTests
{
    [Fact]
    public async Task Inspect_reads_file_identity_path_and_ready_gate()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();

        LibraryLifecycleSnapshot snapshot = Assert.IsType<
            LibraryLifecycleSnapshot>(
                await fixture.Store.InspectAsync(
                    seeded.AssetId,
                    TestContext.Current.CancellationToken));

        Assert.Same(fixture.Factory.Scope, snapshot.Binding.Scope);
        Assert.Equal(seeded.MetadataVersion, snapshot.Binding.MetadataVersion);
        Assert.Equal(1, snapshot.Binding.LifecycleVersion);
        Assert.Equal(LibraryLifecycleState.Active, snapshot.State);
        Assert.Equal(
            LibraryLifecycleAccess.Permitted,
            snapshot.Access);
        Assert.Equal(
            LibraryLifecycleContentState.Matches,
            snapshot.ContentState);
        Assert.Equal(
            LibraryLifecyclePathState.ReservedForAsset,
            snapshot.PathState);
        Assert.Equal(seeded.AssetId, snapshot.PathOwnerAssetId);
        Assert.True(snapshot.BlockersKnown);
        Assert.Empty(snapshot.Blockers);
        LibraryLifecycleContentIdentity content = Assert.IsType<
            LibraryLifecycleContentIdentity>(snapshot.Binding.Content);
        Assert.Equal(MediaKind.Image, content.MediaKind);
        Assert.Equal(LibraryAssetEntryKind.File, content.EntryKind);
        Assert.Equal(seeded.Sha256, content.Sha256);
        Assert.Equal(seeded.Length, content.Length);
        Assert.Null(content.SourceVersionId);
    }

    [Fact]
    public async Task Commit_changes_only_lifecycle_and_replays_operation()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        PersistedAsset before = await fixture.ReadAssetAsync(seeded.AssetId);
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);

        LibraryLifecycleStoreResult first = await fixture.Store.TryCommitAsync(
            preview,
            TestContext.Current.CancellationToken);
        LibraryLifecycleStoreResult replay = await fixture.Store.TryCommitAsync(
            preview,
            TestContext.Current.CancellationToken);
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);

        Assert.Equal(LibraryLifecycleStatus.Committed, first.Status);
        Assert.Equal(LibraryLifecycleStatus.Committed, replay.Status);
        AssertSameOperation(first.Operation!, replay.Operation!);
        Assert.Equal(LibraryLifecycleState.Archived, after.State);
        Assert.Equal(2, after.LifecycleVersion);
        Assert.Equal(before.MediaKind, after.MediaKind);
        Assert.Equal(before.ActualFilename, after.ActualFilename);
        Assert.Equal(before.RelativePath, after.RelativePath);
        Assert.Equal(
            before.NormalizedRelativePath,
            after.NormalizedRelativePath);
        Assert.Equal(before.DisplayName, after.DisplayName);
        Assert.Equal(before.Size, after.Size);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.SeriesId, after.SeriesId);
        Assert.Equal(before.MetadataVersion, after.MetadataVersion);
        Assert.Equal(before.CreatedAtUtc, after.CreatedAtUtc);
        Assert.Equal(before.UpdatedAtUtc, after.UpdatedAtUtc);
        Assert.Equal(before.AuthorIds, after.AuthorIds);
        Assert.Equal(before.TagIds, after.TagIds);
        Assert.Equal(1, await fixture.CountOperationsAsync());

        LibraryLifecycleRecordedOperation recorded = Assert.IsType<
            LibraryLifecycleRecordedOperation>(
                await fixture.Store.FindOperationAsync(
                    preview.Request.OperationId,
                    TestContext.Current.CancellationToken));
        AssertSamePreview(preview, recorded.Intent);
        Assert.Equal(
            preview.Request.ExpectedScope.SessionEpoch,
            recorded.Intent.Request.ExpectedScope.SessionEpoch);
        Assert.Same(
            recorded.Intent.Request.ExpectedScope,
            recorded.Intent.Binding.Scope);
        Assert.Same(
            recorded.Intent.Request.ExpectedScope,
            recorded.ResultBinding.Scope);
        Assert.Equal(2, recorded.ResultBinding.LifecycleVersion);
    }

    [Fact]
    public async Task Different_payload_for_same_operation_is_conflict()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        Assert.Equal(
            LibraryLifecycleStatus.Committed,
            (await fixture.Store.TryCommitAsync(
                preview,
                TestContext.Current.CancellationToken)).Status);

        LibraryLifecyclePreview different = preview with
        {
            Request = preview.Request with
            {
                Action = LibraryLifecycleAction.Remove
            },
            TargetState = LibraryLifecycleState.Removed
        };
        LibraryLifecycleStoreResult result =
            await fixture.Store.TryCommitAsync(
                different,
                TestContext.Current.CancellationToken);

        Assert.Equal(LibraryLifecycleStatus.OperationConflict, result.Status);
        Assert.Contains(
            result.Issues,
            issue => issue.Code == LibraryLifecycleCode.OperationConflict);
        Assert.Equal(1, await fixture.CountOperationsAsync());
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Archived, after.State);
        Assert.Equal(2, after.LifecycleVersion);
    }

    [Fact]
    public async Task Late_nonterminal_software_launch_is_rechecked_in_commit_transaction()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        Guid launchId = Guid.NewGuid();
        await fixture.Database.ExecuteSqlAsync(
            $"""
            PRAGMA foreign_keys = OFF;
            INSERT INTO software_launch_operations
                (launch_id, package_id, media_asset_id, import_operation_id,
                 publication_id, launch_ordinal, metadata_version,
                 lifecycle_version, config_fingerprint, import_fingerprint,
                 relative_payload_path, payload_sha256, payload_version,
                 relative_executable_path, executable_length,
                 executable_sha256, state, revision, created_at_utc,
                 updated_at_utc)
            VALUES
                ('{launchId:D}', '{seeded.AssetId:D}', '{seeded.AssetId:D}',
                 '{Guid.NewGuid():D}', '{Guid.NewGuid():D}', 0, 7, 1,
                 '{new string('A', 64)}', '{new string('B', 64)}',
                 'late/payload', '{new string('C', 64)}', 1,
                 'late/payload/app.exe', 3, '{new string('D', 64)}',
                 'starting', 0, '{Fixture.FixedNow:O}', '{Fixture.FixedNow:O}')
            """);

        LibraryLifecycleStoreResult result =
            await fixture.Store.TryCommitAsync(
                preview,
                TestContext.Current.CancellationToken);

        Assert.Equal(LibraryLifecycleStatus.Blocked, result.Status);
        LibraryLifecycleIssue issue = Assert.Single(result.Issues);
        Assert.Equal(
            LibraryLifecycleCode.SoftwareLaunchActive,
            issue.Code);
        Assert.Equal(launchId, issue.SoftwareLaunchId);
        Assert.Equal(1, fixture.Admission.MaintenanceSealCalls);
        Assert.Equal(1,
            fixture.Admission.ReleasedMaintenanceLeases);
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Active, after.State);
        Assert.Equal(1, after.LifecycleVersion);
        Assert.Equal(0, await fixture.CountOperationsAsync());
    }

    [Fact]
    public async Task New_session_reads_history_but_cannot_replay_old_scope()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview old = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        Assert.Equal(
            LibraryLifecycleStatus.Committed,
            (await fixture.Store.TryCommitAsync(
                old,
                TestContext.Current.CancellationToken)).Status);

        (EfLibraryLifecycleStore nextStore,
            FakeGrantFactory nextFactory) = fixture.NewSession();
        LibraryLifecycleHostScope current = await nextStore.GetScopeAsync(
            TestContext.Current.CancellationToken);
        LibraryLifecycleRecordedOperation history = Assert.IsType<
            LibraryLifecycleRecordedOperation>(
                await nextStore.FindOperationAsync(
                    old.Request.OperationId,
                    TestContext.Current.CancellationToken));
        Assert.NotSame(current, history.Intent.Request.ExpectedScope);
        Assert.Same(
            history.Intent.Request.ExpectedScope,
            history.Intent.Binding.Scope);
        Assert.Same(
            history.Intent.Request.ExpectedScope,
            history.ResultBinding.Scope);
        Assert.Equal(
            old.Request.ExpectedScope.SessionEpoch,
            history.Intent.Request.ExpectedScope.SessionEpoch);
        Assert.NotEqual(
            current.SessionEpoch,
            history.Intent.Request.ExpectedScope.SessionEpoch);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => nextStore.TryCommitAsync(
                old,
                TestContext.Current.CancellationToken));

        LibraryLifecycleSnapshot currentSnapshot = Assert.IsType<
            LibraryLifecycleSnapshot>(
                await nextStore.InspectAsync(
                    seeded.AssetId,
                    TestContext.Current.CancellationToken));
        var differentPayload = new LibraryLifecyclePreview(
            new LibraryLifecycleRequest(
                current,
                old.Request.OperationId,
                seeded.AssetId,
                LibraryLifecycleAction.Remove,
                currentSnapshot.Binding.MetadataVersion,
                currentSnapshot.Binding.LifecycleVersion),
            currentSnapshot.Binding,
            LibraryLifecycleState.Archived,
            LibraryLifecycleState.Removed);
        LibraryLifecycleStoreResult conflict =
            await nextStore.TryCommitAsync(
                differentPayload,
                TestContext.Current.CancellationToken);

        Assert.Equal(LibraryLifecycleStatus.OperationConflict, conflict.Status);
        Assert.Equal(1, await fixture.CountOperationsAsync());
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Archived, after.State);
        Assert.Equal(2, after.LifecycleVersion);
        Assert.Same(current, nextFactory.Scope);
    }

    [Fact]
    public async Task Stale_version_does_not_write_or_record()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview stale = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        await fixture.SetLifecycleAsync(
            seeded.AssetId,
            LibraryLifecycleState.Active,
            4);

        LibraryLifecycleStoreResult result =
            await fixture.Store.TryCommitAsync(
                stale,
                TestContext.Current.CancellationToken);

        Assert.Equal(LibraryLifecycleStatus.VersionConflict, result.Status);
        Assert.Contains(
            result.Issues,
            issue => issue.Code == LibraryLifecycleCode.StaleVersion);
        Assert.Equal(0, await fixture.CountOperationsAsync());
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(4, after.LifecycleVersion);
    }

    [Fact]
    public async Task Missing_same_asset_gate_is_pending_without_write()
    {
        await using Fixture fixture = await Fixture.CreateAsync(
            mutationReady: false);
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);

        LibraryLifecycleStoreResult result =
            await fixture.Store.TryCommitAsync(
                preview,
                TestContext.Current.CancellationToken);

        Assert.Equal(LibraryLifecycleStatus.Pending, result.Status);
        Assert.Contains(
            result.Issues,
            issue => issue.Code == LibraryLifecycleCode.BlockersUnknown);
        Assert.Equal(0, await fixture.CountOperationsAsync());
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Active, after.State);
        Assert.Equal(1, after.LifecycleVersion);
    }

    [Fact]
    public async Task Database_mismatch_fails_before_store_io()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        PersistedAsset before = await fixture.ReadAssetAsync(seeded.AssetId);
        string otherDatabasePath = Path.Combine(
            fixture.DataRoot,
            "other.db");
        await CreateDatabaseAsync(otherDatabasePath);
        var observation = new DatabaseObservation();
        var observedFactory = new ObservedContextFactory(
            fixture.Database.DatabasePath,
            observation);
        var wrongFactory = new FakeGrantFactory(
            otherDatabasePath,
            fixture.Factory.DataRootSnapshot,
            fixture.Factory.LibraryRootSnapshot,
            mutationReady: true);
        var wrongStore = new EfLibraryLifecycleStore(
            wrongFactory,
            observedFactory,
            new DirectoryComicSourceReader(),
            new ReadySoftwareLaunchAdmissionGate());
        observation.Reset();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => wrongStore.GetScopeAsync(
                TestContext.Current.CancellationToken));

        Assert.Equal(0, observation.ConnectionOpenCount);
        Assert.Equal(0, observation.CommandCount);
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(before.AssetId, after.AssetId);
        Assert.Equal(before.Size, after.Size);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.Equal(before.MetadataVersion, after.MetadataVersion);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.LifecycleVersion, after.LifecycleVersion);
        Assert.Equal(before.UpdatedAtUtc, after.UpdatedAtUtc);
        Assert.Equal(0, await fixture.CountOperationsAsync());
    }

    private static async Task CreateDatabaseAsync(string path)
    {
        await using var connection = new SqliteConnection(
            $"Data Source={path};Pooling=False");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE marker (id INTEGER NOT NULL)";
        await command.ExecuteNonQueryAsync(
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Changed_file_content_blocks_commit_without_record()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        await File.WriteAllTextAsync(
            seeded.FullPath,
            "changed after preview",
            TestContext.Current.CancellationToken);

        LibraryLifecycleStoreResult result =
            await fixture.Store.TryCommitAsync(
                preview,
                TestContext.Current.CancellationToken);

        Assert.Equal(LibraryLifecycleStatus.Blocked, result.Status);
        Assert.Contains(
            result.Issues,
            issue => issue.Code == LibraryLifecycleCode.ContentChanged);
        Assert.Equal(0, await fixture.CountOperationsAsync());
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Active, after.State);
        Assert.Equal(1, after.LifecycleVersion);
    }

    [Fact]
    public async Task Receipt_failure_rolls_back_lifecycle_update()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        await fixture.Database.ExecuteSqlAsync(
            """
            CREATE TRIGGER test_fail_library_lifecycle_receipt
            BEFORE INSERT ON library_lifecycle_operations
            BEGIN
                SELECT RAISE(ABORT, 'test lifecycle receipt failure');
            END
            """);

        await Assert.ThrowsAnyAsync<Exception>(
            () => fixture.Store.TryCommitAsync(
                preview,
                TestContext.Current.CancellationToken));

        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Active, after.State);
        Assert.Equal(1, after.LifecycleVersion);
        Assert.Equal(0, await fixture.CountOperationsAsync());
    }

    [Fact]
    public async Task Restore_reads_active_comic_directory_identity()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedComicDirectoryAsync();
        await fixture.SetLifecycleAsync(
            seeded.AssetId,
            LibraryLifecycleState.Archived,
            2);

        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Restore);
        LibraryLifecycleContentIdentity content = Assert.IsType<
            LibraryLifecycleContentIdentity>(
                preview.Binding.Content);
        Assert.Equal(MediaKind.Comic, content.MediaKind);
        Assert.Equal(
            LibraryAssetEntryKind.ImageDirectory,
            content.EntryKind);
        Assert.Equal(seeded.Sha256, content.Sha256);
        Assert.Equal(seeded.Length, content.Length);
        Assert.Equal(seeded.SourceVersionId, content.SourceVersionId);

        LibraryLifecycleStoreResult result =
            await fixture.Store.TryCommitAsync(
                preview,
                TestContext.Current.CancellationToken);
        Assert.Equal(LibraryLifecycleStatus.Committed, result.Status);
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Active, after.State);
        Assert.Equal(3, after.LifecycleVersion);
    }

    [Fact]
    public async Task Source_close_failure_retains_the_exact_chain_and_retries_it()
    {
        FailingFileStream? source = null;
        await using Fixture fixture = await Fixture.CreateAsync(
            sourceStreams: path =>
                source = new FailingFileStream(path, failDisposeCount: 1));
        SeededAsset seeded = await fixture.SeedFileAsync();

        EfLibraryLifecycleStore.SourceCloseException failure =
            await Assert.ThrowsAsync<
                EfLibraryLifecycleStore.SourceCloseException>(
                () => fixture.Store.InspectAsync(
                    seeded.AssetId,
                    TestContext.Current.CancellationToken));

        Assert.NotNull(source);
        LibraryLifecycleCloseFailure retained = Assert.Single(
            fixture.Store.SnapshotCloseFailures().Failures);
        var chain = Assert.IsType<
            EfLibraryLifecycleStore.RetainedResourceCloseChain>(
                retained.Resource);
        Assert.Same(failure, retained.Failure);
        Assert.Same(failure, chain.PrimaryFailure);
        Assert.Same(failure.Stream, source);
        Assert.Null(failure.OperationFailure);
        Assert.IsType<IOException>(failure.CloseFailure);
        Assert.Same(source, chain.Source);
        Assert.NotNull(chain.Transaction);
        MediaDesktopDbContext context = Assert.IsType<
            MediaDesktopDbContext>(chain.Context);
        var use = Assert.IsType<FakeMutationUse>(chain.Use);
        var grant = Assert.IsType<FakeGrant>(chain.Grant);
        Assert.Equal(LibraryLifecyclePhase.Inspect, chain.Phase);
        Assert.Equal(
            LibraryLifecycleCommitKnowledge.NotAttempted,
            chain.CommitKnowledge);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.Equal(0, use.DisposeAttempts);
        Assert.Equal(0, grant.DisposeAttempts);
        LibraryLifecycleServiceException blocked =
            await Assert.ThrowsAsync<LibraryLifecycleServiceException>(
                () => fixture.Store.InspectAsync(
                    seeded.AssetId,
                    TestContext.Current.CancellationToken));
        Assert.Equal(LibraryLifecycleCode.AccessUnknown, blocked.Code);

        await fixture.Store.RetryUncertainCloseAsync(
            TestContext.Current.CancellationToken);

        Assert.Empty(fixture.Store.SnapshotCloseFailures().Failures);
        Assert.Equal(2, source.DisposeAttempts);
        Assert.Equal(1, use.DisposeAttempts);
        Assert.Equal(1, grant.DisposeAttempts);
        Assert.Null(chain.Source);
        Assert.Null(chain.Transaction);
        Assert.Null(chain.Context);
        Assert.Null(chain.Use);
        Assert.Null(chain.Grant);
        Assert.Throws<ObjectDisposedException>(
            () => _ = context.Database);
    }

    [Fact]
    public async Task Committed_cleanup_retry_failure_preserves_the_original_receipt()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        SeededAsset seeded = await fixture.SeedFileAsync();
        LibraryLifecyclePreview preview = await fixture.PreviewAsync(
            seeded.AssetId,
            LibraryLifecycleAction.Archive);
        fixture.Factory.FailNextGrantClose(2);

        LibraryLifecycleServiceException committed =
            await Assert.ThrowsAsync<LibraryLifecycleServiceException>(
                () => fixture.Store.TryCommitAsync(
                    preview,
                    TestContext.Current.CancellationToken));

        Assert.Equal(LibraryLifecyclePhase.Commit, committed.Phase);
        Assert.Equal(
            LibraryLifecycleCommitKnowledge.Committed,
            committed.CommitKnowledge);
        LibraryLifecycleRecordedOperation recorded = Assert.IsType<
            LibraryLifecycleRecordedOperation>(committed.Operation);
        LibraryLifecycleCloseFailure retained = Assert.Single(
            fixture.Store.SnapshotCloseFailures().Failures);
        var chain = Assert.IsType<
            EfLibraryLifecycleStore.RetainedResourceCloseChain>(
                retained.Resource);
        Assert.Equal(
            LibraryLifecycleCommitKnowledge.Committed,
            chain.CommitKnowledge);
        Assert.Same(recorded, chain.CommittedOperation);
        Assert.Equal(1, await fixture.CountOperationsAsync());
        Assert.Equal(1, fixture.Admission.MaintenanceSealCalls);
        Assert.Equal(1, fixture.Admission.ActiveMaintenanceLeases);
        Assert.Equal(0,
            fixture.Admission.ReleasedMaintenanceLeases);

        await Assert.ThrowsAsync<IOException>(
            () => fixture.Store.RetryUncertainCloseAsync(
                TestContext.Current.CancellationToken).AsTask());

        Assert.Same(
            chain,
            Assert.Single(
                fixture.Store.SnapshotCloseFailures().Failures).Resource);
        Assert.Equal(
            LibraryLifecycleCommitKnowledge.Committed,
            chain.CommitKnowledge);
        Assert.Same(recorded, chain.CommittedOperation);
        Assert.NotEmpty(chain.CleanupFailures);
        Assert.Equal(1, fixture.Admission.ActiveMaintenanceLeases);
        Assert.Equal(0,
            fixture.Admission.ReleasedMaintenanceLeases);
        PersistedAsset after = await fixture.ReadAssetAsync(seeded.AssetId);
        Assert.Equal(LibraryLifecycleState.Archived, after.State);
        Assert.Equal(2, after.LifecycleVersion);
        Assert.Equal(1, await fixture.CountOperationsAsync());

        (EfLibraryLifecycleStore refreshedStore, _) = fixture.NewSession();
        LibraryLifecycleRecordedOperation refreshed = Assert.IsType<
            LibraryLifecycleRecordedOperation>(
                await refreshedStore.FindOperationAsync(
                    recorded.Intent.Request.OperationId,
                    TestContext.Current.CancellationToken));
        AssertSameOperation(recorded, refreshed);

        await fixture.Store.RetryUncertainCloseAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(fixture.Store.SnapshotCloseFailures().Failures);
        Assert.Equal(0, fixture.Admission.ActiveMaintenanceLeases);
        Assert.Equal(1,
            fixture.Admission.ReleasedMaintenanceLeases);
        Assert.Equal(1, await fixture.CountOperationsAsync());
        Assert.Equal(LibraryLifecycleState.Archived, after.State);
        Assert.Equal(2, after.LifecycleVersion);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private static readonly byte[] OnePixelPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        private readonly TestMediaDatabase _database;
        private readonly FakeGrantFactory _factory;

        private Fixture(
            TestMediaDatabase database,
            FakeGrantFactory factory,
            string dataRoot,
            string libraryRoot,
            Func<string, FileStream>? sourceStreams)
        {
            _database = database;
            _factory = factory;
            DataRoot = dataRoot;
            LibraryRoot = libraryRoot;
            Admission = new ReadySoftwareLaunchAdmissionGate();
            Store = sourceStreams is null
                ? new(
                    factory,
                    database.CreateContextFactory(),
                    new DirectoryComicSourceReader(),
                    Admission)
                : new(
                    factory,
                    database.CreateContextFactory(),
                    new DirectoryComicSourceReader(),
                    sourceStreams,
                    Admission);
        }

        public string DataRoot { get; }
        public string LibraryRoot { get; }
        public TestMediaDatabase Database => _database;
        public FakeGrantFactory Factory => _factory;
        public ReadySoftwareLaunchAdmissionGate Admission { get; }
        public EfLibraryLifecycleStore Store { get; }

        public (EfLibraryLifecycleStore Store, FakeGrantFactory Factory)
            NewSession()
        {
            var factory = new FakeGrantFactory(
                _database.DatabasePath,
                Snapshot(DataRoot),
                Snapshot(LibraryRoot),
                mutationReady: true);
            return (
                new EfLibraryLifecycleStore(
                    factory,
                    _database.CreateContextFactory(),
                    new DirectoryComicSourceReader(),
                    new ReadySoftwareLaunchAdmissionGate()),
                factory);
        }

        public static async Task<Fixture> CreateAsync(
            bool mutationReady = true,
            Func<string, FileStream>? sourceStreams = null)
        {
            TestMediaDatabase database =
                await TestMediaDatabase.CreateAsync();
            await database.MigrateAsync();
            string dataRoot = Path.TrimEndingDirectorySeparator(
                Path.GetDirectoryName(database.DatabasePath)!);
            string libraryRoot = Path.Combine(dataRoot, "library");
            Directory.CreateDirectory(libraryRoot);
            var factory = new FakeGrantFactory(
                database.DatabasePath,
                Snapshot(dataRoot),
                Snapshot(libraryRoot),
                mutationReady);
            return new(
                database,
                factory,
                dataRoot,
                libraryRoot,
                sourceStreams);
        }

        public async Task<SeededAsset> SeedFileAsync()
        {
            Guid assetId = Guid.NewGuid();
            string relativePath = $"album/{assetId:N}.bin";
            string fullPath = Path.Combine(
                LibraryRoot,
                relativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
            Directory.CreateDirectory(
                Path.GetDirectoryName(fullPath)!);
            byte[] bytes = Encoding.UTF8.GetBytes(
                "lifecycle payload " + assetId.ToString("N"));
            await File.WriteAllBytesAsync(
                fullPath,
                bytes,
                TestContext.Current.CancellationToken);
            string sha256 = Convert.ToHexString(
                SHA256.HashData(bytes));
            await SeedAssetCoreAsync(
                assetId,
                MediaKind.Image,
                Path.GetFileName(fullPath),
                relativePath,
                bytes.LongLength,
                sha256,
                LibraryLifecycleState.Active,
                1);
            return new(
                assetId,
                fullPath,
                sha256,
                bytes.LongLength,
                7,
                null);
        }

        public async Task<SeededAsset> SeedComicDirectoryAsync()
        {
            Guid assetId = Guid.NewGuid();
            string relativePath = $"comics/{assetId:N}";
            string fullPath = Path.Combine(
                LibraryRoot,
                relativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
            Directory.CreateDirectory(fullPath);
            string pageName = "001.png";
            await File.WriteAllBytesAsync(
                Path.Combine(fullPath, pageName),
                OnePixelPng,
                TestContext.Current.CancellationToken);
            var reader = new DirectoryComicSourceReader();
            ComicSourceManifest manifest = await reader.IndexOriginalAsync(
                fullPath,
                importPageOrder: null,
                TestContext.Current.CancellationToken);
            Guid sourceVersionId = Guid.NewGuid();
            await SeedAssetCoreAsync(
                assetId,
                MediaKind.Comic,
                Path.GetFileName(fullPath),
                relativePath,
                manifest.SourceLength,
                manifest.SourceSha256,
                LibraryLifecycleState.Active,
                1,
                async (context, trackedAsset) =>
                {
                    var volume = new ComicVolumeRow
                    {
                        AssetId = assetId,
                        Asset = trackedAsset,
                        ActiveSourceVersionId = null,
                        VolumeState = "active",
                        CreatedAtUtc = FixedNow,
                        UpdatedAtUtc = FixedNow
                    };
                    context.ComicVolumes.Add(volume);
                    await context.SaveChangesAsync(
                        TestContext.Current.CancellationToken);
                    var source = new ComicSourceVersionRow
                    {
                        Id = sourceVersionId,
                        ComicAssetId = assetId,
                        SourceSha256 = manifest.SourceSha256,
                        SourceLength = manifest.SourceLength,
                        SourceKind =
                            nameof(ComicSourceKind.ImageDirectory),
                        ManifestVersion = 1,
                        OrderVersion = 1,
                        HistoryVersion = 1,
                        ComicVolume = volume,
                        CreatedAtUtc = FixedNow
                    };
                    var page = new ComicPageRow
                    {
                        Id = manifest.Pages[0].PageId,
                        SourceVersionId = sourceVersionId,
                        EntryIndex = 0,
                        EntryName = manifest.Pages[0].RelativePath,
                        SourceOrder = 0,
                        DisplayOrder = 0,
                        ImageFormat =
                            manifest.Pages[0].Format.ToString(),
                        Length = manifest.Pages[0].ContentLength,
                        CompressedLength = 0,
                        Crc32 = 0,
                        Width = manifest.Pages[0].Width,
                        Height = manifest.Pages[0].Height,
                        ContentSha256 =
                            manifest.Pages[0].ContentSha256
                    };
                    page.SourceVersion = source;
                    source.Pages.Add(page);
                    context.ComicSourceVersions.Add(source);
                    await context.SaveChangesAsync(
                        TestContext.Current.CancellationToken);
                    volume.ActiveSourceVersionId = sourceVersionId;
                    await context.SaveChangesAsync(
                        TestContext.Current.CancellationToken);
                });
            return new(
                assetId,
                fullPath,
                manifest.SourceSha256,
                manifest.SourceLength,
                7,
                sourceVersionId);
        }

        public async Task<LibraryLifecyclePreview> PreviewAsync(
            Guid assetId,
            LibraryLifecycleAction action)
        {
            LibraryLifecycleSnapshot snapshot = Assert.IsType<
                LibraryLifecycleSnapshot>(
                    await Store.InspectAsync(
                        assetId,
                        TestContext.Current.CancellationToken));
            LibraryLifecycleHostScope scope = await Store.GetScopeAsync(
                TestContext.Current.CancellationToken);
            var request = new LibraryLifecycleRequest(
                scope,
                Guid.NewGuid(),
                assetId,
                action,
                snapshot.Binding.MetadataVersion,
                snapshot.Binding.LifecycleVersion);
            return new(
                request,
                snapshot.Binding,
                snapshot.State,
                action switch
                {
                    LibraryLifecycleAction.Archive =>
                        LibraryLifecycleState.Archived,
                    LibraryLifecycleAction.Remove =>
                        LibraryLifecycleState.Removed,
                    LibraryLifecycleAction.Restore =>
                        LibraryLifecycleState.Active,
                    _ => throw new ArgumentOutOfRangeException(nameof(action))
                });
        }

        public async Task<PersistedAsset> ReadAssetAsync(Guid assetId)
        {
            await using MediaDesktopDbContext context =
                await _database.CreateContextFactory()
                    .CreateDbContextAsync(
                        TestContext.Current.CancellationToken);
            MediaAssetRow row = await context.MediaAssets
                .AsNoTracking()
                .Include(item => item.Authors)
                .Include(item => item.Tags)
                .SingleAsync(
                    item => item.Id == assetId,
                    TestContext.Current.CancellationToken);
            return new(
                row.Id,
                row.MediaKind,
                row.ActualFilename,
                row.RelativePath,
                row.NormalizedRelativePath,
                row.DisplayName,
                row.Size,
                row.Sha256,
                row.SeriesId,
                row.MetadataVersion,
                row.LifecycleState,
                row.LifecycleVersion,
                row.CreatedAtUtc,
                row.UpdatedAtUtc,
                row.Authors.Select(link => link.AuthorId).ToArray(),
                row.Tags.Select(link => link.TagId).ToArray());
        }

        public async Task SetLifecycleAsync(
            Guid assetId,
            LibraryLifecycleState state,
            long version)
        {
            await using MediaDesktopDbContext context =
                await _database.CreateContextFactory()
                    .CreateDbContextAsync(
                        TestContext.Current.CancellationToken);
            int changed = await context.MediaAssets
                .Where(item => item.Id == assetId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            item => item.LifecycleState,
                            state)
                        .SetProperty(
                            item => item.LifecycleVersion,
                            version),
                    TestContext.Current.CancellationToken);
            Assert.Equal(1, changed);
        }

        public async Task<int> CountOperationsAsync()
        {
            await using MediaDesktopDbContext context =
                await _database.CreateContextFactory()
                    .CreateDbContextAsync(
                        TestContext.Current.CancellationToken);
            return await context.LibraryLifecycleOperations.CountAsync(
                TestContext.Current.CancellationToken);
        }

        private async Task SeedAssetCoreAsync(
            Guid assetId,
            MediaKind mediaKind,
            string actualFilename,
            string relativePath,
            long size,
            string sha256,
            LibraryLifecycleState lifecycleState,
            long lifecycleVersion,
            Func<
                MediaDesktopDbContext,
                MediaAssetRow,
                Task>? addGraph = null)
        {
            await using MediaDesktopDbContext context =
                await _database.CreateContextFactory()
                    .CreateDbContextAsync(
                        TestContext.Current.CancellationToken);
            await using var transaction =
                await context.Database.BeginTransactionAsync(
                    TestContext.Current.CancellationToken);
            var author = new TaxonomyTermRow
            {
                Id = Guid.NewGuid(),
                Kind = "author",
                DisplayName = "Fixture Author",
                NormalizedName = "fixture author",
                CreatedAtUtc = FixedNow,
                UpdatedAtUtc = FixedNow
            };
            var tag = new TaxonomyTermRow
            {
                Id = Guid.NewGuid(),
                Kind = "tag",
                DisplayName = "Fixture Tag",
                NormalizedName = "fixture tag",
                CreatedAtUtc = FixedNow,
                UpdatedAtUtc = FixedNow
            };
            var series = new TaxonomyTermRow
            {
                Id = Guid.NewGuid(),
                Kind = "series",
                DisplayName = "Fixture Series",
                NormalizedName = "fixture series",
                CreatedAtUtc = FixedNow,
                UpdatedAtUtc = FixedNow
            };
            var asset = new MediaAssetRow
            {
                Id = assetId,
                MediaKind = mediaKind,
                ActualFilename = actualFilename,
                RelativePath = relativePath,
                NormalizedRelativePath =
                    relativePath.ToUpperInvariant(),
                DisplayName = "Fixture " + actualFilename,
                Size = size,
                Sha256 = sha256,
                Series = series,
                MetadataVersion = 7,
                LifecycleState = lifecycleState,
                LifecycleVersion = lifecycleVersion,
                CreatedAtUtc = FixedNow,
                UpdatedAtUtc = FixedNow
            };
            asset.Authors.Add(new MediaAssetAuthorRow
            {
                MediaAsset = asset,
                Author = author,
                AuthorId = author.Id,
                Ordinal = 0
            });
            asset.Tags.Add(new MediaAssetTagRow
            {
                MediaAsset = asset,
                Tag = tag,
                TagId = tag.Id,
                Ordinal = 0
            });
            context.MediaAssets.Add(asset);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            if (addGraph is not null)
            {
                await addGraph(context, asset);
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            await transaction.CommitAsync(
                TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await _database.DisposeAsync();
        }

        private static RootIdentitySnapshot Snapshot(string path) =>
            new(
                new RootIdentity(
                    1,
                    Guid.NewGuid().ToString("N")),
                Path.GetFullPath(path),
                [],
                ancestryVerified: true);

        internal static DateTimeOffset FixedNow =>
            DateTimeOffset.Parse("2026-10-29T12:00:00Z");
    }

    private sealed class FakeGrantFactory(
        string databasePath,
        RootIdentitySnapshot dataRoot,
        RootIdentitySnapshot libraryRoot,
        bool mutationReady,
        LibraryLifecycleHostScope? selectedScope = null)
        : ILibraryLifecycleHostGrantFactory
    {
        private int _grantCloseFailures;

        public void FailNextGrantClose(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            Interlocked.Exchange(ref _grantCloseFailures, count);
        }

        internal bool ConsumeGrantCloseFailure()
        {
            while (true)
            {
                int remaining = Volatile.Read(ref _grantCloseFailures);
                if (remaining <= 0)
                {
                    return false;
                }
                if (Interlocked.CompareExchange(
                        ref _grantCloseFailures,
                        remaining - 1,
                        remaining) == remaining)
                {
                    return true;
                }
            }
        }

        public LibraryLifecycleHostScope Scope { get; } =
            selectedScope ?? new(
                SpaceIdentityState.Assigned,
                new SpaceId(Guid.NewGuid()),
                Guid.NewGuid());
        public RootIdentitySnapshot DataRootSnapshot => dataRoot;
        public RootIdentitySnapshot LibraryRootSnapshot => libraryRoot;

        public ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<ILibraryLifecycleHostGrant>(
                new FakeGrant(
                    this,
                    databasePath,
                    dataRoot,
                    libraryRoot,
                    mutationReady));
        }
    }

    private sealed class FakeGrant(
        FakeGrantFactory owner,
        string databasePath,
        RootIdentitySnapshot dataRoot,
        RootIdentitySnapshot libraryRoot,
        bool mutationReady) : ILibraryLifecycleHostGrant
    {
        private int _disposed;
        private int _disposeAttempts;

        public LibraryLifecycleHostScope Scope => owner.Scope;
        public RootIdentitySnapshot DataRoot => dataRoot;
        public RootIdentitySnapshot? LibraryRoot => libraryRoot;
        public string DatabasePath => databasePath;
        internal int DisposeAttempts => Volatile.Read(ref _disposeAttempts);

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
        }

        public ValueTask<LibraryLifecycleMutationUseResult>
            TryAcquireMutationAsync(
                Guid assetId,
                string normalizedRelativePath,
                CancellationToken cancellationToken)
        {
            EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(
                mutationReady
                    ? new LibraryLifecycleMutationUseResult(
                        LibraryLifecycleStatus.Ready,
                        new FakeMutationUse(
                            Scope,
                            assetId,
                            normalizedRelativePath),
                        [])
                    : new LibraryLifecycleMutationUseResult(
                        LibraryLifecycleStatus.Pending,
                        null,
                        [
                            new LibraryLifecycleIssue(
                                LibraryLifecycleCode.BlockersUnknown)
                        ]));
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeAttempts);
            if (owner.ConsumeGrantCloseFailure())
            {
                return ValueTask.FromException(
                    new IOException("test.grant_close_failure"));
            }
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeMutationUse(
        LibraryLifecycleHostScope scope,
        Guid assetId,
        string normalizedRelativePath) : ILibraryLifecycleMutationUse
    {
        private int _disposed;
        private int _disposeAttempts;

        public LibraryLifecycleHostScope Scope => scope;
        public Guid AssetId => assetId;
        public string NormalizedRelativePath =>
            normalizedRelativePath;
        internal int DisposeAttempts => Volatile.Read(ref _disposeAttempts);

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeAttempts);
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingFileStream(
        string path,
        int failDisposeCount)
        : FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan)
    {
        private int _disposeAttempts;

        internal int DisposeAttempts =>
            Volatile.Read(ref _disposeAttempts);

        public override ValueTask DisposeAsync()
        {
            int attempt = Interlocked.Increment(ref _disposeAttempts);
            return attempt <= failDisposeCount
                ? ValueTask.FromException(
                    new IOException("test.source_close_failure"))
                : base.DisposeAsync();
        }
    }

    private sealed record SeededAsset(
        Guid AssetId,
        string FullPath,
        string Sha256,
        long Length,
        long MetadataVersion,
        Guid? SourceVersionId);

    private sealed record PersistedAsset(
        Guid AssetId,
        MediaKind MediaKind,
        string ActualFilename,
        string RelativePath,
        string NormalizedRelativePath,
        string? DisplayName,
        long Size,
        string Sha256,
        Guid? SeriesId,
        long MetadataVersion,
        LibraryLifecycleState State,
        long LifecycleVersion,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset UpdatedAtUtc,
        IReadOnlyList<Guid> AuthorIds,
        IReadOnlyList<Guid> TagIds);

    private sealed class ObservedContextFactory(
        string databasePath,
        DatabaseObservation observation)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext>
            _options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    $"Data Source={databasePath};Pooling=False")
                .AddInterceptors(
                    new ConnectionObserver(observation),
                    new CommandObserver(observation))
                .Options;

        public MediaDesktopDbContext CreateDbContext() =>
            new(_options);

        public ValueTask<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new MediaDesktopDbContext(_options));
    }

    private sealed class DatabaseObservation
    {
        public int ConnectionOpenCount { get; set; }
        public int CommandCount { get; set; }
        public void Reset()
        {
            ConnectionOpenCount = 0;
            CommandCount = 0;
        }
    }

    private sealed class ConnectionObserver(
        DatabaseObservation observation)
        : DbConnectionInterceptor
    {
        public override void ConnectionOpened(
            System.Data.Common.DbConnection connection,
            ConnectionEndEventData eventData) =>
            observation.ConnectionOpenCount++;

        public override Task ConnectionOpenedAsync(
            System.Data.Common.DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            observation.ConnectionOpenCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class CommandObserver(
        DatabaseObservation observation)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            observation.CommandCount++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>>
            NonQueryExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            observation.CommandCount++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>>
            ScalarExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<object> result,
                CancellationToken cancellationToken = default)
        {
            observation.CommandCount++;
            return ValueTask.FromResult(result);
        }
    }

    private static void AssertSameOperation(
        LibraryLifecycleRecordedOperation expected,
        LibraryLifecycleRecordedOperation actual)
    {
        AssertSamePreview(expected.Intent, actual.Intent);
        Assert.Equal(
            expected.ResultBinding with
            {
                Scope = actual.ResultBinding.Scope
            },
            actual.ResultBinding);
    }

    private static void AssertSamePreview(
        LibraryLifecyclePreview expected,
        LibraryLifecyclePreview actual)
    {
        Assert.Equal(
            expected.Request.OperationId,
            actual.Request.OperationId);
        Assert.Equal(
            expected.Request.AssetId,
            actual.Request.AssetId);
        Assert.Equal(
            expected.Request.Action,
            actual.Request.Action);
        Assert.Equal(
            expected.Request.ExpectedMetadataVersion,
            actual.Request.ExpectedMetadataVersion);
        Assert.Equal(
            expected.Request.ExpectedLifecycleVersion,
            actual.Request.ExpectedLifecycleVersion);
        Assert.Equal(expected.FromState, actual.FromState);
        Assert.Equal(expected.TargetState, actual.TargetState);
        Assert.Equal(
            expected.Binding.AssetId,
            actual.Binding.AssetId);
        Assert.Equal(
            expected.Binding.MetadataVersion,
            actual.Binding.MetadataVersion);
        Assert.Equal(
            expected.Binding.LifecycleVersion,
            actual.Binding.LifecycleVersion);
        Assert.Equal(
            expected.Binding.Content,
            actual.Binding.Content);
        Assert.Equal(
            expected.Binding.NormalizedRelativePath,
            actual.Binding.NormalizedRelativePath);
        Assert.Equal(
            expected.Request.ExpectedScope.IdentityState,
            actual.Request.ExpectedScope.IdentityState);
        Assert.Equal(
            expected.Request.ExpectedScope.SpaceId,
            actual.Request.ExpectedScope.SpaceId);
        Assert.Equal(
            expected.Request.ExpectedScope.SessionEpoch,
            actual.Request.ExpectedScope.SessionEpoch);
    }
}
